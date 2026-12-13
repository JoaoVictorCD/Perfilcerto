"""Curva da CPU (v0.5): qual modo da ASUS o perfil Equilibrado usa.

O problema: no modo Equilibrado da ASUS, a CPU do TUF F16 de teste usa quase
a mesma potência do Turbo em carga pesada (80 W contra 87 W, os dois a 95 °C).
Isso quebra o princípio do Equilibrado ("só o necessário").

O que já foi tentado e por que não serve:
  - limite de potência na BIOS (v0.4.1): a BIOS manteve o limite depois da
    troca de modo e a CPU ficou presa em ~23 W;
  - clock máximo do Windows: corta também as tarefas leves;
  - preferência de energia (EPP, v0.4.2): em carga pesada a CPU fica no
    limite térmico e a EPP não muda o consumo. A curva da v0.4.2 parecia
    mostrar ganho, mas era o notebook esquentando de um ponto para o outro.

A solução da v0.5 usa um limite que a própria ASUS definiu: o modo
Silencioso, com o turbo da CPU ligado (no Economia o turbo fica desligado).
A CPU continua chegando ao clock máximo em tarefas leves; em carga pesada,
o limite de potência de fábrica do Silencioso a contém. A troca de modo já
é usada pelo programa e se mostrou segura.

Como a escolha é medida (método corrigido):
  1. Três medições da CPU em todos os núcleos, nesta ordem: modo Equilibrado,
     modo Silencioso e modo Equilibrado de novo. Antes de cada uma, espera
     a CPU esfriar até 60 °C e aquece por alguns segundos.
  2. As duas medições do Equilibrado precisam bater (diferença de até 7%).
     Se não baterem, o notebook está mudando de temperatura no meio do
     teste: a medição não vale e nada é mudado.
  3. O Silencioso vence se entregar pelo menos 80% do desempenho do
     Equilibrado e for pelo menos 5% mais eficiente (desempenho por watt).
     (Era 85% até a v0.5.1. No TUF F16 de teste o Silencioso deu 84,8% da
     CPU com 26% mais eficiência e 13 °C a menos, e ficou de fora por pouco.
     Só a carga pesada e longa fica mais lenta; tarefas leves não mudam.)
  4. O Silencioso também pode limitar a placa de vídeo. Antes de escolhê-lo,
     a GPU é medida nos dois modos, com o limite de clock do Equilibrado; se
     no Silencioso ela entregar menos de 90%, o Equilibrado fica com o modo
     Equilibrado da ASUS.
"""

from __future__ import annotations

import threading
import time
from dataclasses import dataclass
from typing import Callable

from .safety import LIMITS, SafetyLimits

Log = Callable[[str], None]
Event = Callable[[dict], None]

COOL_C = 60              # temperatura da CPU para começar cada medição
HOT_C = 95               # a partir daqui a CPU está no limite térmico
MAX_DRIFT = 0.07         # diferença máxima entre as duas medições do mesmo modo
MIN_PERF = 0.80          # o Silencioso precisa entregar pelo menos isto (v0.5.2: era 85%)
MIN_GAIN = 1.05          # e ser pelo menos 5% mais eficiente
MIN_GPU = 0.90           # a GPU no Silencioso precisa entregar pelo menos isto

MODE_BALANCED, MODE_SILENT = 0, 2
MODE_NAMES = {0: "Equilibrado", 1: "Turbo", 2: "Silencioso"}


@dataclass
class CpuPoint:
    rate: float              # milhões de iterações por segundo (todos os núcleos)
    watts: float | None      # consumo médio do processador
    temp: int | None         # temperatura máxima
    mhz: int | None          # clock médio


