"""Curva de eficiência da CPU (v0.4.1): define o limite da CPU no Equilibrado.

Problema que isto resolve: no modo Equilibrado da ASUS, a CPU de muitos
notebooks pode usar quase a mesma potência do Turbo (no TUF F16 de teste,
88 W contra 86 W, os dois a 95 °C). Isso quebra o princípio do Equilibrado:
"só o necessário, sem exagerar no consumo".

Como funciona (o mesmo raciocínio da curva da GPU):
  1. Com o perfil Equilibrado ativo (plano do Windows + modo Equilibrado da
     ASUS), mede a CPU em todos os núcleos SEM limite: desempenho, consumo,
     temperatura e clock médio.
  2. Mede de novo com limites menores. Dois jeitos de limitar, em ordem:
       a) potência pela BIOS da ASUS (PL1 = PL2 = 80%, 65%, 50% do consumo
          medido). É o melhor jeito: a CPU continua chegando ao clock máximo
          em tarefas leves e só é contida em carga pesada e longa;
       b) clock máximo pelo plano de energia do Windows (90%, 80%, 70% do
          clock medido), quando não é ASUS ou quando a BIOS ignora o limite.
     O primeiro ponto limitado confirma se a BIOS respeitou o limite: se o
     consumo medido passar o limite em mais de 15%, o PerfilCerto passa para
     o jeito (b).
  3. Escolhe o ponto de maior desempenho por watt que ainda entrega pelo
     menos 85% do desempenho sem limite ("sem cortes agressivos").

Segurança: os limites só REDUZEM o consumo. O limite curto do perfil (PL2)
fica no máximo 30% acima do longo e nunca acima do consumo medido com as
configurações de fábrica. Ao final, os limites de fábrica são restaurados.
"""

from __future__ import annotations

import threading
import time
from dataclasses import dataclass
from typing import Callable

from .safety import LIMITS, SafetyLimits

Log = Callable[[str], None]
Event = Callable[[dict], None]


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
        self.mode = mode
        windows.activate_scheme(scheme_guid)
        windows.set_cpu_freq_cap(scheme_guid, 0)
        windows.activate_scheme(scheme_guid)
        if asus is not None and mode is not None:
            asus.reset_power_limits(mode)
        self.meter = CpuPowerMeter()
        self.base = base_cpu_mhz()
        try:
            self.power_supported = asus is not None and mode is not None and asus.power_limits_supported()
        except Exception:
            self.power_supported = False

    @property
    def can_measure(self) -> bool:
        return self.meter.available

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
            stop.wait(4)     # os primeiros segundos ainda têm o pico curto (PL2)
            while not stop.is_set():
                w = self.meter.read_w()
                if w:
                    watts.append(w)
                if self.asus is not None:
                    try:
                        t = self.asus.cpu_temp()
                        if t:
                            temps.append(t)
                    except Exception:
                        pass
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

    def set_power(self, watts: int) -> bool:
        return bool(self.asus.set_power_limits(watts, watts))

    def reset_power(self) -> None:
        if self.asus is not None and self.mode is not None:
            self.asus.reset_power_limits(self.mode)

    def set_freq(self, mhz: int) -> bool:
        from . import windows
        ok = windows.set_cpu_freq_cap(self.guid, mhz)
        windows.activate_scheme(self.guid)
        return ok

    def reset_freq(self) -> None:
        self.set_freq(0)


class DemoCpuBackend:
    """CPU simulada (modo demonstração): parecida com a do TUF F16 de teste."""

    SPEED = 20

    def __init__(self, power_supported: bool = True, ignores_power: bool = False):
        self.power_supported = power_supported
        self.ignores_power = ignores_power
        self.power = 0
        self.freq = 0
        self.can_measure = True

    def measure(self, seconds: float) -> CpuPoint:
        time.sleep(seconds / self.SPEED)
        full_w, full_mhz = 88.0, 3900
        f = 1.0
        if self.power and not self.ignores_power:
            f = (self.power / full_w) ** (1 / 2.4)   # consumo cresce ~ f^2,4
        if self.freq:
            f = min(f, self.freq / full_mhz)
        watts = round(min(full_w, 14 + (full_w - 14) * f ** 2.4), 1)
        return CpuPoint(rate=round(58.0 * f, 2), watts=watts, temp=int(62 + 33 * f ** 2), mhz=int(full_mhz * f))

    def set_power(self, watts: int) -> bool:
        self.power = watts
        return True

    def reset_power(self) -> None:
        self.power = 0

    def set_freq(self, mhz: int) -> bool:
        self.freq = mhz
        return True

    def reset_freq(self) -> None:
        self.freq = 0


