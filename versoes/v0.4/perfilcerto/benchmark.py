"""Pontuação: mede o desempenho do notebook e quanto ele gasta para isso.

Não compara com outros computadores (o ranking online fica para depois,
porque precisa de um servidor). Serve para comparar os perfis entre si e
acompanhar o mesmo notebook ao longo do tempo (limpeza, driver novo etc.).

Quatro medições, cada uma com seu resultado bruto:
  GPU         - GFLOPS (bilhões de contas FP32 por segundo) no kernel de estresse
  Memória     - GB/s de leitura e escrita na memória de vídeo
  CPU (todos) - milhões de iterações por segundo, um processo por núcleo lógico
  CPU (1)     - o mesmo com um processo só (desempenho de um núcleo)

Cada resultado vira uma nota: 1000 pontos = o valor de referência abaixo
(números redondos, próximos do que um notebook gamer de entrada faz).
A pontuação geral é a média geométrica das quatro notas: um componente
muito fraco puxa a nota para baixo mais do que uma média comum.

Eficiência: pontos da GPU por watt da GPU e pontos da CPU por watt da CPU
(quando o Windows informa o consumo do processador).

Para as medidas serem comparáveis (v0.4.1):
  - a GPU é aquecida por 10 s antes de medir: sem limite de clock, o driver
    da NVIDIA sobe o clock aos poucos e um teste curto pegava a placa no meio
    da subida (o Desempenho saía com nota menor que o Equilibrado);
  - a CPU também é aquecida, e as medições ficaram mais longas;
  - entre um perfil e outro, o programa espera o notebook esfriar;
  - medidas que bateram no limite de temperatura são marcadas, porque nelas
    quem manda é a refrigeração, não o perfil.
"""

from __future__ import annotations

import math
import random
import threading
import time
from typing import Callable

from . import profiles

REFERENCE = {"gpu_gflops": 5000.0, "mem_gbs": 300.0, "cpu_multi_mips": 40.0, "cpu_single_mips": 4.0}
LABELS = {"gpu_gflops": "GPU", "mem_gbs": "Memória de vídeo", "cpu_multi_mips": "CPU (todos os núcleos)",
          "cpu_single_mips": "CPU (1 núcleo)"}


def scores(raw: dict) -> dict:
    """Notas por componente e geral, a partir dos valores brutos."""
    parts = {k: round(1000 * raw[k] / ref) for k, ref in REFERENCE.items() if raw.get(k)}
    total = round(math.exp(sum(math.log(v) for v in parts.values()) / len(parts))) if parts else 0
    out = {"notas": parts, "total": total}
    if raw.get("gpu_w") and parts.get("gpu_gflops"):
        out["gpu_pontos_por_w"] = round(parts["gpu_gflops"] / raw["gpu_w"], 1)
    if raw.get("cpu_w") and parts.get("cpu_multi_mips"):
        out["cpu_pontos_por_w"] = round(parts["cpu_multi_mips"] / raw["cpu_w"], 1)
    return out


# ----------------------------------------------------------------------
CPU_HOT_C = 95          # a partir daqui a CPU está no limite térmico
COOL_CPU_C = 60         # espera esfriar até aqui entre um perfil e outro
COOL_GPU_C = 55


def _seconds(fast: bool) -> dict:
    if fast:
        return {"gpu_warm": 5, "gpu": 15, "cpu_warm": 3, "cpu": 10, "cpu1": 6, "cool_max": 45}
    return {"gpu_warm": 10, "gpu": 30, "cpu_warm": 5, "cpu": 20, "cpu1": 10, "cool_max": 120}


def cool_down(max_seconds: float, log: Callable[[str], None], should_stop: Callable[[], bool]) -> None:
    """Espera a CPU e a GPU esfriarem (no máximo `max_seconds`)."""
    from .asus import open_asus
    from .engine import open_nvml

    asus, nvml = open_asus(), open_nvml(lambda m: None)
    try:
        if asus is None and nvml is None:
            time.sleep(min(20, max_seconds))
            return
        end = time.monotonic() + max_seconds
        said = False
        while time.monotonic() < end and not should_stop():
            cpu = asus.cpu_temp() if asus is not None else None
            gpu = nvml.temperature() if nvml is not None else None
            if (cpu is None or cpu <= COOL_CPU_C) and (gpu is None or gpu <= COOL_GPU_C):
                return
            if not said:
                log(f"  Esperando esfriar (CPU {cpu if cpu else '?'} °C, GPU {gpu if gpu else '?'} °C)...")
                said = True
            time.sleep(2)
    finally:
        if asus is not None:
            asus.close()
        if nvml is not None:
            nvml.close()