class RealCpuBackend:
    """Mede a CPU de verdade com o plano de energia do Equilibrado ativo."""

    def __init__(self, scheme_guid: str, asus=None):
        from . import windows
        from .sensors import CpuPowerMeter, base_cpu_mhz

        self.asus = asus
        windows.activate_scheme(scheme_guid)
        self.meter = CpuPowerMeter()
        self.base = base_cpu_mhz()

    @property
    def can_measure(self) -> bool:
        return self.meter.available

    @property
    def has_modes(self) -> bool:
        return self.asus is not None

    def set_mode(self, mode: int) -> None:
        if self.asus is not None:
            self.asus.set_mode(mode)
            time.sleep(2)

    def cpu_temp(self) -> int | None:
        if self.asus is None:
            return None
        try:
            return self.asus.cpu_temp()
        except Exception:
            return None

    def cool_down(self, max_seconds: float, should_stop: Callable[[], bool]) -> int | None:
        end = time.monotonic() + max_seconds
        t = self.cpu_temp()
        while t is not None and t > COOL_C and time.monotonic() < end and not should_stop():
            time.sleep(2)
            t = self.cpu_temp()
        return t

    def measure(self, seconds: float) -> CpuPoint:
        from .cpu_stress import run_cpu_stress
        from .sensors import _Pdh

        watts: list[float] = []
        temps: list[int] = []
        mhz: list[float] = []
        stop = threading.Event()
        try:
            pdh = _Pdh()
        except OSError:
            pdh = None

        def sampler():
            stop.wait(4)     # os primeiros segundos ainda têm o pico curto de turbo
            while not stop.is_set():
                w = self.meter.read_w()
                if w:
                    watts.append(w)
                t = self.cpu_temp()
                if t:
                    temps.append(t)
                if pdh is not None and self.base:
                    _, perf = pdh.sample()
                    if perf:
                        mhz.append(self.base * perf / 100)
                stop.wait(1)

        th = threading.Thread(target=sampler, daemon=True)
        th.start()
        res = run_cpu_stress(seconds, rounds=100_000)
        stop.set()
        th.join(2)
        return CpuPoint(rate=round(res.mips, 2),
                        watts=round(sum(watts) / len(watts), 1) if watts else None,
                        temp=max(temps) if temps else None,
                        mhz=int(sum(mhz) / len(mhz)) if mhz else None)


class DemoCpuBackend:
    """CPU simulada: parecida com a do TUF F16 de teste."""

    SPEED = 20

    def __init__(self, silent_factor: float = 0.88, drift: float = 0.0, has_modes: bool = True):
        self.silent_factor = silent_factor     # desempenho do Silencioso em relação ao Equilibrado
        self.drift = drift                     # queda por medição (simula o notebook esquentando)
        self.mode = MODE_BALANCED
        self.count = 0
        self.can_measure = True
        self.has_modes = has_modes

    def set_mode(self, mode: int) -> None:
        self.mode = mode

    def cool_down(self, max_seconds: float, should_stop) -> int | None:
        return 55

    def measure(self, seconds: float) -> CpuPoint:
        time.sleep(seconds / self.SPEED)
        self.count += 1
        f = (self.silent_factor if self.mode == MODE_SILENT else 1.0) * (1 - self.drift * self.count)
        watts = round(14 + 66 * f ** 2.6, 1)
        return CpuPoint(rate=round(58.0 * f, 2), watts=watts, temp=int(60 + 35 * f ** 2), mhz=int(4450 * f))


