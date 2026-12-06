"""Hardware simulado para o modo demonstração (`python run.py --demo`).

Serve para ver e testar a interface em qualquer computador, sem GPU NVIDIA e
sem alterar nada no sistema. O teste simulado roda 20x mais rápido.
"""

from __future__ import annotations

import time

from .tuner import Outcome, Range

SPEEDUP = 20


class DemoBackend:
    def __init__(self, monitor, core_ok: int = 120, mem_ok: int = 300):
        self.monitor = monitor
        self.core_ok, self.mem_ok = core_ok, mem_ok
        self.core = self.mem = 0
        self.stop_check = None

    def ranges(self):
        return Range(-1000, 1000), Range(-1000, 3000)

    def apply(self, core: int, mem: int) -> None:
        self.core, self.mem = core, mem

    def stress(self, seconds: float) -> Outcome:
        self.monitor.load = 0.9
        end = time.monotonic() + seconds / SPEEDUP
        while time.monotonic() < end:
            if self.stop_check and self.stop_check():
                break
            time.sleep(0.2)
        self.monitor.load = 0.15
        band = 360.0 + self.mem * 0.02
        temp = 74 + self.core // 40
        if self.core > self.core_ok:
            return Outcome(False, "erro-calculo", band, temp)
        if self.mem > self.mem_ok:
            return Outcome(False, "erro-memoria", band, temp)
        return Outcome(True, "", band, temp)

    def recover(self) -> None:
        time.sleep(0.5)


def backend_factory(monitor):
    def factory(log):
        log("MODO DEMONSTRAÇÃO: hardware simulado, nada é alterado no PC.")
        backend = DemoBackend(monitor)
        return backend, None, 3090, "NVIDIA GeForce RTX 5050 Laptop GPU (simulada)", "621.47"
    return factory
