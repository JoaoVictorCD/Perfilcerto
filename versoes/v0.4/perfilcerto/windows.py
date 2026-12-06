"""Integração com o Windows: planos de energia, administrador, log de eventos.

Tudo aqui usa ferramentas que já vêm no Windows (powercfg, wevtutil, schtasks,
PowerShell), sem drivers extras. O PerfilCerto evita de propósito drivers de
kernel como o WinRing0, que o Microsoft Defender bloqueia como vulnerável.
"""

from __future__ import annotations

import ctypes
import re
import subprocess
import sys

BALANCED_SCHEME = "381b4222-f694-41f0-9685-ff5bb260df2e"
_GUID_RE = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")

# Valores do "Modo de aumento de desempenho do processador" (PERFBOOSTMODE)
BOOST_DISABLED = 0
BOOST_ENABLED = 1
BOOST_AGGRESSIVE = 2
BOOST_EFFICIENT_ENABLED = 3
BOOST_EFFICIENT_AGGRESSIVE = 4

# Política de agendamento em processadores híbridos (núcleos P e E)
SCHED_ALL = 0
SCHED_PREFER_PERFORMANT = 2
SCHED_PREFER_EFFICIENT = 4
SCHED_AUTOMATIC = 5

# GUIDs oficiais das opções do processador nos planos de energia do Windows.
# Usamos os GUIDs (e não apelidos) porque eles são iguais em qualquer idioma.
SUB_PROCESSOR = "54533251-82be-4824-96c1-47b60b740d00"
PROC_SETTINGS = {
    "boost": "be337238-0d82-4146-a960-4f3749d470c7",     # Modo de aumento de desempenho
    "max": "bc5038f7-23e0-4960-96da-33abaf5935ec",       # Estado máximo do processador
    "epp": "36687f9e-e3a5-4dbf-b1dc-15eb381c6863",       # Preferência de energia (EPP), núcleos P
    "epp1": "36687f9e-e3a5-4dbf-b1dc-15eb381c6864",      # EPP, núcleos E (classe 1)
    "sched": "93b8b6dc-0698-4d1c-9ee4-0644e900c85d",     # Agendamento de threads híbrido
    "sched_short": "bae08b81-2d5e-4688-ad6a-13243356654b",  # Agendamento de threads curtas
}

_NO_WINDOW = 0x08000000  # CREATE_NO_WINDOW


def _run(args: list[str], check: bool = True) -> str:
    proc = subprocess.run(args, capture_output=True, text=True, errors="replace",
                          creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
    if check and proc.returncode != 0:
        raise RuntimeError(f"{' '.join(args)} falhou: {proc.stdout.strip()} {proc.stderr.strip()}")
    return proc.stdout


# ----------------------------------------------------------------------
# Administrador
def is_admin() -> bool:
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())  # type: ignore[attr-defined]
    except Exception:
        return False


def relaunch_as_admin() -> None:
    """Abre o programa de novo pedindo permissão de administrador (UAC)."""
    import os
    root = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    script = os.path.join(root, "run.py")
    params = " ".join(f'"{a}"' for a in [script, *sys.argv[1:]])
    ctypes.windll.shell32.ShellExecuteW(None, "runas", sys.executable, params, root, 1)  # type: ignore[attr-defined]


# ----------------------------------------------------------------------
# Planos de energia
def unhide_processor_settings() -> None:
    """Mostra no Painel de Controle as opções que o PerfilCerto altera."""
    for guid in PROC_SETTINGS.values():
        _run(["powercfg", "-attributes", SUB_PROCESSOR, guid, "-ATTRIB_HIDE"], check=False)


def scheme_exists(guid: str) -> bool:
    return guid.lower() in _run(["powercfg", "/list"], check=False).lower()


def create_scheme(name: str) -> str:
    out = _run(["powercfg", "/duplicatescheme", BALANCED_SCHEME])
    match = _GUID_RE.search(out)
    if not match:
        raise RuntimeError(f"Não consegui ler o GUID do novo plano: {out!r}")
    guid = match.group(0)
    _run(["powercfg", "/changename", guid, name, "Criado pelo PerfilCerto"])
    return guid


def set_cpu_policy(guid: str, boost: int, epp: int, sched: int) -> list[str]:
    """Grava as opções de CPU de um plano, na tomada e na bateria.

    Opções que este Windows ou processador não tem são puladas e viram aviso.
    """
    values = {"boost": boost, "max": 100, "epp": epp, "epp1": epp,
              "sched": sched, "sched_short": sched}
    skipped = []
    for key, value in values.items():
        for verb in ("/setacvalueindex", "/setdcvalueindex"):
            out = subprocess.run(["powercfg", verb, guid, SUB_PROCESSOR, PROC_SETTINGS[key], str(value)],
                                 capture_output=True, text=True, errors="replace",
                                 creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
            if out.returncode != 0:
                skipped.append(key)
                break
    names = {"epp": "preferência de energia", "epp1": "preferência de energia dos núcleos E",
             "sched": "agendamento híbrido", "sched_short": "agendamento de threads curtas",
             "boost": "modo de turbo", "max": "estado máximo"}
    return [f"Este Windows não oferece o ajuste de {names[k]}; ele foi pulado." for k in skipped]


def activate_scheme(guid: str) -> None:
    _run(["powercfg", "/setactive", guid])


def delete_scheme(guid: str) -> None:
    _run(["powercfg", "/delete", guid], check=False)


# ----------------------------------------------------------------------
# Quedas do driver de vídeo (TDR) registradas pelo Windows
def count_display_resets(since_ms: int) -> int:
    query = ("*[System[Provider[@Name='Display'] and (EventID=4101) and "
             f"TimeCreated[timediff(@SystemTime) <= {int(since_ms)}]]]")
    out = _run(["wevtutil", "qe", "System", f"/q:{query}", "/f:xml", "/c:100"], check=False)
    return out.count("<Event ")


# ----------------------------------------------------------------------
# Temperatura da CPU (aproximada)
def cpu_temperature_c() -> float | None:
    """Lê o sensor térmico ACPI. Em alguns notebooks o valor é fixo ou ausente."""
    ps = ("Get-CimInstance -Namespace root/wmi -ClassName MSAcpi_ThermalZoneTemperature "
          "-ErrorAction SilentlyContinue | ForEach-Object { $_.CurrentTemperature }")
    out = _run(["powershell", "-NoProfile", "-Command", ps], check=False)
    values = [int(v) for v in out.split() if v.isdigit()]
    if not values:
        return None
    return round(max(values) / 10 - 273.15, 1)


# ----------------------------------------------------------------------
# Inicialização automática (aplicar o perfil ao entrar no Windows)
TASK_NAME = "PerfilCerto"


def install_startup(command: str) -> None:
    _run(["schtasks", "/create", "/tn", TASK_NAME, "/tr", command,
          "/sc", "onlogon", "/rl", "highest", "/f"])


def startup_installed() -> bool:
    proc = subprocess.run(["schtasks", "/query", "/tn", TASK_NAME], capture_output=True,
                          creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
    return proc.returncode == 0


def remove_startup() -> None:
    _run(["schtasks", "/delete", "/tn", TASK_NAME, "/f"], check=False)
