"""Operações do PerfilCerto, sem interface.

A janela (server.py), o modo texto (app.py) e o ícone da bandeja (tray.py)
chamam as mesmas funções daqui. Nada neste arquivo pergunta coisas ao
usuário: as confirmações ficam por conta de cada interface.

Cada otimização cria uma pasta própria em
%LOCALAPPDATA%\\PerfilCerto\\relatorios\\AAAA-MM-DD_HHMMSS\\ com:
  relatorio.json  - tudo o que aconteceu (lido pela aba Relatórios)
  relatorio.txt   - o mesmo em texto simples
  log.txt         - o registro completo da execução
O relatorio.json é regravado a cada passo: mesmo que o PC trave ou a janela
seja fechada, o que foi feito até ali fica salvo.
"""

from __future__ import annotations

import datetime as dt
import json
import os
import shutil
import sys
import time
from typing import Callable

from . import __version__, profiles, windows
from .safety import LIMITS

Log = Callable[[str], None]
Event = Callable[[dict], None]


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
# Relatórios
class RunReport:
    """Relatório de uma execução, gravado aos poucos."""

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
        self.save()

    def log(self, msg: str) -> None:
        if not self._log.closed:
            self._log.write(f"[{dt.datetime.now():%H:%M:%S}] {msg}\n")
            self._log.flush()

    def save(self) -> None:
        """Grava o estado atual (chamado a cada passo)."""
        self.data["duracao_min"] = round((dt.datetime.now() - self.started).total_seconds() / 60, 1)
        tmp = os.path.join(self.folder, "relatorio.json.tmp")
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(self.data, fh, indent=2, ensure_ascii=False)
        os.replace(tmp, os.path.join(self.folder, "relatorio.json"))
        with open(os.path.join(self.folder, "relatorio.txt"), "w", encoding="utf-8") as fh:
            fh.write(report_text(self.data))

    def finish(self, profs: dict | None = None) -> None:
        self.data["fim"] = dt.datetime.now().isoformat(timespec="seconds")
        if profs:
            self.data["perfis"] = {k: vars(v) for k, v in profs.items()}
        self.save()
        self._log.close()


def report_text(d: dict) -> str:
    if d.get("tipo") == "diagnostico":
        return diagnostic_text(d)
    if d.get("tipo") == "pontuacao":
        from .benchmark import text
        return text(d)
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
            f"Usado (com margem): núcleo +{d.get('final_nucleo', 0)} MHz, memória +{d.get('final_memoria', 0)} MHz",
        ]
    ef = d.get("eficiencia")
    if ef and ef.get("pontos"):
        lines += ["", "Varredura de eficiência da GPU:",
                  "  limite      clock    desempenho   consumo   desempenho/W   resultado"]
        ref = next((p for p in ef["pontos"] if p["frac"] == 1.0 and p["ok"] and p["rate"]), None)
        for p in ef["pontos"]:
            cap = f"{p['cap']} MHz" if p["cap"] else "sem limite"
            if p["ok"]:
                perf = f"{100 * p['rate'] / ref['rate']:>6.1f} %" if ref else "     - "
                eff = f"{p['rate'] / p['watts']:>8.3f}" if p["watts"] else "       -"
                lines.append(f"  {cap:<11} {p['clock']:>5} MHz  {perf}   "
                             f"{p['watts']:>5.1f} W   {eff}       ok")
            else:
                lines.append(f"  {cap:<11} {p['clock']:>5} MHz        -          -          -          FALHOU ({p['reason']})")
        if ef.get("motivo"):
            lines.append(f"  {ef['motivo']}")
    ec = d.get("eficiencia_cpu")
    if ec and ec.get("pontos"):
        lines += ["", "Curva da CPU (modo da ASUS do perfil Equilibrado):",
                  "  Medição                 Desempenho  Consumo   Temp.   Clock médio"]
        for p in ec["pontos"]:
            label = p.get("rotulo") or (f"EPP {p.get('epp', p['limite'])}" if p.get("medida") in ("epp", "referencia")
                                        else str(p.get("limite")))
            perf = f"{p['perf_pct']:5.1f} %" if p.get("perf_pct") is not None else "    -  "
            lines.append(f"  {label:<22}  {perf}    {str(p.get('watts') or '-'):>5} W   "
                         f"{str(p.get('temp') or '-'):>3} °C   {str(p.get('mhz') or '-'):>5} MHz"
                         + ("" if p.get("valido", True) else "   (não vale)"))
        if ec.get("gpu"):
            lines.append(f"  GPU no Silencioso: {ec['gpu']['pct']:.0f}% do desempenho no Equilibrado.")
    if ec and ec.get("motivo"):
        lines.append(f"  {ec['motivo']}")
    if d.get("perfis"):
        lines += ["", "Perfis:"]
        for key, p in d["perfis"].items():
            cap = f"clock máx. {p['gpu_clock_cap_mhz']} MHz" if p.get("gpu_clock_cap_mhz") else "sem limite de clock"
            cpu = f", CPU máx. {p['cpu_freq_cap_mhz']} MHz" if p.get("cpu_freq_cap_mhz") else ""
            modo = {0: "Equilibrado", 1: "Turbo", 2: "Silencioso"}.get(p.get("asus_mode"))
            cpu += f", modo {modo} da ASUS" if modo else ""
            lines.append(f"  {profiles.DISPLAY.get(key, key)}: turbo modo {p['boost_mode']}, EPP {p.get('epp', '-')}, "
                         f"GPU núcleo +{p['core_offset']}, memória +{p['mem_offset']}, {cap}{cpu}")
    if d.get("cpu"):
        c = d["cpu"]
        temp = c.get("temp_depois")
        temp_txt = "sensor indisponível" if not c.get("temp_confiavel", True) or temp is None else f"{temp} °C"
        lines += ["", f"CPU: {c['nucleos']} núcleos lógicos, {'sem erros' if c['ok'] else 'COM ERROS'}, "
                      f"temperatura {temp_txt}"]
        if c.get("potencia_w"):
            lines.append(f"  Consumo do processador sob carga: {c['potencia_w']} W")
    lines += ["", "Passos testados:"]
    for s in d.get("passos", []):
        status = "ok" if s["ok"] else f"FALHOU ({s['reason']})"
        band = f"{s['bandwidth_gbps']:.0f} GB/s" if s.get("bandwidth_gbps") else "-"
        lines.append(f"  {s['fase']:<9} núcleo +{s['core']:<4} memória +{s['mem']:<4} "
                     f"{s['max_gpu_temp']:>3} °C  {band:>9}  {status}")
    return "\n".join(lines) + "\n"


