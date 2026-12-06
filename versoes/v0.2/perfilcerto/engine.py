"""Operações do PerfilCerto, sem interface.

A interface gráfica (server.py) e a de texto (cli.py) chamam as mesmas
funções daqui. Nada neste arquivo pergunta coisas ao usuário: as
confirmações ficam por conta de cada interface.

Cada otimização cria uma pasta própria em
%LOCALAPPDATA%\\PerfilCerto\\relatorios\\AAAA-MM-DD_HHMMSS\\ com:
  relatorio.json  - tudo o que aconteceu, para a aba Relatórios
  relatorio.txt   - o mesmo em texto simples
  log.txt         - o registro completo da execução
"""

from __future__ import annotations

import datetime as dt
import json
import os
import sys
import time
from typing import Callable

from . import __version__, profiles, windows
from .safety import LIMITS

Log = Callable[[str], None]


def reports_dir() -> str:
    path = os.path.join(profiles.data_dir(), "relatorios")
    os.makedirs(path, exist_ok=True)
    return path


def open_nvml(log: Log = print):
    from .nvml import Nvml
    try:
        return Nvml()
    except Exception as exc:  # sem NVIDIA, driver antigo, etc.
        log(f"GPU NVIDIA não encontrada ({exc}).")
        return None


def driver_major(version: str) -> int:
    try:
        return int(version.split(".")[0])
    except ValueError:
        return 0


# ----------------------------------------------------------------------
class RunReport:
    """Relatório de uma execução. É gravado mesmo se a execução falhar."""

    def __init__(self, kind: str):
        self.started = dt.datetime.now()
        self.id = self.started.strftime("%Y-%m-%d_%H%M%S")
        self.folder = os.path.join(reports_dir(), self.id)
        os.makedirs(self.folder, exist_ok=True)
        self.data: dict = {
            "id": self.id, "tipo": kind, "versao": __version__,
            "inicio": self.started.isoformat(timespec="seconds"),
            "resultado": "em-andamento", "passos": [],
        }
        self._log = open(os.path.join(self.folder, "log.txt"), "a", encoding="utf-8")

    def log(self, msg: str) -> None:
        self._log.write(f"[{dt.datetime.now():%H:%M:%S}] {msg}\n")
        self._log.flush()

    def finish(self, profs: dict | None = None) -> None:
        end = dt.datetime.now()
        self.data["fim"] = end.isoformat(timespec="seconds")
        self.data["duracao_min"] = round((end - self.started).total_seconds() / 60, 1)
        if profs:
            self.data["perfis"] = {k: vars(v) for k, v in profs.items()}
        with open(os.path.join(self.folder, "relatorio.json"), "w", encoding="utf-8") as fh:
            json.dump(self.data, fh, indent=2, ensure_ascii=False)
        with open(os.path.join(self.folder, "relatorio.txt"), "w", encoding="utf-8") as fh:
            fh.write(report_text(self.data))
        self._log.close()


def report_text(d: dict) -> str:
    lines = [
        f"Relatório do PerfilCerto {d.get('versao')} - {d.get('inicio')}",
        f"Duração: {d.get('duracao_min', '?')} min",
        f"GPU: {d.get('gpu', '?')} (driver {d.get('driver', '?')})",
        f"Resultado: {d.get('resultado')}",
    ]
    if d.get("mensagem"):
        lines.append(d["mensagem"])
    if "limite_nucleo" in d:
        lines += [
            f"Maior offset aprovado: núcleo +{d['limite_nucleo']} MHz, memória +{d['limite_memoria']} MHz",
            f"Usado (com margem): núcleo +{d['final_nucleo']} MHz, memória +{d['final_memoria']} MHz",
        ]
    if d.get("perfis"):
        lines += ["", "Perfis:"]
        for key, p in d["perfis"].items():
            cap = f", clock máx. {p['gpu_clock_cap_mhz']} MHz" if p["gpu_clock_cap_mhz"] else ""
            lines.append(f"  {profiles.DISPLAY[key]}: turbo CPU modo {p['boost_mode']}, "
                         f"GPU núcleo +{p['core_offset']}, memória +{p['mem_offset']}{cap}")
    if d.get("cpu"):
        c = d["cpu"]
        lines += ["", f"CPU: {c['nucleos']} núcleos lógicos, {'sem erros' if c['ok'] else 'COM ERROS'}, "
                      f"temperatura aproximada {c['temp_depois'] if c['temp_depois'] is not None else '?'} °C"]
    lines += ["", "Passos testados:"]
    for s in d.get("passos", []):
        status = "ok" if s["ok"] else f"FALHOU ({s['reason']})"
        band = f"{s['bandwidth_gbps']:.0f} GB/s" if s.get("bandwidth_gbps") else "-"
        lines.append(f"  {s['fase']:<9} núcleo +{s['core']:<4} memória +{s['mem']:<4} "
                     f"{s['max_gpu_temp']:>3} °C  {band:>9}  {status}")
    return "\n".join(lines) + "\n"


