"""Curva de eficiência da CPU: define o limite da CPU no Equilibrado.

Problema que isto resolve: no modo Equilibrado da ASUS, a CPU de muitos
notebooks pode usar quase a mesma potência do Turbo (no TUF F16 de teste,
88 W contra 86 W, os dois a 95 °C). Isso quebra o princípio do Equilibrado:
"só o necessário, sem exagerar no consumo".

Como funciona (o mesmo raciocínio da curva da GPU):
  1. Espera a CPU esfriar (logo antes, a GPU passou meia hora esquentando o
     notebook; medir quente dá números falsos).
  2. Com o perfil Equilibrado ativo (plano do Windows + modo Equilibrado da
     ASUS), mede a CPU em todos os núcleos SEM limite: desempenho, consumo,
     temperatura e clock médio.
  3. Mede de novo com a preferência de energia (EPP) do Windows mais
     voltada para economia: 70 e 85 (o Equilibrado começa em 50). A EPP diz
     ao processador o quanto ele deve preferir economia na escolha do clock.
     Tarefas leves continuam chegando ao clock máximo (só sobem um pouco
     mais devagar); em carga pesada e longa o processador escolhe clocks
     menores, que gastam bem menos energia por conta feita.
  4. Escolhe o ponto de maior desempenho por watt que ainda entrega pelo
     menos 85% do desempenho do ponto de partida ("sem cortes agressivos").

Por que não o limite de potência da BIOS (v0.4.1): no TUF F16 de teste a
BIOS manteve o limite escrito mesmo depois da troca de modo, e a CPU ficou
presa em ~23 W até reiniciar o notebook.

Por que não o clock máximo do Windows: ele também corta o clock das tarefas
leves (um núcleo só), e isso seria um corte agressivo para o Equilibrado.
A EPP é uma opção oficial do Windows, gravada no plano de energia do perfil:
some ao trocar de plano e não fica presa.
"""

from __future__ import annotations

import threading
import time
from dataclasses import dataclass
from typing import Callable

from .safety import LIMITS, SafetyLimits

Log = Callable[[str], None]
Event = Callable[[dict], None]

COOL_C = 60          # temperatura da CPU para começar a curva


@dataclass
class CpuPoint:
    rate: float              # milhões de iterações por segundo (todos os núcleos)
    watts: float | None      # consumo médio do processador
    temp: int | None         # temperatura máxima
    mhz: int | None          # clock médio


class RealCpuBackend:
    """Mede a CPU de verdade com o perfil Equilibrado ativo."""

    def __init__(self, scheme_guid: str, asus=None, mode: int | None = None):
        from . import windows
        from .sensors import CpuPowerMeter, base_cpu_mhz

        self.guid = scheme_guid
        self.asus = asus
        windows.activate_scheme(scheme_guid)
        if asus is not None and mode is not None:
            asus.set_mode(mode)
        self.meter = CpuPowerMeter()
        self.base = base_cpu_mhz()

    @property
    def can_measure(self) -> bool:
        return self.meter.available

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

    def set_epp(self, epp: int) -> bool:
        from . import windows
        ok = windows.set_cpu_epp(self.guid, epp)
        windows.activate_scheme(self.guid)
        return ok


class DemoCpuBackend:
    """CPU simulada (modo demonstração): parecida com a do TUF F16 de teste."""

    SPEED = 20

    def __init__(self, ignores_epp: bool = False):
        self.ignores_epp = ignores_epp
        self.epp = 50
        self.can_measure = True

    def cool_down(self, max_seconds: float, should_stop) -> int | None:
        return 55

    def measure(self, seconds: float) -> CpuPoint:
        time.sleep(seconds / self.SPEED)
        full_w, full_mhz = 88.0, 3900
        f = 1.0 if self.ignores_epp else 1.0 - max(0, self.epp - 50) * 0.006   # EPP 85 -> 79% do clock
        watts = round(14 + (full_w - 14) * f ** 2.6, 1)    # consumo cresce mais rápido que o clock
        return CpuPoint(rate=round(58.0 * f, 2), watts=watts, temp=int(62 + 33 * f ** 2), mhz=int(full_mhz * f))

    def set_epp(self, epp: int) -> bool:
        self.epp = epp
        return True