def diagnostic_text(d: dict) -> str:
    lines = [f"Diagnóstico do PerfilCerto {d.get('versao')} - {d.get('inicio')}",
             f"Resultado: {d.get('resultado')} ({d.get('mensagem', '')})", ""]
    grupo = None
    for c in d.get("verificacoes", []):
        if c["grupo"] != grupo:
            grupo = c["grupo"]
            lines.append(grupo)
        lines.append(f"  [{c['estado'].upper():>5}] {c['nome']}: {c['detalhe']}")
    if d.get("capacidades"):
        lines += ["", "Funções liberadas neste PC:"]
        lines += [f"  {'sim' if v else 'não'}  {k}" for k, v in d["capacidades"].items()]
    return "\n".join(lines) + "\n"


def migrate_legacy_report() -> None:
    """Move o relatório da v0.1 (que ficava solto na pasta principal) para o histórico."""
    root = profiles.data_dir()
    old_json = os.path.join(root, "relatorio.json")
    if not os.path.exists(old_json):
        return
    try:
        with open(old_json, encoding="utf-8") as fh:
            d = json.load(fh)
    except (OSError, ValueError):
        return
    when = dt.datetime.fromtimestamp(os.path.getmtime(old_json))
    rid = when.strftime("%Y-%m-%d_%H%M%S")
    folder = os.path.join(reports_dir(), rid)
    os.makedirs(folder, exist_ok=True)
    d.setdefault("versao", "0.1.0")
    d.update(id=rid, tipo="otimizacao", inicio=d.get("data") or when.isoformat(timespec="seconds"))
    with open(os.path.join(folder, "relatorio.json"), "w", encoding="utf-8") as fh:
        json.dump(d, fh, indent=2, ensure_ascii=False)
    old_txt = os.path.join(root, "relatorio.txt")
    if os.path.exists(old_txt):
        shutil.move(old_txt, os.path.join(folder, "relatorio.txt"))
    os.remove(old_json)


def list_reports() -> list[dict]:
    migrate_legacy_report()
    out = []
    for name in sorted(os.listdir(reports_dir()), reverse=True):
        path = os.path.join(reports_dir(), name, "relatorio.json")
        try:
            with open(path, encoding="utf-8") as fh:
                d = json.load(fh)
        except (OSError, ValueError):
            continue
        item = {k: d.get(k) for k in ("id", "tipo", "inicio", "duracao_min", "resultado",
                                      "final_nucleo", "final_memoria", "gpu", "versao")}
        if d.get("resultados"):
            item["melhor"] = max(r.get("total", 0) for r in d["resultados"])
        out.append(item)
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


def export_dir() -> str:
    """Pasta Downloads do usuário (ou Documentos); no modo demo/teste, dentro da pasta de dados."""
    if os.environ.get("PERFILCERTO_DATA"):
        path = os.path.join(profiles.data_dir(), "exportados")
    else:
        home = os.environ.get("USERPROFILE") or os.path.expanduser("~")
        path = next((p for p in (os.path.join(home, "Downloads"), os.path.join(home, "Documents"))
                     if os.path.isdir(p)), home)
    os.makedirs(path, exist_ok=True)
    return path