def list_reports() -> list[dict]:
    out = []
    for name in sorted(os.listdir(reports_dir()), reverse=True):
        path = os.path.join(reports_dir(), name, "relatorio.json")
        try:
            with open(path, encoding="utf-8") as fh:
                d = json.load(fh)
        except (OSError, ValueError):
            continue
        out.append({k: d.get(k) for k in ("id", "inicio", "duracao_min", "resultado",
                                          "final_nucleo", "final_memoria", "gpu")})
    return out


def load_report(report_id: str) -> dict | None:
    if not report_id.replace("-", "").replace("_", "").isdigit():
        return None  # só nomes no formato AAAA-MM-DD_HHMMSS
    path = os.path.join(reports_dir(), report_id, "relatorio.json")
    try:
        with open(path, encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return None


# ----------------------------------------------------------------------
def optimize(fast: bool, log: Log, on_event: Callable[[dict], None] | None = None,
             should_stop: Callable[[], bool] | None = None, backend_factory=None,
             demo: bool = False) -> dict:
    """Roda a otimização completa e devolve o relatório.

    `backend_factory(log)` permite trocar o hardware real por um simulado
    (modo demonstração). Ele devolve (backend, nvml_ou_None, max_clock, nome, driver).
    Com `demo=True` nada é alterado no Windows (planos de energia, CPU, GPU).
    """
    from .tuner import Checkpoint, Tuner

    report = RunReport("otimizacao")

    def _log(msg: str) -> None:
        report.log(msg)
        log(msg)

    on_event = on_event or (lambda e: None)
    profs = None
    try:
        setup = (backend_factory or _real_backend)(_log)
        if setup is None:
            report.data["resultado"] = "sem-gpu"
            report.data["mensagem"] = "Sem GPU NVIDIA compatível: só os perfis de CPU foram criados."
            profs = profiles.build_profiles(0, 0, 0)
            _keep_guids(profs)
            profiles.ensure_schemes(profs)
            profiles.save_profiles(profs, {"perfil_ativo": "equilibrado"})
            return report.data
        backend, nvml, max_clock, name, drv = setup
        report.data.update({"gpu": name, "driver": drv, "rapido": fast})

        cp = Checkpoint(os.path.join(profiles.data_dir(), "checkpoint.json"))
        tuner = Tuner(backend, cp, LIMITS,
                      step_seconds=30 if fast else 60, confirm_seconds=180 if fast else 300,
                      log=_log, on_event=on_event, should_stop=should_stop)
        if hasattr(backend, "stress_engine"):
            backend.stress_engine.stop_check = should_stop
        elif hasattr(backend, "stop_check"):
            backend.stop_check = should_stop
        t0 = time.monotonic()
        result = tuner.run()
        if hasattr(backend, "stress_engine"):
            backend.stress_engine.close()
        _log(f"Ajuste terminado em {(time.monotonic() - t0) / 60:.0f} min: {result.status}")
        if result.message:
            _log(result.message)
        report.data.update({
            "resultado": result.status, "mensagem": result.message,
            "limite_nucleo": result.core_limit, "limite_memoria": result.mem_limit,
            "passos": result.steps,
        })
        if result.status == "cancelado":
            report.data.update({"final_nucleo": 0, "final_memoria": 0})
            return report.data
        if result.status in ("instavel-de-fabrica", "sem-suporte"):
            core, mem = 0, 0
        else:
            core, mem = result.core_final, result.mem_final
        report.data.update({"final_nucleo": core, "final_memoria": mem})

        profs = profiles.build_profiles(core, mem, max_clock)
        _keep_guids(profs)
        on_event({"tipo": "fase", "fase": "cpu"})
        if demo:
            report.data["cpu"] = {"ok": True, "nucleos": 16, "temp_antes": 52.0, "temp_depois": 81.0}
        else:
            _log("Criando os planos de energia do Windows...")
            profiles.ensure_schemes(profs)
            report.data["cpu"] = validate_cpu(profs["desempenho"], fast, _log)
        profiles.save_profiles(profs, {"perfil_ativo": "equilibrado"})
        if not demo:
            for warn in profiles.apply_profile(profs["equilibrado"], nvml):
                _log(warn)
        cp.clear()
        _log("Perfil Equilibrado ativado.")
        return report.data
    except Exception as exc:
        report.data["resultado"] = "erro"
        report.data["mensagem"] = f"{type(exc).__name__}: {exc}"
        _log(f"ERRO: {exc}")
        raise
    finally:
        report.log(f"Relatório salvo em {report.folder}")
        report.finish(profs)  # fecha o log.txt: depois disto, só o log da interface
        log(f"Relatório salvo em {report.folder}")


def _keep_guids(profs: dict) -> None:
    old = profiles.load_profiles() or {}
    for key, prof in profs.items():  # reaproveita planos criados antes
        if key in old:
            prof.scheme_guid = old[key].scheme_guid


def _real_backend(log: Log):
    from .gpu_stress import GpuStress
    from .hardware import HardwareBackend
    from .nvml import NVML_CLOCK_GRAPHICS

    nvml = open_nvml(log)
    if nvml is None:
        return None
    name, drv = nvml.name(), nvml.driver_version()
    log(f"GPU: {name} | driver {drv}")
    if driver_major(drv) < 555:
        raise RuntimeError("O ajuste de clock precisa do driver NVIDIA 555 ou mais novo.")
    nvml.reset_all()
    stress = GpuStress()
    log("Calibrando o teste...")
    stress.calibrate()
    stress.make_reference()
    backend = HardwareBackend(nvml, stress, log=log)
    log(f"Limite de temperatura da GPU neste teste: {backend.temp_stop} °C")
    return backend, nvml, nvml.max_clock_mhz(NVML_CLOCK_GRAPHICS), name, drv


def validate_cpu(prof: profiles.Profile, fast: bool, log: Log) -> dict:
    from .cpu_stress import run_cpu_stress
    seconds = 60 if fast else 120
    log(f"Validando a CPU no perfil Desempenho por {seconds} s...")
    windows.activate_scheme(prof.scheme_guid)
    before = windows.cpu_temperature_c()
    res = run_cpu_stress(seconds)
    after = windows.cpu_temperature_c()
    log(f"  {res.workers} núcleos lógicos, {'sem erros' if res.ok else 'COM ERROS'}; "
        f"temperatura aproximada {after if after is not None else '?'} °C")
    if after is not None and after >= LIMITS.cpu_temp_stop_c:
        log("  A CPU ficou muito quente. Limpe as ventoinhas e use o perfil Equilibrado.")
    return {"ok": res.ok, "nucleos": res.workers, "temp_antes": before, "temp_depois": after}


# ----------------------------------------------------------------------
def active_profile() -> str | None:
    try:
        with open(profiles.config_path(), encoding="utf-8") as fh:
            return json.load(fh).get("perfil_ativo")
    except (OSError, ValueError):
        return None


def apply_named(name: str, nvml=None, log: Log = print) -> list[str]:
    profs = profiles.load_profiles()
    if not profs:
        return ["Ainda não há perfis. Rode a otimização primeiro."]
    own = nvml is None
    if own:
        nvml = open_nvml(log)
    warnings = profiles.apply_profile(profs[name], nvml)
    with open(profiles.config_path(), encoding="utf-8") as fh:
        data = json.load(fh)
    data["perfil_ativo"] = name
    with open(profiles.config_path(), "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)
    if own and nvml:
        nvml.close()
    return warnings


def apply_saved() -> None:
    name = active_profile()
    if name:
        apply_named(name)


def restore(nvml=None) -> None:
    own = nvml is None
    if own:
        nvml = open_nvml()
    if nvml:
        nvml.reset_all()
        if own:
            nvml.close()
    profs = profiles.load_profiles()
    if profs:
        profiles.remove_schemes(profs)
    windows.remove_startup()
    try:
        os.remove(profiles.config_path())
    except OSError:
        pass


def install_startup() -> None:
    exe = sys.executable
    pythonw = os.path.join(os.path.dirname(exe), "pythonw.exe")
    if os.path.exists(pythonw):
        exe = pythonw
    script = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "run.py"))
    windows.install_startup(f'"{exe}" "{script}" --aplicar-salvo')