def measure_real(seconds: dict, log: Callable[[str], None], should_stop: Callable[[], bool]) -> dict:
    """Mede no hardware real com o perfil que estiver ativo."""
    from .asus import open_asus
    from .cpu_stress import run_cpu_stress
    from .engine import open_nvml
    from .gpu_stress import GpuStress
    from .safety import effective_gpu_temp_stop
    from .sensors import CpuPowerMeter

    raw: dict = {}
    asus = open_asus()
    nvml = open_nvml(log)
    try:
        if nvml is None:
            raw["gpu_desligada"] = True
        if nvml is not None and not should_stop():
            log("  GPU e memória de vídeo...")
            stress = GpuStress()
            try:
                stress.calibrate()
                stress.make_reference()
                temp_stop = effective_gpu_temp_stop(nvml.slowdown_temperature())

                def sample():
                    s = nvml.snapshot()
                    return s.temp_c, s.power_w, s.core_mhz
                stress.run(seconds["gpu_warm"], sample, temp_stop)     # aquecimento (não conta)
                out = stress.run(seconds["gpu"], sample, temp_stop)
            finally:
                stress.close()
            if out.ok:
                raw.update(gpu_gflops=round(out.alu_rate * stress.flops_per_run / 1e9, 1),
                           mem_gbs=round(out.bandwidth_gbps or 0, 1), gpu_w=out.avg_power_w,
                           gpu_temp_max=out.max_gpu_temp, gpu_clock_max=out.max_core_mhz)
                if out.max_gpu_temp and out.max_gpu_temp >= temp_stop - 2:
                    raw["limite_termico_gpu"] = True
            else:
                raw["erro_gpu"] = out.reason
        for key, workers, secs in (("cpu_multi_mips", None, seconds["cpu"]), ("cpu_single_mips", 1, seconds["cpu1"])):
            if should_stop():
                break
            log(f"  CPU ({'todos os núcleos' if workers is None else '1 núcleo'})...")
            meter, watts, temps, stop = CpuPowerMeter(), [], [], threading.Event()

            def sampler():
                time.sleep(3)
                while not stop.is_set():
                    w = meter.read_w()
                    if w:
                        watts.append(w)
                    if asus is not None:
                        t = asus.cpu_temp()
                        if t:
                            temps.append(t)
                    stop.wait(1)
            if workers is None:
                run_cpu_stress(seconds["cpu_warm"], rounds=100_000)     # aquecimento (não conta)
            th = threading.Thread(target=sampler, daemon=True)
            th.start()
            res = run_cpu_stress(secs, rounds=100_000, workers=workers)
            stop.set()
            th.join(2)
            raw[key] = round(res.mips, 2)
            if workers is None:
                if watts:
                    raw["cpu_w"] = round(sum(watts) / len(watts), 1)
                if temps:
                    raw["cpu_temp_max"] = max(temps)
                    if max(temps) >= CPU_HOT_C:
                        raw["limite_termico_cpu"] = True
    finally:
        if nvml is not None:
            nvml.close()
        if asus is not None:
            asus.close()
    return raw


def measure_demo(profile: str) -> dict:
    """Valores simulados, com diferenças plausíveis entre os perfis."""
    f = {"economia": 0.55, "equilibrado": 0.9, "desempenho": 1.0}.get(profile, 0.9)
    j = lambda: 1 + random.uniform(-0.01, 0.01)   # noqa: E731
    time.sleep(0.6)
    return {"gpu_gflops": round(6200 * f * j(), 1), "mem_gbs": round(345 * (0.97 + 0.03 * f) * j(), 1),
            "gpu_w": round(20 + 52 * f ** 2.6, 1), "gpu_temp_max": int(55 + 20 * f),
            "gpu_clock_max": int(1300 + 1700 * f),
            "cpu_multi_mips": round(52 * (0.62 + 0.38 * f) * j(), 2), "cpu_single_mips": round(5.6 * (0.55 + 0.45 * f) * j(), 2),
            "cpu_w": round(18 + 37 * f ** 2, 1), "cpu_temp_max": int(62 + 34 * f),
            **({"limite_termico_cpu": True} if 62 + 34 * f >= CPU_HOT_C else {})}