def export_report_txt(report_id: str, nvml=None, demo: bool = False) -> str | None:
    """Exporta um relatório para um .txt fácil de achar e de enviar.

    No diagnóstico, junta as informações do sistema e as funções liberadas,
    para quem for analisar ter tudo num arquivo só.
    """
    d = load_report(report_id)
    if d is None:
        return None
    from . import sysinfo
    kind = d.get("tipo") if d.get("tipo") in ("diagnostico", "pontuacao") else "otimizacao"
    lines = [report_text(d).rstrip(), ""]
    try:
        groups = sysinfo.demo() if demo else sysinfo.collect(nvml)
        lines += ["=" * 60, "Informações do sistema", "=" * 60]
        for g in groups:
            lines.append(g["grupo"])
            lines += [f"  {k}: {v}" for k, v in g["itens"]]
    except Exception as exc:  # o relatório sai mesmo sem as informações extras
        lines.append(f"(não foi possível ler as informações do sistema: {exc})")
    lines += ["", f"Exportado pelo PerfilCerto {__version__} em {dt.datetime.now():%Y-%m-%d %H:%M:%S}"]
    path = os.path.join(export_dir(), f"PerfilCerto_{kind}_{d['id']}.txt")
    with open(path, "w", encoding="utf-8-sig") as fh:   # com BOM: acentos certos no Bloco de Notas
        fh.write("\n".join(lines) + "\n")
    return path


def show_in_explorer(path: str) -> None:
    if sys.platform == "win32":
        import subprocess
        subprocess.Popen(["explorer", f"/select,{path}"])


def open_reports_folder() -> None:
    if sys.platform == "win32":
        os.startfile(reports_dir())  # type: ignore[attr-defined]


# ----------------------------------------------------------------------
# Varredura de eficiência
def choose_caps(points: list[dict], min_perf: float = LIMITS.balanced_min_perf) -> tuple[int, int, str]:
    """Escolhe os limites de clock do Economia e do Equilibrado.

    points: [{"cap", "frac", "ok", "rate", "watts"}], frac 1.0 = sem limite.
    Devolve (cap_economia, cap_equilibrado, explicação). 0 = sem limite.

    - Equilibrado: entre os pontos que entregam pelo menos `min_perf` do
      desempenho máximo, o de maior desempenho por watt. Empate: o mais rápido.
    - Economia (v0.4.1): o ponto de maior desempenho por watt de toda a curva.
      Abaixo dele, a placa gasta quase o mesmo e entrega menos (o consumo
      fixo da placa passa a pesar mais que o ganho de baixar o clock).
    """
    ok = [p for p in points if p["ok"] and p["rate"] > 0 and p["watts"] > 0]
    ref = next((p for p in ok if p["frac"] == 1.0), None)
    if ref is None:
        return 0, 0, "Sem medição no clock máximo: limites calculados por regra."
    for p in ok:
        p["perf_pct"] = round(100 * p["rate"] / ref["rate"], 1)
        p["eff"] = round(p["rate"] / p["watts"], 4)
    good = [p for p in ok if p["rate"] >= min_perf * ref["rate"]]
    best = max(good, key=lambda p: (round(p["eff"], 4), p["frac"]))
    eco = max(ok, key=lambda p: (round(p["eff"], 4), -p["frac"]))
    if eco["frac"] > best["frac"]:
        eco = best
    return (eco["cap"] if eco["frac"] < 1.0 else 0,
            best["cap"] if best["frac"] < 1.0 else 0,
            f"Equilibrado: {best['perf_pct']:.0f}% do desempenho máximo com "
            f"{100 * best['watts'] / ref['watts']:.0f}% do consumo. "
            f"Economia: {eco['perf_pct']:.0f}% com {100 * eco['watts'] / ref['watts']:.0f}% "
            f"(o ponto mais eficiente).")


def efficiency_sweep(backend, core: int, mem: int, fmax: int, seconds: float,
                     log: Log, on_event: Event, should_stop: Callable[[], bool]) -> dict:
    """Mede desempenho e consumo da GPU em vários limites de clock."""
    from .nvml import NvmlError

    fracs = LIMITS.sweep_fractions
    points = []
    log(f"Varredura de eficiência: {len(fracs)} limites de clock, {seconds:.0f} s cada "
        f"(clock máximo medido: {fmax} MHz).")
    backend.apply(core, mem)
    for i, frac in enumerate(fracs):
        if should_stop():
            break
        cap = 0 if frac == 1.0 else int(fmax * frac)
        on_event({"tipo": "teste", "fase": "eficiencia", "core": core, "mem": mem,
                  "segundos": seconds, "cap": cap, "indice": i, "total": len(fracs)})
        log(f"Testando limite {'sem limite' if not cap else f'{cap} MHz'}...")
        try:
            out = backend.measure(cap, seconds)
        except NvmlError as exc:
            log(f"  A GPU não aceita limitar o clock ({exc}). Usando limites por regra.")
            backend.apply(0, 0)
            return {"pontos": points, "suportado": False,
                    "motivo": "A GPU não aceitou limitar o clock; limites calculados por regra."}
        p = {"frac": frac, "cap": cap, "ok": out.ok, "reason": out.reason, "clock": out.max_core_mhz,
             "rate": out.alu_rate, "watts": out.avg_power_w, "temp": out.max_gpu_temp}
        points.append(p)
        if not out.ok and out.reason == "driver":
            backend.recover()
            backend.apply(core, mem)
        on_event({"tipo": "ponto", **p})
    backend.apply(0, 0)
    eco, bal, why = choose_caps(points)
    log("  " + why)
    return {"pontos": points, "suportado": True, "economia_cap": eco, "equilibrado_cap": bal, "motivo": why}


