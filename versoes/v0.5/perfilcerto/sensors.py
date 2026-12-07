"""Leitura contínua dos sensores para a aba Monitor.

Fontes, todas sem drivers extras:
  - CPU: contadores de desempenho do Windows (PDH), pelos nomes em inglês
    (PdhAddEnglishCounterW), então funcionam em Windows em português também.
      uso %   = "% Processor Time"
      clock   = clock base x "% Processor Performance" / 100 (inclui o turbo)
  - Temperatura da CPU: sensor ACPI (aproximado), lido a cada 10 s.
  - RAM: GlobalMemoryStatusEx.
  - GPU: NVML.

Uma thread lê tudo uma vez por segundo e guarda os últimos 120 pontos.

Atenção (notebooks com Optimus): ler a GPU pode impedir que ela "durma".
Por isso o monitor só roda enquanto a janela do PerfilCerto está aberta.
"""

from __future__ import annotations

import collections
import ctypes
import math
import random
import threading
import time
from dataclasses import asdict, dataclass

HISTORY = 120


@dataclass
class Reading:
    t: float = 0.0
    cpu_util: float | None = None
    cpu_mhz: int | None = None
    cpu_temp: float | None = None
    cpu_power_w: float | None = None
    ram_used_mb: int | None = None
    ram_total_mb: int | None = None
    gpu_util: int | None = None
    gpu_temp: int | None = None
    gpu_power_w: float | None = None
    gpu_core_mhz: int | None = None
    gpu_mem_mhz: int | None = None
    vram_used_mb: int | None = None
    vram_total_mb: int | None = None
    cpu_fan_rpm: int | None = None
    gpu_fan_rpm: int | None = None


# ----------------------------------------------------------------------
# Windows: PDH e memória
class _PdhValue(ctypes.Structure):
    _fields_ = [("CStatus", ctypes.c_ulong), ("doubleValue", ctypes.c_double)]


class _MemStatus(ctypes.Structure):
    _fields_ = [
        ("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
        ("ullTotalPhys", ctypes.c_ulonglong), ("ullAvailPhys", ctypes.c_ulonglong),
        ("ullTotalPageFile", ctypes.c_ulonglong), ("ullAvailPageFile", ctypes.c_ulonglong),
        ("ullTotalVirtual", ctypes.c_ulonglong), ("ullAvailVirtual", ctypes.c_ulonglong),
        ("ullAvailExtendedVirtual", ctypes.c_ulonglong),
    ]


PDH_FMT_DOUBLE = 0x00000200


class _Pdh:
    def __init__(self):
        self.pdh = ctypes.WinDLL("pdh.dll")  # type: ignore[attr-defined]
        self.query = ctypes.c_void_p()
        if self.pdh.PdhOpenQueryW(None, None, ctypes.byref(self.query)) != 0:
            raise OSError("PdhOpenQueryW falhou")
        self.util = self._add(r"\Processor Information(_Total)\% Processor Time")
        self.perf = self._add(r"\Processor Information(_Total)\% Processor Performance")
        self.pdh.PdhCollectQueryData(self.query)

    def _add(self, path: str):
        counter = ctypes.c_void_p()
        if self.pdh.PdhAddEnglishCounterW(self.query, ctypes.c_wchar_p(path), None,
                                          ctypes.byref(counter)) != 0:
            return None
        return counter

    def _value(self, counter) -> float | None:
        if counter is None:
            return None
        val = _PdhValue()
        if self.pdh.PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, None, ctypes.byref(val)) != 0:
            return None
        return val.doubleValue

    def sample(self) -> tuple[float | None, float | None]:
        self.pdh.PdhCollectQueryData(self.query)
        return self._value(self.util), self._value(self.perf)


class _PdhItem(ctypes.Structure):
    _fields_ = [("szName", ctypes.c_wchar_p), ("FmtValue", _PdhValue)]


PDH_MORE_DATA = 0x800007D2


