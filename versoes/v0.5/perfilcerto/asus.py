"""Módulo ASUS: conversa com a BIOS pela interface ACPI da ASUS (ATKACPI).

É o mesmo canal que o Armoury Crate e o G-Helper usam, e vem com o driver
"ASUS System Control Interface" que já está instalado nos notebooks ASUS.
Os códigos abaixo foram conferidos no código aberto do G-Helper
(app/AsusACPI.cs, GPL-3.0, https://github.com/seerge/g-helper).

O que o PerfilCerto usa:
  - temperatura real da CPU e da GPU (o sensor genérico do Windows não
    funciona em muitos notebooks);
  - rotação das ventoinhas;
  - o modo de desempenho da própria ASUS (Silencioso, Equilibrado, Turbo);
  - (v0.4.1) o modo Eco da GPU (desliga a placa dedicada), opcional no
    perfil Economia.

Limites de potência (PL1/PL2): o PerfilCerto NÃO escreve. A v0.4.1 escrevia
limites menores no perfil Equilibrado, mas no TUF F16 de teste a BIOS manteve
o limite mesmo depois da troca de modo (a CPU ficou presa em ~23 W até
reiniciar). Desde a v0.4.2 o limite da CPU é feito só pelo plano de energia do
Windows, que é desfeito com segurança. Cada modo da ASUS continua aplicando
os limites de potência e as curvas de ventoinha de fábrica.

Modo Eco: é o mesmo do G-Helper e do Armoury Crate. Antes de desligar a
placa, o PerfilCerto confere se ela está em uso, se há monitor externo ligado
nela e se o notebook está no modo "Ultimate" (MUX só com a placa dedicada),
em que o Eco não existe.

Protocolo (DeviceIoControl no dispositivo \\\\.\\ATKACPI, código 0x0022240C):
  entrada = [método (4 bytes)][tamanho dos argumentos (4)][argumentos]
  DSTS (ler):     argumentos = [id do dispositivo (4)][0 (4)]
                  resposta: primeiro inteiro de 16 bytes, menos 65536;
                  negativo = não suportado
  DEVS (gravar):  argumentos = [id do dispositivo (4)][valor (4)]
                  resposta 1 = sucesso
"""

from __future__ import annotations

import ctypes
import struct
import sys
import threading

CONTROL_CODE = 0x0022240C
DSTS = 0x53545344
DEVS = 0x53564544

PERFORMANCE_MODE = 0x00120075
TEMP_CPU = 0x00120094
TEMP_GPU = 0x00120097
CPU_FAN = 0x00110013
GPU_FAN = 0x00110014

# Curvas de ventoinha: 8 pontos (temperatura em °C, velocidade em %), 16 bytes
FAN_CURVE_CPU = 0x00110024
FAN_CURVE_GPU = 0x00110025
FAN_CURVES = {"cpu": FAN_CURVE_CPU, "gpu": FAN_CURVE_GPU}

# Placa de vídeo dedicada
GPU_ECO = 0x00090020       # 1 = Eco (desligada), 0 = Padrão
GPU_MUX = 0x00090016       # 0 = Ultimate (só a dedicada), 1 = híbrido
GPU_XG = 0x00090018        # XG Mobile conectada
GPU_DISPLAY = 0x00090030   # monitor externo ligado na placa dedicada

MODE_BALANCED, MODE_TURBO, MODE_SILENT = 0, 1, 2
MODE_NAMES = {MODE_SILENT: "Silencioso", MODE_BALANCED: "Equilibrado", MODE_TURBO: "Turbo"}
# Modo da ASUS usado em cada perfil do PerfilCerto
PROFILE_MODE = {"economia": MODE_SILENT, "equilibrado": MODE_BALANCED, "desempenho": MODE_TURBO}

GENERIC_READ, GENERIC_WRITE, OPEN_EXISTING = 0x80000000, 0x40000000, 3
INVALID_HANDLE = ctypes.c_void_p(-1).value


class AsusError(Exception):
    pass


def build_call(method: int, device: int, value: int = 0) -> bytes:
    """Monta o pedido para a BIOS (separado para poder ser testado)."""
    args = struct.pack("<Ii", device, value)
    return struct.pack("<II", method, len(args)) + args


def build_call_bytes(method: int, device: int, payload: bytes) -> bytes:
    """Pedido com dados (curva de ventoinha): id do dispositivo + bytes."""
    args = struct.pack("<I", device) + payload
    return struct.pack("<II", method, len(args)) + args


def fan_mode_arg(mode: int) -> int:
    """Na leitura das curvas, a BIOS troca Turbo e Silencioso (igual ao G-Helper)."""
    return {1: 2, 2: 1}.get(mode, 0)


def decode_fan_curve(raw: bytes) -> list[tuple[int, int]] | None:
    """16 bytes -> 8 pontos (temperatura °C, velocidade %). None se não fizer sentido."""
    if len(raw) < 16:
        return None
    temps, speeds = list(raw[0:8]), list(raw[8:16])
    # temperatura repetida é válida: o TUF F16 usa 70 °C quatro vezes na curva de fábrica
    if not any(temps) or temps[-1] <= temps[0] or any(b < a for a, b in zip(temps, temps[1:])):
        return None
    if any(t > 120 for t in temps) or any(v > 100 for v in speeds):
        return None
    return list(zip(temps, speeds))