# ----------------------------------------------------------------------
def optimize(fast: bool, log: Log, on_event: Event | None = None,
             should_stop: Callable[[], bool] | None = None, backend_factory=None,
             demo: bool = False) -> dict:
    """Roda a otimização completa e devolve o relatório.

    `backend_factory(log)` permite trocar o hardware real por um simulado
    (modo demonstração). Ele devolve (backend, nvml_ou_None, max_clock, nome, driver).
    Com `demo=True` nada é alterado no Windows (planos de energia, CPU, GPU).
    """
    from .tuner import Checkpoint, Tuner

    report = RunReport("otimizacao")
    should_stop = should_stop or (lambda: False)
    outer_event = on_event or (lambda e: None)

    def _log(msg: str) -> None:
        report.log(msg)
        log(msg)

    def _event(e: dict) -> None:
        if e["tipo"] == "passo":
            report.data["passos"].append({k: v for k, v in e.items() if k != "tipo"})
            report.save()
        elif e["tipo"] == "ponto":
            report.data.setdefault("eficiencia", {"pontos": []})["pontos"].append(
                {k: v for k, v in e.items() if k != "tipo"})
            report.save()
        outer_event(e)

    profs = None
    backend = None
    try:
        if not demo:
            _ensure_gpu_on(_log)
            _turbo_for_gpu_test(_log)
        setup = (backend_factory or _real_backend)(_log)
        if setup is None:
            report.data["resultado"] = "sem-gpu"
            report.data["mensagem"] = "Sem GPU NVIDIA compatível: só os perfis de CPU foram criados."
            profs = profiles.build_profiles(0, 0, 0, 0)
            _keep_guids(profs)
            if not demo:
                for w in profiles.ensure_schemes(profs):
                    _log(w)
            profiles.save_profiles(profs, {"perfil_ativo": "equilibrado"})
            return report.data
        backend, nvml, max_clock, name, drv = setup
        report.data.update({"gpu": name, "driver": drv, "rapido": fast})
        report.save()

        if hasattr(backend, "stress_engine"):
            backend.stress_engine.stop_check = should_stop
        elif hasattr(backend, "stop_check"):
            backend.stop_check = should_stop

        cp = Checkpoint(os.path.join(profiles.data_dir(), "checkpoint.json"))
        tuner = Tuner(backend, cp, LIMITS,
                      step_seconds=30 if fast else 60, confirm_seconds=180 if fast else 300,
                      log=_log, on_event=_event, should_stop=should_stop)
        t0 = time.monotonic()
        result = tuner.run()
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
        report.save()

        # Varredura de eficiência (define Economia e Equilibrado)
        fmax = max([s.get("max_core_mhz", 0) for s in result.steps
                    if s["ok"] and s["core"] == core] or [0]) or max_clock
        sweep = {"pontos": [], "suportado": False, "motivo": "Varredura não executada."}
        if result.status in ("ok", "sem-suporte", "temperatura") and fmax:
            outer_event({"tipo": "fase", "fase": "eficiencia"})
            sweep = efficiency_sweep(backend, core, mem, fmax,
                                     (15 if fast else LIMITS.sweep_seconds), _log, _event, should_stop)
        if should_stop():
            report.data.update(resultado="cancelado", mensagem="Teste cancelado durante a varredura.")
            return report.data
        report.data["eficiencia"] = sweep
        eco_cap, bal_cap = sweep.get("economia_cap"), sweep.get("equilibrado_cap")
        if not sweep.get("suportado") or eco_cap is None:
            eco_cap, bal_cap = profiles.fallback_caps(max_clock)

        profs = profiles.build_profiles(core, mem, eco_cap, bal_cap)
        _keep_guids(profs)
        outer_event({"tipo": "fase", "fase": "cpu"})
        if not demo:
            _log("Criando os planos de energia do Windows...")
            for w in profiles.ensure_schemes(profs):
                _log(w)

        # Curva da CPU (define o limite da CPU no Equilibrado)
        def gpu_check(mode: int) -> float | None:
            """Desempenho da GPU com o limite de clock do Equilibrado (para comparar modos)."""
            try:
                out = backend.measure(bal_cap or 0, 15 if fast else 25)
                return out.alu_rate if out.ok else None
            except Exception:
                return None

        cpu_curve = run_cpu_sweep(profs["equilibrado"], fast, _log, _event, should_stop, demo,
                                  gpu_check=None if demo else gpu_check)
        report.data["eficiencia_cpu"] = cpu_curve
        report.save()
        if should_stop():
            report.data.update(resultado="cancelado", mensagem="Teste cancelado durante a curva da CPU.")
            return report.data
        for key, value in cpu_curve.get("perfil", {}).items():
            setattr(profs["equilibrado"], key, value)

        if demo:
            report.data["cpu"] = {"ok": True, "nucleos": 16, "temp_antes": None, "temp_depois": None,
                                  "temp_confiavel": False, "potencia_w": None}
        else:
            report.data["cpu"] = validate_cpu(profs["desempenho"], fast, _log)
        # otimizar = usar os perfis do PerfilCerto (a chave volta para eles)
        profiles.save_profiles(profs, {"perfil_ativo": "equilibrado", "fonte": "perfilcerto"})
        if not demo:
            for warn in apply_named("equilibrado", nvml=nvml, log=_log):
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
        if backend is not None and hasattr(backend, "stress_engine"):
            backend.stress_engine.close()
        report.log(f"Relatório salvo em {report.folder}")
        report.finish(profs)
        log(f"Relatório salvo em {report.folder}")