def run(all_profiles: bool, log: Callable[[str], None] = print, on_event: Callable[[dict], None] | None = None,
        should_stop: Callable[[], bool] | None = None, fast: bool = False, demo: bool = False,
        gpu=None) -> dict:
    """Mede o perfil ativo, ou os três perfis em sequência, e grava um relatório."""
    from . import engine

    on_event = on_event or (lambda e: None)
    should_stop = should_stop or (lambda: False)
    report = engine.RunReport("pontuacao")
    seconds = _seconds(fast)
    active = engine.active_profile()
    has_profiles = profiles.load_profiles() is not None
    if all_profiles and not has_profiles:
        all_profiles = False
        log("Ainda não há perfis: medindo só a configuração atual.")
    names = list(profiles.PROFILE_NAMES) if all_profiles else [active or "atual"]
    report.data.update(perfis_medidos=names, resultados=[])
    try:
        for i, name in enumerate(names):
            if should_stop():
                report.data["resultado"] = "cancelado"
                break
            label = profiles.DISPLAY.get(name, "Configuração atual")
            on_event({"tipo": "etapa", "perfil": name, "indice": i, "total": len(names)})
            log(f"Medindo: {label}")
            if all_profiles and not demo:
                # a placa dedicada fica ligada para ser medida, mesmo no Economia
                for w in engine.apply_named(name, log=log, gpu=gpu, allow_eco=False):
                    log("  " + w)
                time.sleep(4)   # o sistema se acomoda ao novo perfil
                if i > 0:
                    cool_down(seconds["cool_max"], log, should_stop)
            raw = measure_demo(name) if demo else measure_real(seconds, log, should_stop)
            res = {"perfil": name, "rotulo": label, "bruto": raw, **scores(raw)}
            report.data["resultados"].append(res)
            report.save()
            on_event({"tipo": "resultado", **res})
            log(f"  Pontuação geral: {res['total']}")
        else:
            report.data["resultado"] = "ok"
    except Exception as exc:
        report.data.update(resultado="erro", mensagem=f"{type(exc).__name__}: {exc}")
        raise
    finally:
        if all_profiles and active and not demo:
            engine.apply_named(active, log=log, gpu=gpu)   # volta ao perfil que estava em uso
            log(f"Perfil {profiles.DISPLAY.get(active, active)} reativado.")
        if report.data["resultados"]:
            best = max(report.data["resultados"], key=lambda r: r["total"])
            report.data["mensagem"] = report.data.get("mensagem") or \
                f"Maior pontuação: {best['rotulo']} ({best['total']} pontos)."
        report.finish()
    return report.data


def text(d: dict) -> str:
    lines = [f"Pontuação do PerfilCerto {d.get('versao')} - {d.get('inicio')}",
             f"Resultado: {d.get('resultado')} ({d.get('mensagem', '')})", "",
             "Referência: 1000 pontos = " + ", ".join(
                 f"{LABELS[k]} {v:g} {'GFLOPS' if k == 'gpu_gflops' else 'GB/s' if k == 'mem_gbs' else 'M it/s'}"
                 for k, v in REFERENCE.items()), ""]
    for r in d.get("resultados", []):
        b, n = r["bruto"], r.get("notas", {})
        lines.append(f"{r['rotulo']}: {r['total']} pontos")
        flags = [m for k, m in (("limite_termico_cpu", "CPU no limite de temperatura"),
                                ("limite_termico_gpu", "GPU no limite de temperatura"),
                                ("gpu_desligada", "placa dedicada desligada: nota sem a GPU")) if b.get(k)]
        if flags:
            lines.append("  Atenção:       " + "; ".join(flags))
        lines.append(f"  GPU            {b.get('gpu_gflops', '-')} GFLOPS -> {n.get('gpu_gflops', '-')} pts"
                     f" ({b.get('gpu_w', '-')} W, {b.get('gpu_temp_max', '-')} °C, {b.get('gpu_clock_max', '-')} MHz)")
        lines.append(f"  Memória        {b.get('mem_gbs', '-')} GB/s -> {n.get('mem_gbs', '-')} pts")
        lines.append(f"  CPU (todos)    {b.get('cpu_multi_mips', '-')} M it/s -> {n.get('cpu_multi_mips', '-')} pts"
                     f" ({b.get('cpu_w', '-')} W, {b.get('cpu_temp_max', '-')} °C)")
        lines.append(f"  CPU (1 núcleo) {b.get('cpu_single_mips', '-')} M it/s -> {n.get('cpu_single_mips', '-')} pts")
        eff = [f"GPU {r['gpu_pontos_por_w']} pts/W" if r.get("gpu_pontos_por_w") else "",
               f"CPU {r['cpu_pontos_por_w']} pts/W" if r.get("cpu_pontos_por_w") else ""]
        if any(eff):
            lines.append("  Eficiência     " + ", ".join(e for e in eff if e))
    return "\n".join(lines) + "\n"