def encode_fan_curve(points: list[tuple[int, int]]) -> bytes:
    if len(points) != 8:
        raise ValueError("A curva precisa de 8 pontos.")
    return bytes(int(t) for t, _ in points) + bytes(int(v) for _, v in points)


def decode_get(raw: bytes) -> int:
    """Resultado de uma leitura DSTS: negativo = não suportado."""
    return struct.unpack_from("<i", raw, 0)[0] - 65536


def decode_temp(value: int) -> int | None:
    return value if 0 < value < 120 else None


def decode_fan_rpm(value: int) -> int | None:
    """A BIOS informa a rotação em centenas de RPM."""
    if value < 0:
        return None
    v = value & 0xFFFF
    return v * 100 if v <= 120 else None


def external_display_from_status(status: int) -> bool:
    """Mesma regra do G-Helper (IsExternalDisplayConnected)."""
    return status >= 0 and ((status >> 4) & status & 0xF) > 0


class Asus:
    """Acesso à interface ACPI. Levanta AsusError se ela não existir."""

    def __init__(self):
        if sys.platform != "win32":
            raise AsusError("Só existe no Windows.")
        self.k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        self.k32.CreateFileW.restype = ctypes.c_void_p
        self.k32.CreateFileW.argtypes = [ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
                                         ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p]
        self.k32.DeviceIoControl.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_void_p, ctypes.c_uint32,
                                             ctypes.c_void_p, ctypes.c_uint32, ctypes.POINTER(ctypes.c_uint32),
                                             ctypes.c_void_p]
        self.k32.CloseHandle.argtypes = [ctypes.c_void_p]
        h = self.k32.CreateFileW(r"\\.\ATKACPI", GENERIC_READ | GENERIC_WRITE, 3, None, OPEN_EXISTING, 0, None)
        if h in (None, INVALID_HANDLE):
            raise AsusError("Interface ACPI da ASUS não encontrada.")
        self.handle = h
        self._lock = threading.Lock()   # monitor, bandeja e janela usam o mesmo acesso

    def close(self) -> None:
        if self.handle:
            self.k32.CloseHandle(self.handle)
            self.handle = None

    def _call(self, payload: bytes) -> bytes:
        inbuf = ctypes.create_string_buffer(payload, len(payload))
        outbuf = ctypes.create_string_buffer(16)
        returned = ctypes.c_uint32(0)
        with self._lock:
            ok = self.k32.DeviceIoControl(self.handle, CONTROL_CODE, inbuf, len(payload), outbuf, 16,
                                          ctypes.byref(returned), None)
        if not ok:
            raise AsusError(f"DeviceIoControl falhou (erro {ctypes.get_last_error()}).")
        return outbuf.raw

    def get(self, device: int) -> int:
        return decode_get(self._call(build_call(DSTS, device)))

    def set(self, device: int, value: int) -> bool:
        raw = self._call(build_call(DEVS, device, value))
        return struct.unpack_from("<i", raw, 0)[0] == 1

    # ------------------------------------------------------------------
    def cpu_temp(self) -> int | None:
        return decode_temp(self.get(TEMP_CPU))

    def gpu_temp(self) -> int | None:
        return decode_temp(self.get(TEMP_GPU))

    def fans_rpm(self) -> tuple[int | None, int | None]:
        return decode_fan_rpm(self.get(CPU_FAN)), decode_fan_rpm(self.get(GPU_FAN))

    def set_mode(self, mode: int) -> bool:
        return self.set(PERFORMANCE_MODE, mode)

    def mode_supported(self) -> bool:
        return self.get(PERFORMANCE_MODE) >= 0

    def reset_power_limits(self, mode: int) -> bool:
        """Passa por outro modo e volta (versões antigas escreviam limites de
        potência; isto tenta limpar, mas só reiniciar o notebook garante)."""
        other = MODE_BALANCED if mode != MODE_BALANCED else MODE_SILENT
        self.set_mode(other)
        return self.set_mode(mode)

    # -- curvas de ventoinha ---------------------------------------------
    def fan_curve(self, fan: str, mode: int) -> list[tuple[int, int]] | None:
        """Curva de fábrica da ventoinha ("cpu" ou "gpu") no modo pedido."""
        raw = self._call(build_call(DSTS, FAN_CURVES[fan], fan_mode_arg(mode)))
        return decode_fan_curve(raw)

    def set_fan_curve(self, fan: str, points: list[tuple[int, int]]) -> bool:
        """Grava a curva no modo ATUAL (trocar de modo volta a curva de fábrica)."""
        raw = self._call(build_call_bytes(DEVS, FAN_CURVES[fan], encode_fan_curve(points)))
        return struct.unpack_from("<i", raw, 0)[0] == 1

    # -- placa de vídeo dedicada (modo Eco) -----------------------------
    def eco_state(self) -> int:
        """1 = placa dedicada desligada, 0 = ligada, negativo = sem suporte."""
        return self.get(GPU_ECO)

    def mux_ultimate(self) -> bool:
        return self.get(GPU_MUX) == 0

    def xg_connected(self) -> bool:
        return self.get(GPU_XG) == 1

    def external_display(self) -> bool:
        return external_display_from_status(self.get(GPU_DISPLAY))

    def set_eco(self, on: bool) -> bool:
        return self.set(GPU_ECO, 1 if on else 0)


def open_asus():
    """Devolve Asus() ou None (notebook de outra marca, ou driver ausente)."""
    try:
        return Asus()
    except (AsusError, OSError):
        return None