def run_cpu_sweep(prof: profiles.Profile, fast: bool, log: Log, on_event: Event,
                  should_stop: Callable[[], bool], demo: bool = False,
                  gpu_check: Callable[[int], float | None] | None = None) -> dict:
    """Curva da CPU: qual modo da ASUS o Equilibrado usa (ver cpu_sweep.py)."""
    from . import cpu_sweep

    if demo:
        return cpu_sweep.sweep(cpu_sweep.DemoCpuBackend(), fast, log, on_event, should_stop,
                               gpu_check=lambda mode: 100.0 if mode == 0 else 96.0)
    from .asus import open_asus
    from .diagnostics import load_capabilities

    asus = open_asus()
    caps = load_capabilities() or {}
    use_asus = asus is not None and caps.get("asus_modos", True)
    try:
        backend = cpu_sweep.RealCpuBackend(prof.scheme_guid, asus if use_asus else None)
        if use_asus and gpu_check is not None:
            def check(mode: int, _inner=gpu_check):
                asus.set_mode(mode)
                time.sleep(2)
                return _inner(mode)
        else:
            check = None
        return cpu_sweep.sweep(backend, fast, log, on_event, should_stop, gpu_check=check)
    except Exception as exc:
        log(f"  A curva da CPU falhou ({exc}); o Equilibrado fica no modo Equilibrado da ASUS.")
        return {"pontos": [], "tipo": "modo", "perfil": {}, "suportado": False,
                "motivo": f"A curva da CPU falhou: {exc}"}
    finally:
        if asus is not None:
            asus.close()


def _keep_guids(profs: dict) -> None:
    old = profiles.load_profiles() or {}
    for key, prof in profs.items():  # reaproveita planos criados antes
        if key in old:
            prof.scheme_guid = old[key].scheme_guid


def _turbo_for_gpu_test(log: Log) -> None:
    """Teste da GPU no modo Turbo da ASUS: ventoinhas no máximo de fábrica.

    No v0.4.1 o teste rodou no modo do perfil ativo (Equilibrado), a GPU bateu
    87 °C e a busca parou cedo (+90 MHz em vez de +300). O Turbo é um modo
    de fábrica; a curva da CPU depois troca para o modo Equilibrado.
    """
    from .asus import MODE_TURBO, open_asus
    from .diagnostics import load_capabilities

    if not (load_capabilities() or {}).get("asus_modos", True):
        return
    asus = open_asus()
    if asus is None:
        return
    try:
        if asus.mode_supported() and asus.set_mode(MODE_TURBO):
            log("Modo Turbo da ASUS durante o teste da GPU (ventoinhas no máximo de fábrica).")
    except Exception:
        pass
    finally:
        asus.close()