def choose(points: list[dict], min_perf: float = LIMITS.balanced_min_perf) -> dict | None:
    """Ponto de maior desempenho por watt com pelo menos `min_perf` do de partida.

    points: [{"limite", "rate", "watts", ...}], limite 0 = ponto de partida.
    Devolve o ponto escolhido (o de partida se nenhum ajuste valer a pena).
    """
    ok = [p for p in points if p.get("rate") and p.get("watts") and p.get("valido", True)]
    ref = next((p for p in ok if not p["limite"]), None)
    if ref is None:
        return None
    for p in ok:
        p["perf_pct"] = round(100 * p["rate"] / ref["rate"], 1)
        p["eff"] = round(p["rate"] / p["watts"], 4)
        p["consumo_pct"] = round(100 * p["watts"] / ref["watts"], 1)
    good = [p for p in ok if p["rate"] >= min_perf * ref["rate"]]
    # empate de eficiência (diferença menor que 2%): fica o mais rápido
    best = max(good, key=lambda p: p["eff"])
    near = [p for p in good if p["eff"] >= best["eff"] * 0.98]
    return max(near, key=lambda p: p["rate"])


def sweep(backend, fast: bool, log: Log, on_event: Event, should_stop: Callable[[], bool],
          limits: SafetyLimits = LIMITS, start_epp: int = 50) -> dict:
    """Roda a curva da CPU. Devolve o resumo para o relatório, com
    "perfil": o ajuste da CPU para o Equilibrado ({} = fica como está).

    Cada ponto guarda em "limite" a EPP testada (0 = ponto de partida)."""
    seconds = 12 if fast else limits.cpu_sweep_seconds
    out = {"pontos": [], "tipo": "epp", "perfil": {}, "suportado": False, "motivo": ""}
    if not getattr(backend, "can_measure", True):
        out["motivo"] = "Este PC não informa o consumo da CPU: o Equilibrado fica com o ajuste padrão."
        log("  " + out["motivo"])
        return out

    def point(epp: int) -> dict:
        on_event({"tipo": "teste", "fase": "cpu", "segundos": seconds, "limite": epp, "medida": "epp"})
        m = backend.measure(seconds)
        p = {"medida": "epp" if epp else "referencia", "limite": epp, "epp": epp or start_epp,
             "rate": m.rate, "watts": m.watts, "temp": m.temp, "mhz": m.mhz, "valido": True}
        on_event({"tipo": "ponto_cpu", **p})
        log(f"  EPP {p['epp']:>3}{' (partida)' if not epp else '          '}: {m.rate} M it/s, "
            f"{m.watts if m.watts is not None else '?'} W, {m.temp if m.temp else '?'} °C, "
            f"{m.mhz if m.mhz else '?'} MHz")
        return p

    log(f"Curva da CPU no perfil Equilibrado ({seconds:.0f} s por ponto)...")
    t = backend.cool_down(45 if fast else 150, should_stop)
    if t is not None:
        log(f"  CPU a {t} °C antes de medir." + (" Ainda quente: a curva pode sair conservadora." if t > COOL_C else ""))
    log("  Aquecendo a CPU...")
    backend.measure(5 if fast else 8)
    if should_stop():
        return out
    points = [point(0)]
    if not points[0]["watts"]:
        out["motivo"] = "Não foi possível medir o consumo da CPU: o Equilibrado fica com o ajuste padrão."
        log("  " + out["motivo"])
        out["pontos"] = points
        return out
    try:
        for epp in limits.cpu_epp_values:
            if should_stop():
                break
            if not backend.set_epp(epp):
                log("  Este Windows não tem o ajuste de preferência de energia.")
                break
            points.append(point(epp))
    finally:
        try:
            backend.set_epp(start_epp)      # volta ao ponto de partida mesmo se algo falhar
        except Exception:
            pass

    out["pontos"] = points
    if should_stop():
        return out
    best = choose(points, limits.balanced_min_perf)
    out["suportado"] = len(points) > 1
    if best is None or not best["limite"]:
        out["motivo"] = ("Nenhum ajuste melhorou a eficiência sem cortar mais de 15% do desempenho: "
                         f"o Equilibrado fica com EPP {start_epp}.")
    else:
        out["perfil"] = {"epp": best["limite"]}
        out["motivo"] = (f"Equilibrado: preferência de energia {best['limite']}: "
                         f"{best['perf_pct']:.0f}% do desempenho com {best['consumo_pct']:.0f}% do consumo.")
    log("  " + out["motivo"])
    return out