def choose(points: list[dict], min_perf: float = LIMITS.balanced_min_perf) -> dict | None:
    """Ponto de maior desempenho por watt com pelo menos `min_perf` do máximo.

    points: [{"limite", "rate", "watts", ...}], limite 0 = sem limite.
    Devolve o ponto escolhido (o de limite 0 se nenhum limite valer a pena).
    """
    ok = [p for p in points if p.get("rate") and p.get("watts")]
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
          limits: SafetyLimits = LIMITS) -> dict:
    """Roda a curva da CPU. Devolve o resumo para o relatório, com
    "perfil": os campos do limite da CPU para o Equilibrado ({} = sem limite)."""
    seconds = 12 if fast else limits.cpu_sweep_seconds
    out = {"pontos": [], "tipo": None, "perfil": {}, "suportado": False, "motivo": ""}
    if not getattr(backend, "can_measure", True):
        out["motivo"] = "Este PC não informa o consumo da CPU: o Equilibrado fica sem limite de CPU."
        log("  " + out["motivo"])
        return out

    def point(limit: int, kind: str) -> dict:
        on_event({"tipo": "teste", "fase": "cpu", "segundos": seconds, "limite": limit, "medida": kind})
        m = backend.measure(seconds)
        p = {"medida": kind, "limite": limit, "rate": m.rate, "watts": m.watts, "temp": m.temp, "mhz": m.mhz}
        on_event({"tipo": "ponto_cpu", **p})
        unit = "W" if kind == "potencia" else "MHz"
        log(f"  {('sem limite' if not limit else f'{limit} {unit}'):>12}: {m.rate} M it/s, "
            f"{m.watts if m.watts is not None else '?'} W, {m.temp if m.temp else '?'} °C")
        return p

    log(f"Curva da CPU no perfil Equilibrado ({seconds:.0f} s por ponto)...")
    log("  Aquecendo a CPU...")
    backend.measure(5 if fast else 8)
    if should_stop():
        return out
    ref = point(0, "referencia")
    if not ref["watts"]:
        out["motivo"] = "Não foi possível medir o consumo da CPU: o Equilibrado fica sem limite de CPU."
        log("  " + out["motivo"])
        return out
    points = [ref]
    kind = "potencia" if backend.power_supported else "clock"
    try:
        if kind == "potencia":
            log("  Limitando a potência pela BIOS da ASUS...")
            for frac in limits.cpu_power_fractions:
                if should_stop():
                    break
                target = max(limits.cpu_min_power_w, int(round(ref["watts"] * frac)))
                if target >= ref["watts"] or any(p["limite"] == target for p in points):
                    continue
                if not backend.set_power(target):
                    log("  A BIOS recusou o limite de potência.")
                    kind = "clock"
                    break
                p = point(target, "potencia")
                if len(points) == 1 and p["watts"] and p["watts"] > target * limits.cpu_power_tolerance:
                    log(f"  A BIOS não respeitou o limite ({p['watts']} W medidos para {target} W). "
                        "Usando o limite de clock do Windows.")
                    kind = "clock"
                    break
                points.append(p)
            backend.reset_power()
            if kind == "clock":
                points = [ref]
        if kind == "clock":
            if not ref["mhz"]:
                out["motivo"] = "Não foi possível medir o clock da CPU: o Equilibrado fica sem limite de CPU."
                log("  " + out["motivo"])
                out["pontos"] = points
                return out
            log("  Limitando o clock máximo pelo plano de energia do Windows...")
            for frac in limits.cpu_clock_fractions:
                if should_stop():
                    break
                cap = int(round(ref["mhz"] * frac / 100) * 100)
                if not backend.set_freq(cap):
                    log("  Este Windows não tem o ajuste de clock máximo da CPU.")
                    break
                points.append(point(cap, "clock"))
            backend.reset_freq()
    finally:
        # garante os limites de fábrica mesmo se algo falhar no meio
        try:
            backend.reset_power()
        except Exception:
            pass
        try:
            backend.reset_freq()
        except Exception:
            pass

    out["pontos"] = points
    out["tipo"] = kind
    if should_stop():
        return out
    best = choose(points, limits.balanced_min_perf)
    out["suportado"] = len(points) > 1
    if best is None or not best["limite"]:
        out["motivo"] = "Nenhum limite melhorou a eficiência sem cortar mais de 15% do desempenho: sem limite de CPU."
    elif kind == "potencia":
        pl1 = best["limite"]
        pl2 = max(pl1, min(int(round(pl1 * limits.cpu_pl2_ratio)), int(ref["watts"])))
        out["perfil"] = {"cpu_pl1_w": pl1, "cpu_pl2_w": pl2}
        out["motivo"] = (f"Equilibrado: CPU limitada a {pl1} W (picos curtos até {pl2} W): "
                         f"{best['perf_pct']:.0f}% do desempenho com {best['consumo_pct']:.0f}% do consumo.")
    else:
        out["perfil"] = {"cpu_freq_cap_mhz": best["limite"]}
        out["motivo"] = (f"Equilibrado: CPU limitada a {best['limite']} MHz: "
                         f"{best['perf_pct']:.0f}% do desempenho com {best['consumo_pct']:.0f}% do consumo.")
    log("  " + out["motivo"])
    return out