def _ensure_gpu_on(log: Log, holder=None) -> None:
    """Religa a placa dedicada se ela estiver no modo Eco (a otimização e a
    pontuação precisam dela)."""
    from . import gpu_eco
    from .asus import open_asus

    asus = open_asus()
    if asus is None:
        return
    try:
        if gpu_eco.is_on(asus):
            own = holder is None
            holder = holder or gpu_eco.GpuHolder(opener=lambda: open_nvml(lambda m: None))
            gpu_eco.disable(asus, holder, log)
            if own:
                holder.close()
    finally:
        asus.close()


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
    """Carga em todos os núcleos com o perfil Desempenho ativo."""
    import threading

    from .cpu_stress import run_cpu_stress
    from .sensors import CpuPowerMeter

    from .asus import open_asus

    seconds = 60 if fast else 120
    log(f"Validando a CPU no perfil Desempenho por {seconds} s...")
    windows.activate_scheme(prof.scheme_guid)
    asus = open_asus()
    if asus is not None and prof.asus_mode is not None:
        try:
            asus.set_mode(prof.asus_mode)   # a validação roda no modo Turbo da ASUS
        except Exception:
            pass
    read_temp = (asus.cpu_temp if asus is not None else windows.cpu_temperature_c)
    before = read_temp()
    meter = CpuPowerMeter()
    watts: list[float] = []
    temps: list[float] = []
    stop = threading.Event()

    def sample():
        time.sleep(5)
        while not stop.is_set():
            w = meter.read_w()
            if w:
                watts.append(w)
            if asus is not None:      # temperatura DURANTE a carga (depois ela cai em 1 s)
                try:
                    t = asus.cpu_temp()
                    if t:
                        temps.append(t)
                except Exception:
                    pass
            stop.wait(1)

    threading.Thread(target=sample, daemon=True).start()
    res = run_cpu_stress(seconds, rounds=100_000)
    stop.set()
    after = max(temps) if temps else read_temp()
    if asus is not None:
        asus.close()
    # O sensor ACPI de muitos notebooks devolve um valor fixo: se não mudou
    # com a CPU a 100%, ele não serve. O sensor da ASUS é o da própria BIOS.
    reliable = before is not None and after is not None and (asus is not None or (after - before >= 3 and after > 40))
    power = round(sum(watts) / len(watts), 1) if watts else None
    log(f"  {res.workers} núcleos lógicos, {'sem erros' if res.ok else 'COM ERROS'}; "
        f"temperatura {after if reliable else 'indisponível (sensor do Windows não confiável)'}; "
        f"consumo {power if power else 'não disponível'} W")
    if reliable and after >= LIMITS.cpu_temp_stop_c:
        log("  A CPU ficou muito quente. Limpe as ventoinhas e use o perfil Equilibrado.")
    return {"ok": res.ok, "nucleos": res.workers, "temp_antes": before, "temp_depois": after,
            "temp_confiavel": reliable, "potencia_w": power}


# ----------------------------------------------------------------------
def active_profile() -> str | None:
    try:
        with open(profiles.config_path(), encoding="utf-8") as fh:
            return json.load(fh).get("perfil_ativo")
    except (OSError, ValueError):
        return None