class CpuPowerMeter:
    """Consumo do processador pelo contador oficial "Energy Meter" do Windows.

    Em processadores Intel, o Windows pode expor os medidores de energia do
    próprio chip (RAPL) como contadores de desempenho, sem driver extra.
    Nem todo notebook tem: quando não existe, read_w() devolve None.
    O valor é lido em miliwatts e convertido para watts (experimental).
    """

    def __init__(self):
        self.counter = None
        try:
            self.pdh = ctypes.WinDLL("pdh.dll")  # type: ignore[attr-defined]
            self.query = ctypes.c_void_p()
            if self.pdh.PdhOpenQueryW(None, None, ctypes.byref(self.query)) != 0:
                return
            counter = ctypes.c_void_p()
            if self.pdh.PdhAddEnglishCounterW(self.query, ctypes.c_wchar_p(r"\Energy Meter(*)\Power"),
                                              None, ctypes.byref(counter)) != 0:
                return
            self.counter = counter
            self.pdh.PdhCollectQueryData(self.query)
        except (OSError, AttributeError):
            self.counter = None

    @property
    def available(self) -> bool:
        return self.counter is not None

    def read_w(self) -> float | None:
        if self.counter is None:
            return None
        self.pdh.PdhCollectQueryData(self.query)
        size, count = ctypes.c_ulong(0), ctypes.c_ulong(0)
        rc = self.pdh.PdhGetFormattedCounterArrayW(self.counter, PDH_FMT_DOUBLE, ctypes.byref(size),
                                                   ctypes.byref(count), None)
        if (rc & 0xFFFFFFFF) != PDH_MORE_DATA or not size.value:
            return None
        buf = ctypes.create_string_buffer(size.value)
        if self.pdh.PdhGetFormattedCounterArrayW(self.counter, PDH_FMT_DOUBLE, ctypes.byref(size),
                                                 ctypes.byref(count), buf) != 0:
            return None
        items = ctypes.cast(buf, ctypes.POINTER(_PdhItem))
        values = {items[i].szName or "": items[i].FmtValue.doubleValue for i in range(count.value)}
        if not values:
            return None
        pkg = [v for k, v in values.items() if "pkg" in k.lower()]
        mw = pkg[0] if pkg else max(values.values())
        return round(mw / 1000, 1) if mw > 0 else None


def base_cpu_mhz() -> int | None:
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,
                            r"HARDWARE\DESCRIPTION\System\CentralProcessor\0") as key:
            return int(winreg.QueryValueEx(key, "~MHz")[0])
    except OSError:
        return None


def ram_mb() -> tuple[int, int] | None:
    st = _MemStatus()
    st.dwLength = ctypes.sizeof(_MemStatus)
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(st)):  # type: ignore[attr-defined]
        return None
    total = st.ullTotalPhys // 2**20
    return total - st.ullAvailPhys // 2**20, total


