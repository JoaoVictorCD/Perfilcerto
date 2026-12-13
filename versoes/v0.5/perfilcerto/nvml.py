"""Acesso à placa de vídeo NVIDIA pela NVML (biblioteca oficial do driver).

A NVML vem junto com o driver da NVIDIA (nvml.dll), então o PerfilCerto não
precisa instalar nada. Usamos ctypes, que já vem com o Python.

Funções de ESCRITA usadas (precisam de administrador):
  - nvmlDeviceSetClockOffsets   (driver 555+): offset de clock do núcleo e da memória
  - nvmlDeviceSetGpuLockedClocks / ResetGpuLockedClocks: limitar o clock máximo (perfil Economia)

Nenhuma função de voltagem ou de limite de potência é chamada.
"""

from __future__ import annotations

import ctypes
import os
import threading
import time

# Uma chamada à NVML de cada vez no programa inteiro (v0.5.1): o monitor, a
# troca de perfil e o modo Eco usam a NVML em threads diferentes, e fechar a
# conexão no meio de uma leitura de outra thread pode derrubar o programa.
_NVML_LOCK = threading.RLock()
from dataclasses import dataclass

# Códigos de retorno da NVML que nos interessam
NVML_SUCCESS = 0
NVML_ERROR_NOT_SUPPORTED = 3
NVML_ERROR_NO_PERMISSION = 4
NVML_ERROR_FUNCTION_NOT_FOUND = 13
NVML_ERROR_GPU_IS_LOST = 15
NVML_ERROR_UNKNOWN = 999
# Erros que costumam passar sozinhos logo depois de a placa acordar ou ser
# religada (modo Eco, reinício do driver): vale reabrir a NVML e tentar de novo.
TRANSIENT = (NVML_ERROR_UNKNOWN, NVML_ERROR_GPU_IS_LOST)

# Tipos de clock (nvmlClockType_t)
NVML_CLOCK_GRAPHICS = 0
NVML_CLOCK_MEM = 2

# Limites de temperatura (nvmlTemperatureThresholds_t)
NVML_TEMPERATURE_THRESHOLD_SHUTDOWN = 0
NVML_TEMPERATURE_THRESHOLD_SLOWDOWN = 1

NVML_PSTATE_0 = 0  # estado de desempenho máximo


class NvmlError(Exception):
    def __init__(self, func: str, code: int):
        self.func = func
        self.code = code
        super().__init__(f"{func} falhou com código NVML {code}")

    @property
    def not_supported(self) -> bool:
        return self.code in (NVML_ERROR_NOT_SUPPORTED, NVML_ERROR_FUNCTION_NOT_FOUND)


class _ClockOffset(ctypes.Structure):
    """nvmlClockOffset_v1_t (nvml.h, driver 555+)."""

    _fields_ = [
        ("version", ctypes.c_uint),
        ("type", ctypes.c_uint),
        ("pstate", ctypes.c_uint),
        ("clockOffsetMHz", ctypes.c_int),
        ("minClockOffsetMHz", ctypes.c_int),
        ("maxClockOffsetMHz", ctypes.c_int),
    ]


# NVML_STRUCT_VERSION(ClockOffset, 1) = sizeof(struct) | (1 << 24)
_CLOCK_OFFSET_V1 = ctypes.sizeof(_ClockOffset) | (1 << 24)


class _Utilization(ctypes.Structure):
    _fields_ = [("gpu", ctypes.c_uint), ("memory", ctypes.c_uint)]


class _ProcessInfo(ctypes.Structure):
    """nvmlProcessInfo_t (usado pelas funções _v3)."""
    _fields_ = [("pid", ctypes.c_uint), ("usedGpuMemory", ctypes.c_ulonglong),
                ("gpuInstanceId", ctypes.c_uint), ("computeInstanceId", ctypes.c_uint)]


NVML_ERROR_INSUFFICIENT_SIZE = 7


class _Memory(ctypes.Structure):
    """nvmlMemory_t: memória de vídeo em bytes."""
    _fields_ = [("total", ctypes.c_ulonglong), ("free", ctypes.c_ulonglong),
                ("used", ctypes.c_ulonglong)]