def set_active(name: str) -> None:
    try:
        with open(profiles.config_path(), encoding="utf-8") as fh:
            data = json.load(fh)
    except (OSError, ValueError):
        data = {}
    data["perfil_ativo"] = name
    with open(profiles.config_path(), "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)


def factory_profile(name: str) -> profiles.Profile:
    """Perfil "de fábrica": o modo oficial da ASUS, o plano Equilibrado do Windows
    e a placa de vídeo sem nenhum ajuste (para comparar com o PerfilCerto)."""
    from .asus import PROFILE_MODE
    return profiles.Profile(name, boost_mode=windows.BOOST_AGGRESSIVE, epp=50, sched=windows.SCHED_AUTOMATIC,
                            asus_mode=PROFILE_MODE.get(name), scheme_guid=windows.BALANCED_SCHEME)


def manual_profile() -> profiles.Profile:
    """O perfil Manual, com o plano de energia dele criado e atualizado."""
    prof = profiles.load_manual() or profiles.default_manual()
    if sys.platform == "win32":
        # O plano só é regravado quando o Manual muda (ver save_manual): gravar
        # a cada troca custava ~20 chamadas do powercfg (v0.5.1).
        if not prof.scheme_guid or not windows.scheme_exists(prof.scheme_guid):
            prof.scheme_guid = windows.create_scheme("PerfilCerto - Manual")
            windows.set_cpu_policy(prof.scheme_guid, prof.boost_mode, prof.epp, prof.sched, prof.cpu_freq_cap_mhz)
            profiles.save_manual(prof)
    return prof


def resolve_profile(name: str) -> profiles.Profile | None:
    """O perfil que vale para este nome, conforme a fonte escolhida."""
    if name == profiles.MANUAL:
        return manual_profile()
    if profiles.source() == "fabrica":
        return factory_profile(name)
    return (profiles.load_profiles() or {}).get(name)


def apply_named(name: str, nvml=None, log: Log = print, asus=None, gpu=None,
                allow_eco: bool = True) -> list[str]:
    """Aplica um perfil salvo.

    gpu: GpuHolder do programa (a janela usa um só para tudo). Sem ele, a
         função abre e fecha a própria conexão com a NVML.
    allow_eco: False na pontuação (ela precisa medir a placa dedicada).
    """
    from . import gpu_eco
    from .asus import open_asus
    from .diagnostics import load_capabilities
    from .logbook import timed

    with timed("Montar o perfil"):
        prof = resolve_profile(name)
    if prof is None:
        return ["Ainda não há perfis. Rode a otimização primeiro (ou use os perfis de fábrica)."]
    own_gpu, own_asus = gpu is None, asus is None
    if own_gpu:
        gpu = gpu_eco.GpuHolder(nvml, opener=lambda: open_nvml(lambda m: None))
    if own_asus:
        asus = open_asus()
    caps = load_capabilities() or {}
    warnings: list[str] = []
    try:
        want_eco = (allow_eco and name == "economia" and profiles.source() == "perfilcerto"
                    and profiles.eco_gpu_enabled() and asus is not None and caps.get("asus_eco_gpu", True))
        eco_now = gpu_eco.is_on(asus)
        if eco_now and not want_eco:
            with timed("Religar a placa dedicada (modo Eco)"):
                ok_on = gpu_eco.disable(asus, gpu, log)
            if not ok_on:
                warnings.append("A placa de vídeo dedicada foi religada, mas ainda não respondeu; "
                                "os ajustes dela serão aplicados na próxima troca de perfil.")
        if want_eco and not eco_now:
            ok, why = gpu_eco.can_enable(asus, gpu.get())
            if ok:
                with timed("Aplicar CPU e modo da ASUS"):
                    warnings += profiles.apply_profile(prof, None, asus, caps, skip_gpu=True)
                with timed("Desligar a placa dedicada (modo Eco)"):
                    ok, msg = gpu_eco.enable(asus, gpu, log)
                if not ok:
                    warnings.append(msg)
                    warnings += profiles.apply_profile(prof, gpu.get(), None, caps)
            else:
                warnings.append(f"A placa de vídeo dedicada continua ligada: {why}")
                warnings += profiles.apply_profile(prof, gpu.get(), asus, caps)
        elif want_eco and eco_now:
            warnings += profiles.apply_profile(prof, None, asus, caps, skip_gpu=True)
        else:
            with timed("Aplicar CPU, modo da ASUS e GPU"):
                warnings += profiles.apply_profile(prof, gpu.get(), asus, caps)
        set_active(name)
    finally:
        if own_gpu and nvml is None:
            gpu.close()
        if own_asus and asus:
            asus.close()
    return warnings


def apply_saved() -> None:
    name = active_profile()
    if name:
        apply_named(name)


def restore(nvml=None, gpu=None) -> None:
    """Volta tudo ao padrão de fábrica."""
    from . import gpu_eco
    from .asus import open_asus

    asus = open_asus()
    if asus is not None:
        try:
            if gpu_eco.is_on(asus):
                holder = gpu or gpu_eco.GpuHolder(opener=lambda: open_nvml(lambda m: None))
                gpu_eco.disable(asus, holder, lambda m: None)
                nvml = nvml or holder.get()
            from .asus import MODE_BALANCED
            cfg = profiles.read_config()
            if cfg.get("limite_cpu_aplicado"):
                asus.reset_power_limits(MODE_BALANCED)   # padrão de fábrica: modo Equilibrado
            if cfg.get("curva_ventoinha_aplicada"):
                from . import fans
                factory = fans.factory_curves(asus, cfg)
                asus.set_mode(MODE_BALANCED)
                if factory:
                    for fan in fans.FANS:
                        asus.set_fan_curve(fan, factory[MODE_BALANCED][fan])
        except Exception:
            pass
        finally:
            asus.close()
    if gpu is not None and nvml is None:
        nvml = gpu.get()
    own = nvml is None
    if own:
        nvml = open_nvml()
    if nvml:
        nvml.reset_all()
        if own:
            nvml.close()
    profs = profiles.load_profiles() or {}
    manual = profiles.load_manual()
    if manual and manual.scheme_guid:
        profs = {**profs, profiles.MANUAL: manual}
    if profs:
        profiles.remove_schemes(profs)
    windows.remove_startup()
    try:
        os.remove(profiles.config_path())
    except OSError:
        pass


def python_gui_exe() -> str:
    """pythonw.exe (sem janela de console) quando existir."""
    pythonw = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
    return pythonw if os.path.exists(pythonw) else sys.executable


def run_script() -> str:
    return os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "run.py"))


def startup_command() -> str:
    """Comando da tarefa de inicialização (o .exe, ou pythonw + run.py)."""
    if getattr(sys, "frozen", False):
        return f'"{sys.executable}" --bandeja'
    return f'"{python_gui_exe()}" "{run_script()}" --bandeja'


def startup_target() -> str:
    """O que a tarefa de inicialização precisa conter para apontar para esta cópia."""
    return sys.executable if getattr(sys, "frozen", False) else run_script()


def install_startup() -> None:
    """Ao entrar no Windows: aplica o último perfil e mostra o ícone na bandeja."""
    windows.install_startup(startup_command())


# ----------------------------------------------------------------------
# Perfil Manual (v0.5)
def last_gpu_curve() -> list[dict]:
    """Pontos da curva de eficiência da GPU da última otimização (limite -> consumo)."""
    for r in list_reports():
        if r.get("tipo") not in (None, "otimizacao"):
            continue
        d = load_report(r["id"]) or {}
        pts = [p for p in ((d.get("eficiencia") or {}).get("pontos") or []) if p.get("ok") and p.get("rate")]
        ref = next((p for p in pts if p.get("frac") == 1.0), None)
        if pts and ref:
            return [{"cap": p.get("cap", 0), "frac": p.get("frac"), "watts": p.get("watts"),
                     "perf_pct": round(100 * p["rate"] / ref["rate"], 1), "clock": p.get("clock")}
                    for p in pts]
    return []