def sweep(backend, fast: bool, log: Log, on_event: Event, should_stop: Callable[[], bool],
          gpu_check: Callable[[int], float | None] | None = None,
          limits: SafetyLimits = LIMITS) -> dict:
    """Escolhe o modo da ASUS do Equilibrado. Devolve o resumo para o relatório,
    com "perfil": {"asus_mode": 2} quando o Silencioso vence ({} = fica como está)."""
    seconds = 12 if fast else limits.cpu_sweep_seconds
    out = {"pontos": [], "tipo": "modo", "perfil": {}, "suportado": False, "motivo": "", "gpu": None}
    if not getattr(backend, "has_modes", False):
        out["motivo"] = "Sem os modos da ASUS: o Equilibrado fica com o ajuste padrão da CPU."
        log("  " + out["motivo"])
        return out
    if not getattr(backend, "can_measure", True):
        out["motivo"] = "Este PC não informa o consumo da CPU: o Equilibrado fica no modo Equilibrado da ASUS."
        log("  " + out["motivo"])
        return out

    log(f"Curva da CPU: modo Equilibrado x Silencioso da ASUS ({seconds:.0f} s por medição)...")
    plan = ((MODE_BALANCED, "Equilibrado"), (MODE_SILENT, "Silencioso"), (MODE_BALANCED, "Equilibrado (de novo)"))
    points = []
    try:
        for i, (mode, label) in enumerate(plan):
            if should_stop():
                return out
            backend.set_mode(mode)
            t = backend.cool_down(45 if fast else 150, should_stop)
            on_event({"tipo": "teste", "fase": "cpu", "segundos": seconds, "limite": mode, "medida": "modo"})
            backend.measure(5 if fast else 8)            # aquecimento (não conta)
            m = backend.measure(seconds)
            p = {"medida": "modo", "limite": mode, "rotulo": label, "rate": m.rate, "watts": m.watts,
                 "temp": m.temp, "mhz": m.mhz, "temp_inicio": t, "valido": True}
            points.append(p)
            on_event({"tipo": "ponto_cpu", **p})
            log(f"  {label:<22}: {m.rate} M it/s, {m.watts if m.watts is not None else '?'} W, "
                f"{m.temp if m.temp else '?'} °C (começou a {t if t is not None else '?'} °C)")
    finally:
        backend.set_mode(MODE_BALANCED)
    out["pontos"] = points
    b1, s, b2 = points
    if not (b1["watts"] and s["watts"] and b2["watts"]):
        out["motivo"] = "Não foi possível medir o consumo da CPU: o Equilibrado fica no modo Equilibrado da ASUS."
        log("  " + out["motivo"])
        return out
    drift = max(abs(b1["rate"] - b2["rate"]) / max(b1["rate"], b2["rate"]),
                abs(b1["watts"] - b2["watts"]) / max(b1["watts"], b2["watts"]))
    out["deriva_pct"] = round(100 * drift, 1)
    ref_rate, ref_w = (b1["rate"] + b2["rate"]) / 2, (b1["watts"] + b2["watts"]) / 2
    for p in points:
        p["perf_pct"] = round(100 * p["rate"] / ref_rate, 1)
        p["consumo_pct"] = round(100 * p["watts"] / ref_w, 1)
        p["eff"] = round(p["rate"] / p["watts"], 4)
    out["suportado"] = True
    if drift > MAX_DRIFT:
        for p in (b1, b2):
            p["valido"] = False
        out["motivo"] = (f"As duas medições do modo Equilibrado diferiram {100 * drift:.0f}% (o notebook mudou "
                         "de temperatura no meio): a medição não vale e o Equilibrado fica como está.")
        log("  " + out["motivo"])
        return out
    gain = (s["rate"] / s["watts"]) / (ref_rate / ref_w)
    perf = s["rate"] / ref_rate
    hot = "" if (b1["temp"] or 0) < HOT_C else " (no modo Equilibrado a CPU bate no limite térmico)"
    if perf < MIN_PERF or gain < MIN_GAIN:
        why = (f"abaixo do mínimo de {100 * MIN_PERF:.0f}%" if perf < MIN_PERF
               else f"ganho de eficiência abaixo de {100 * (MIN_GAIN - 1):.0f}%")
        out["motivo"] = (f"O Silencioso entregou {100 * perf:.1f}% do desempenho e {100 * (gain - 1):+.0f}% de "
                         f"eficiência ({why}): o Equilibrado fica no modo Equilibrado da ASUS.")
        log("  " + out["motivo"])
        return out
    if gpu_check is not None and not should_stop():
        log("  Conferindo a placa de vídeo nos dois modos...")
        g_bal, g_sil = gpu_check(MODE_BALANCED), gpu_check(MODE_SILENT)
        if g_bal and g_sil:
            out["gpu"] = {"equilibrado": g_bal, "silencioso": g_sil, "pct": round(100 * g_sil / g_bal, 1)}
            log(f"  GPU no Silencioso: {100 * g_sil / g_bal:.0f}% do desempenho no Equilibrado.")
            if g_sil < MIN_GPU * g_bal:
                out["motivo"] = (f"O Silencioso economiza na CPU, mas a placa de vídeo cai para "
                                 f"{100 * g_sil / g_bal:.0f}%: o Equilibrado fica no modo Equilibrado da ASUS.")
                log("  " + out["motivo"])
                return out
    out["perfil"] = {"asus_mode": MODE_SILENT}
    out["motivo"] = (f"Equilibrado no modo Silencioso da ASUS (turbo ligado): {100 * perf:.0f}% do desempenho da "
                     f"CPU com {s['consumo_pct']:.0f}% do consumo{hot}.")
    log("  " + out["motivo"])
    return out