# ----------------------------------------------------------------------
class Monitor:
    """Lê os sensores reais em segundo plano."""

    def __init__(self, nvml=None, interval: float = 1.0, asus=None, active=None):
        self.nvml = nvml
        self.asus = asus                      # módulo ASUS: temperatura real e ventoinhas
        self.active = active or (lambda: True)  # sem janela aberta, não lê nada (a GPU pode dormir)
        self.interval = interval
        self.history: collections.deque[Reading] = collections.deque(maxlen=HISTORY)
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._cpu_temp: float | None = None
        self._temp_seen: list[float] = []
        self._base = base_cpu_mhz()
        self._power = CpuPowerMeter()
        try:
            self._pdh: _Pdh | None = _Pdh()
        except OSError:
            self._pdh = None

    def start(self) -> None:
        threading.Thread(target=self._loop, daemon=True).start()
        threading.Thread(target=self._temp_loop, daemon=True).start()

    def stop(self) -> None:
        self._stop.set()

    def _temp_loop(self) -> None:
        from .windows import cpu_temperature_c
        if self.asus is not None:
            return   # a temperatura vem da BIOS da ASUS, no laço principal
        while not self._stop.is_set():
            t = cpu_temperature_c()
            if t is not None:
                self._temp_seen.append(t)
            self._cpu_temp = t if self.cpu_temp_reliable else None
            self._stop.wait(10)

    @property
    def cpu_temp_reliable(self) -> bool:
        """O sensor ACPI de muitos notebooks fica parado num valor fixo (ex.: 27,9 °C).
        Só confiamos nele se ele já variou pelo menos 3 °C ou passou de 45 °C."""
        if getattr(self, "asus", None) is not None:
            return True
        seen = self._temp_seen
        return bool(seen) and (max(seen) - min(seen) >= 3 or max(seen) > 45)

    def _loop(self) -> None:
        while not self._stop.is_set():
            if not self.active():
                self._stop.wait(2)
                continue
            r = Reading(t=time.time(), cpu_temp=self._cpu_temp)
            if self.asus is not None:
                try:
                    r.cpu_temp = self.asus.cpu_temp()
                    r.cpu_fan_rpm, r.gpu_fan_rpm = self.asus.fans_rpm()
                except Exception:
                    pass
            if self._pdh:
                util, perf = self._pdh.sample()
                if util is not None:
                    r.cpu_util = round(min(100.0, util), 1)
                if perf is not None and self._base:
                    r.cpu_mhz = int(self._base * perf / 100)
            if self._power.available:
                r.cpu_power_w = self._power.read_w()
            mem = ram_mb()
            if mem:
                r.ram_used_mb, r.ram_total_mb = mem
            if self.nvml is not None:
                try:
                    snap = self.nvml.snapshot()
                    r.gpu_temp, r.gpu_power_w = snap.temp_c, round(snap.power_w, 1)
                    r.gpu_core_mhz, r.gpu_mem_mhz, r.gpu_util = snap.core_mhz, snap.mem_mhz, snap.util_pct
                    r.vram_used_mb, r.vram_total_mb = self.nvml.memory_mb()
                except Exception:
                    pass  # GPU reiniciando (queda do driver durante o teste)
            with self._lock:
                self.history.append(r)
            self._stop.wait(self.interval)

    def snapshot(self) -> list[dict]:
        with self._lock:
            return [asdict(r) for r in self.history]


class FakeMonitor(Monitor):
    """Sensores simulados para o modo demonstração (funciona em qualquer sistema)."""

    def __init__(self, interval: float = 1.0):
        self.nvml = None
        self.asus = None
        self.active = lambda: True
        self.interval = interval
        self.history = collections.deque(maxlen=HISTORY)
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self.load = 0.15   # 0..1, o modo demonstração sobe isto durante o "teste"
        self._temp_seen = [45.0, 80.0]
        self._k = 0
        for _ in range(HISTORY):
            self._tick()

    def start(self) -> None:
        threading.Thread(target=self._loop, daemon=True).start()

    def _tick(self) -> None:
        self._k += 1
        w = math.sin(self._k / 9) * 0.5 + 0.5
        load = min(1.0, self.load + w * 0.1)
        r = Reading(
            t=time.time(),
            cpu_util=round(8 + load * 60 + random.random() * 6, 1),
            cpu_mhz=int(2400 + load * 1900 + random.random() * 100),
            cpu_temp=round(48 + load * 30 + random.random() * 2, 1),
            cpu_power_w=round(6 + load * 49 + random.random() * 2, 1),
            ram_used_mb=7900 + int(load * 900), ram_total_mb=15974,
            gpu_util=int(load * 98), gpu_temp=int(45 + load * 33 + random.random() * 2),
            gpu_power_w=round(8 + load * 102, 1),
            gpu_core_mhz=int(300 + load * 2250), gpu_mem_mhz=int(405 + load * 11595),
            vram_used_mb=600 + int(load * 4200), vram_total_mb=8151,
            cpu_fan_rpm=int(2400 + load * 3400), gpu_fan_rpm=int(2500 + load * 3600),
        )
        with self._lock:
            self.history.append(r)

    def _loop(self) -> None:
        while not self._stop.is_set():
            self._tick()
            self._stop.wait(self.interval)