def manual_limits(asus=None, nvml=None) -> dict:
    """Faixas que o perfil Manual aceita neste notebook."""
    from . import fans
    tuned = (profiles.load_profiles() or {}).get("desempenho")
    cfg = profiles.read_config()
    factory = fans.factory_curves(asus, cfg) if asus is not None or cfg.get("curvas_fabrica") else None
    if factory and not cfg.get("curvas_fabrica"):
        profiles.write_config_values(curvas_fabrica={str(m): c for m, c in factory.items()})
    max_clock = None
    if nvml is not None:
        try:
            from .nvml import NVML_CLOCK_GRAPHICS
            max_clock = nvml.max_clock_mhz(NVML_CLOCK_GRAPHICS)
        except Exception:
            max_clock = None
    return {
        # offsets: até o que a otimização aprovou (com margem); para baixo, até -300
        "core_min": -300, "core_max": tuned.core_offset if tuned else 0,
        "mem_min": -500, "mem_max": tuned.mem_offset if tuned else 0,
        "gpu_clock_max": max_clock,
        "curva_gpu": last_gpu_curve(),
        "asus": asus is not None or bool(factory),
        "curvas_fabrica": ({str(m): {f: [list(p) for p in c] for f, c in v.items()} for m, v in factory.items()}
                           if factory else None),
        "piso": ({f: [list(p) for p in fans.floor_for(factory, f)] for f in fans.FANS} if factory else None),
    }


def save_manual(form: dict, asus=None, nvml=None) -> tuple[profiles.Profile, list[str]]:
    """Confere e guarda o perfil Manual. Levanta ValueError com a explicação."""
    from . import fans
    lim = manual_limits(asus, nvml)
    prof = profiles.load_manual() or profiles.default_manual()
    notes: list[str] = []

    def num(key, lo, hi, label):
        try:
            v = int(round(float(form.get(key, getattr(prof, key)) or 0)))
        except (TypeError, ValueError):
            raise ValueError(f"{label}: use um número.")
        if not lo <= v <= hi:
            raise ValueError(f"{label}: use um valor entre {lo} e {hi}.")
        return v

    mode = form.get("asus_mode", prof.asus_mode)
    prof.asus_mode = None if mode in (None, "", "null") else int(mode)
    if prof.asus_mode is not None and prof.asus_mode not in (0, 1, 2):
        raise ValueError("Modo da ASUS inválido.")
    prof.boost_mode = num("boost_mode", 0, 4, "Turbo da CPU")
    prof.epp = num("epp", 0, 100, "Preferência de energia")
    prof.sched = num("sched", 0, 5, "Agendamento")
    cap = num("cpu_freq_cap_mhz", 0, 6000, "Clock máximo da CPU")
    if cap and cap < 800:
        raise ValueError("Clock máximo da CPU: use 0 (sem limite) ou pelo menos 800 MHz.")
    prof.cpu_freq_cap_mhz = cap
    prof.core_offset = num("core_offset", lim["core_min"], lim["core_max"], "Offset do núcleo da GPU")
    prof.mem_offset = num("mem_offset", lim["mem_min"], lim["mem_max"], "Offset da memória da GPU")
    gcap = num("gpu_clock_cap_mhz", 0, lim["gpu_clock_max"] or 5000, "Clock máximo da GPU")
    if gcap and gcap < 300:
        raise ValueError("Clock máximo da GPU: use 0 (sem limite) ou pelo menos 300 MHz.")
    prof.gpu_clock_cap_mhz = gcap
    factory = None
    if lim["curvas_fabrica"]:
        factory = {int(m): {f: [tuple(p) for p in c] for f, c in v.items()}
                   for m, v in lim["curvas_fabrica"].items()}
    for fan in fans.FANS:
        key = f"fan_{fan}"
        curve = form.get(key, getattr(prof, key))
        if not curve:
            setattr(prof, key, None)
            continue
        if factory is None:
            raise ValueError("Curvas de ventoinha só em notebooks ASUS com as curvas de fábrica legíveis.")
        pts, n = fans.validate(curve, fans.floor_for(factory, fan))
        notes += [f"Ventoinha da {fan.upper()}: {x}" for x in n]
        setattr(prof, key, [list(p) for p in pts])
    if sys.platform == "win32" and prof.scheme_guid and windows.scheme_exists(prof.scheme_guid):
        windows.set_cpu_policy(prof.scheme_guid, prof.boost_mode, prof.epp, prof.sched, prof.cpu_freq_cap_mhz)
    profiles.save_manual(prof)
    return prof, notes
