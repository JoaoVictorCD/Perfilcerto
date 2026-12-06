"""Informações do sistema para a aba Sistema (só leitura)."""

from __future__ import annotations

import os
import platform


def _reg(path: str, name: str) -> str | None:
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, path) as key:
            return str(winreg.QueryValueEx(key, name)[0]).strip()
    except (OSError, ImportError):
        return None


def _model(name: str | None) -> str | None:
    """Alguns notebooks repetem o código do modelo ("FX608JHR_FX608JHR")."""
    if not name:
        return name
    head, sep, tail = name.rpartition("_")
    return head if sep and tail and head.endswith(tail) else name


def collect(nvml=None) -> list[dict]:
    """Devolve grupos de (rótulo, valor) prontos para exibir."""
    from .sensors import base_cpu_mhz, ram_mb

    bios = r"HARDWARE\DESCRIPTION\System\BIOS"
    cpu = r"HARDWARE\DESCRIPTION\System\CentralProcessor\0"
    nt = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion"

    groups = [
        {"grupo": "Equipamento", "itens": [
            ["Fabricante", _reg(bios, "SystemManufacturer")],
            ["Modelo", _model(_reg(bios, "SystemProductName"))],
            ["Versão da BIOS", _reg(bios, "BIOSVersion")],
            ["Data da BIOS", _reg(bios, "BIOSReleaseDate")],
        ]},
        {"grupo": "Processador", "itens": [
            ["Nome", _reg(cpu, "ProcessorNameString")],
            ["Núcleos lógicos", str(os.cpu_count() or "")],
            ["Clock base", f"{base_cpu_mhz()} MHz" if base_cpu_mhz() else None],
        ]},
    ]
    try:
        used, total = ram_mb() or (None, None)
    except Exception:
        used = total = None
    groups.append({"grupo": "Memória", "itens": [
        ["RAM total", f"{total / 1024:.1f} GB" if total else None],
    ]})
    windows_name = _reg(nt, "ProductName") or platform.platform()
    build = _reg(nt, "CurrentBuild")
    if build and build.isdigit() and int(build) >= 22000:
        windows_name = windows_name.replace("Windows 10", "Windows 11")  # o registro ainda diz "10"
    ubr = _reg(nt, "UBR")
    groups.append({"grupo": "Sistema operacional", "itens": [
        ["Windows", windows_name],
        ["Versão", _reg(nt, "DisplayVersion")],
        ["Compilação", f"{build}.{ubr}" if build and ubr else build],
    ]})
    if nvml is not None:
        from .nvml import NVML_CLOCK_GRAPHICS, NVML_CLOCK_MEM
        gpu = []
        for label, fn in (
            ("Nome", nvml.name),
            ("Driver", nvml.driver_version),
            ("Memória de vídeo", lambda: f"{nvml.memory_mb()[1]} MB"),
            ("Clock máximo do núcleo", lambda: f"{nvml.max_clock_mhz(NVML_CLOCK_GRAPHICS)} MHz"),
            ("Clock máximo da memória", lambda: f"{nvml.max_clock_mhz(NVML_CLOCK_MEM)} MHz"),
            ("Potência base informada pelo driver", lambda: f"{nvml.default_power_limit_w():.0f} W "
                                                           "(o Dynamic Boost pode passar disso)"),
            ("Temperatura de slowdown", lambda: f"{nvml.slowdown_temperature()} °C"),
        ):
            try:
                gpu.append([label, fn()])
            except Exception:
                gpu.append([label, None])
        groups.append({"grupo": "Placa de vídeo", "itens": gpu})
    for g in groups:
        g["itens"] = [[k, v if v not in (None, "", "None MHz") else "não disponível"] for k, v in g["itens"]]
    return groups


def demo() -> list[dict]:
    """Dados do modo demonstração (os do notebook de referência; "—" = desconhecido)."""
    return [
        {"grupo": "Equipamento", "itens": [["Fabricante", "ASUSTeK COMPUTER INC."],
                                         ["Modelo", "ASUS TUF Gaming F16 FX608JHR"],
                                         ["Versão da BIOS", "—"],
                                         ["Data da BIOS", "—"]]},
        {"grupo": "Processador", "itens": [["Nome", "Intel(R) Core(TM) i5-14450HX"],
                                         ["Núcleos lógicos", "16"], ["Clock base", "2400 MHz"]]},
        {"grupo": "Memória", "itens": [["RAM total", "15.6 GB"]]},
        {"grupo": "Sistema operacional", "itens": [["Windows", "Windows 11 Pro"], ["Versão", "26H2"],
                                                 ["Compilação", "26300.9974"]]},
        {"grupo": "Placa de vídeo", "itens": [["Nome", "NVIDIA GeForce RTX 5050 Laptop GPU"],
                                            ["Driver", "621.47"], ["Memória de vídeo", "8151 MB"],
                                            ["Clock máximo do núcleo", "—"],
                                            ["Clock máximo da memória", "—"],
                                            ["Potência base informada pelo driver", "—"],
                                            ["Temperatura de slowdown", "—"]]},
    ]