@dataclass
class OffsetRange:
    current: int
    minimum: int
    maximum: int


@dataclass
class GpuSnapshot:
    temp_c: int
    power_w: float
    core_mhz: int
    mem_mhz: int
    util_pct: int


def _find_dll() -> str:
    candidates = [
        os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "nvml.dll"),
        os.path.join(os.environ.get("ProgramFiles", r"C:\Program Files"),
                     "NVIDIA Corporation", "NVSMI", "nvml.dll"),
    ]
    for path in candidates:
        if os.path.exists(path):
            return path
    raise FileNotFoundError(
        "nvml.dll não encontrada. Verifique se o driver da NVIDIA está instalado."
    )


class Nvml:
    """Envelope fino sobre a nvml.dll para a GPU de índice 0."""

    def __init__(self, dll_path: str | None = None, index: int = 0):
        self._lib = ctypes.WinDLL(dll_path or _find_dll())  # type: ignore[attr-defined]
        self._call("nvmlInit_v2")
        self._dev = ctypes.c_void_p()
        self._call("nvmlDeviceGetHandleByIndex_v2", ctypes.c_uint(index), ctypes.byref(self._dev))

    # ------------------------------------------------------------------
    def _call(self, name: str, *args) -> None:
        try:
            func = getattr(self._lib, name)
        except AttributeError:
            raise NvmlError(name, NVML_ERROR_FUNCTION_NOT_FOUND) from None
        with _NVML_LOCK:
            code = func(*args)
        if code != NVML_SUCCESS:
            raise NvmlError(name, code)

    def close(self) -> None:
        try:
            self._call("nvmlShutdown")
        except NvmlError:
            pass

    def _reinit(self, index: int = 0) -> None:
        """Reabre a NVML (a conexão antiga pode ficar inválida quando a placa é religada)."""
        self.close()
        self._call("nvmlInit_v2")
        self._dev = ctypes.c_void_p()
        self._call("nvmlDeviceGetHandleByIndex_v2", ctypes.c_uint(index), ctypes.byref(self._dev))

    def _retry(self, fn, attempts: int = 3, wait: float = 2.0):
        """Repete operações de ajuste em erros passageiros (código 999 ou GPU perdida)."""
        for i in range(attempts):
            try:
                return fn()
            except NvmlError as exc:
                if exc.code not in TRANSIENT or i == attempts - 1:
                    raise
            time.sleep(wait)
            try:
                self._reinit()
            except NvmlError:
                pass

    # ------------------------------------------------------------------
    # Leitura
    def name(self) -> str:
        buf = ctypes.create_string_buffer(96)
        self._call("nvmlDeviceGetName", self._dev, buf, ctypes.c_uint(96))
        return buf.value.decode(errors="replace")

    def driver_version(self) -> str:
        buf = ctypes.create_string_buffer(80)
        self._call("nvmlSystemGetDriverVersion", buf, ctypes.c_uint(80))
        return buf.value.decode(errors="replace")

    def temperature(self) -> int:
        val = ctypes.c_uint()
        self._call("nvmlDeviceGetTemperature", self._dev, ctypes.c_uint(0), ctypes.byref(val))
        return val.value

    def slowdown_temperature(self) -> int | None:
        """Temperatura em que o fabricante começa a reduzir o clock."""
        val = ctypes.c_uint()
        try:
            self._call("nvmlDeviceGetTemperatureThreshold", self._dev,
                       ctypes.c_uint(NVML_TEMPERATURE_THRESHOLD_SLOWDOWN), ctypes.byref(val))
        except NvmlError:
            return None
        return val.value or None

    def power_w(self) -> float:
        val = ctypes.c_uint()
        try:
            self._call("nvmlDeviceGetPowerUsage", self._dev, ctypes.byref(val))
        except NvmlError:
            return 0.0
        return val.value / 1000.0

    def clock_mhz(self, clock_type: int) -> int:
        val = ctypes.c_uint()
        self._call("nvmlDeviceGetClockInfo", self._dev, ctypes.c_uint(clock_type), ctypes.byref(val))
        return val.value

    def max_clock_mhz(self, clock_type: int) -> int:
        val = ctypes.c_uint()
        self._call("nvmlDeviceGetMaxClockInfo", self._dev, ctypes.c_uint(clock_type), ctypes.byref(val))
        return val.value

    def utilization(self) -> int:
        util = _Utilization()
        try:
            self._call("nvmlDeviceGetUtilizationRates", self._dev, ctypes.byref(util))
        except NvmlError:
            return 0
        return util.gpu

    def memory_mb(self) -> tuple[int, int]:
        """(usada, total) da memória de vídeo, em MB."""
        mem = _Memory()
        try:
            self._call("nvmlDeviceGetMemoryInfo", self._dev, ctypes.byref(mem))
        except NvmlError:
            return 0, 0
        return mem.used // 2**20, mem.total // 2**20

    def running_pids(self) -> list[int] | None:
        """Processos usando a placa (gráficos e cálculo). None = o driver não informa."""
        pids: set[int] = set()
        answered = False
        for func in ("nvmlDeviceGetGraphicsRunningProcesses_v3", "nvmlDeviceGetComputeRunningProcesses_v3"):
            count = ctypes.c_uint(64)
            arr = (_ProcessInfo * 64)()
            try:
                self._call(func, self._dev, ctypes.byref(count), arr)
            except NvmlError as exc:
                if exc.code == NVML_ERROR_INSUFFICIENT_SIZE:
                    return [-1] * 65     # muitos processos: com certeza em uso
                continue
            answered = True
            pids.update(arr[i].pid for i in range(min(count.value, 64)))
        return sorted(pids) if answered else None

    def default_power_limit_w(self) -> float | None:
        """Limite de potência de fábrica (só leitura)."""
        val = ctypes.c_uint()
        try:
            self._call("nvmlDeviceGetPowerManagementDefaultLimit", self._dev, ctypes.byref(val))
        except NvmlError:
            return None
        return val.value / 1000.0

    def snapshot(self) -> GpuSnapshot:
        return GpuSnapshot(
            temp_c=self.temperature(),
            power_w=self.power_w(),
            core_mhz=self.clock_mhz(NVML_CLOCK_GRAPHICS),
            mem_mhz=self.clock_mhz(NVML_CLOCK_MEM),
            util_pct=self.utilization(),
        )

    # ------------------------------------------------------------------
    # Offsets de clock
    def get_offset(self, clock_type: int) -> OffsetRange:
        info = _ClockOffset(version=_CLOCK_OFFSET_V1, type=clock_type, pstate=NVML_PSTATE_0)
        self._retry(lambda: self._call("nvmlDeviceGetClockOffsets", self._dev, ctypes.byref(info)))
        return OffsetRange(info.clockOffsetMHz, info.minClockOffsetMHz, info.maxClockOffsetMHz)

    def set_offset(self, clock_type: int, mhz: int) -> None:
        info = _ClockOffset(version=_CLOCK_OFFSET_V1, type=clock_type,
                            pstate=NVML_PSTATE_0, clockOffsetMHz=int(mhz))
        self._retry(lambda: self._call("nvmlDeviceSetClockOffsets", self._dev, ctypes.byref(info)))

    # ------------------------------------------------------------------
    # Limite de clock (perfil Economia)
    def lock_max_clock(self, max_mhz: int) -> None:
        self._retry(lambda: self._call("nvmlDeviceSetGpuLockedClocks", self._dev, ctypes.c_uint(0),
                                       ctypes.c_uint(int(max_mhz))))

    def reset_locked_clock(self) -> None:
        try:
            self._call("nvmlDeviceResetGpuLockedClocks", self._dev)
        except NvmlError:
            pass

    def reset_all(self) -> None:
        """Volta tudo ao padrão de fábrica."""
        for clock in (NVML_CLOCK_GRAPHICS, NVML_CLOCK_MEM):
            try:
                self.set_offset(clock, 0)
            except NvmlError:
                pass
        self.reset_locked_clock()
