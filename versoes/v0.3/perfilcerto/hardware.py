"""Liga o algoritmo (tuner.py) ao hardware real: NVML + estresse CUDA + Windows."""

from __future__ import annotations

import time

from . import windows
from .gpu_stress import GpuStress
from .nvml import NVML_CLOCK_GRAPHICS, NVML_CLOCK_MEM, Nvml, NvmlError
from .safety import LIMITS, effective_gpu_temp_stop
from .tuner import Outcome, Range


class HardwareBackend:
    def __init__(self, nvml: Nvml, stress: GpuStress, log=print):
        self.nvml = nvml
        self.stress_engine = stress
        self.log = log
        self.temp_stop = effective_gpu_temp_stop(nvml.slowdown_temperature(), LIMITS)

    def ranges(self) -> tuple[Range, Range]:
        try:
            core = self.nvml.get_offset(NVML_CLOCK_GRAPHICS)
            mem = self.nvml.get_offset(NVML_CLOCK_MEM)
        except NvmlError as exc:
            if exc.not_supported:
                return Range(0, 0), Range(0, 0)
            raise
        return Range(core.minimum, core.maximum), Range(mem.minimum, mem.maximum)

    def apply(self, core: int, mem: int) -> None:
        self.nvml.set_offset(NVML_CLOCK_GRAPHICS, core)
        self.nvml.set_offset(NVML_CLOCK_MEM, mem)
        time.sleep(1)  # dá tempo para o driver aplicar

    def _sample(self) -> tuple[int, float, int]:
        snap = self.nvml.snapshot()
        return snap.temp_c, snap.power_w, snap.core_mhz

    def stress(self, seconds: float) -> Outcome:
        start = time.monotonic()
        res = self.stress_engine.run(seconds, self._sample, self.temp_stop)
        elapsed_ms = int((time.monotonic() - start) * 1000) + 5000
        # Uma queda do driver pode não aparecer como erro do CUDA: confere o log do Windows.
        if res.ok and windows.count_display_resets(elapsed_ms) > 0:
            res.ok, res.reason = False, "driver"
            res.details.append("O Windows registrou uma reinicialização do driver de vídeo.")
        self.log(f"    {res.max_gpu_temp} °C, {res.avg_power_w:.0f} W, "
                 f"{res.max_core_mhz} MHz, banda {res.bandwidth_gbps or 0:.0f} GB/s")
        return Outcome(res.ok, res.reason, res.bandwidth_gbps, res.max_gpu_temp,
                       res.max_core_mhz, res.alu_rate, res.avg_power_w)

    def measure(self, cap_mhz: int, seconds: float) -> Outcome:
        """Roda o estresse com o clock máximo limitado (varredura de eficiência)."""
        if cap_mhz:
            self.nvml.lock_max_clock(cap_mhz)   # NvmlError se a GPU não aceitar
        try:
            return self.stress(seconds)
        finally:
            self.nvml.reset_locked_clock()

    def recover(self) -> None:
        self.log("  O driver de vídeo reiniciou (esperado neste teste). Recuperando...")
        # A referência continua válida: mesmo kernel e mesmo tamanho de trabalho.
        self.stress_engine.reopen()
