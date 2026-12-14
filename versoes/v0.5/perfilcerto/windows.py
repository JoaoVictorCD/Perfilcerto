"""Integração com o Windows: planos de energia, administrador, log de eventos.

Tudo aqui usa ferramentas que já vêm no Windows (powercfg, wevtutil, schtasks,
PowerShell), sem drivers extras. O PerfilCerto evita de propósito drivers de
kernel como o WinRing0, que o Microsoft Defender bloqueia como vulnerável.
"""

from __future__ import annotations

import ctypes
import re
import subprocess
import time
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
    "freq": "75b0ae3f-bce0-45a7-8c89-c9611c25e100",      # Frequência máxima (MHz), núcleos P; 0 = sem limite
    "freq1": "75b0ae3f-bce0-45a7-8c89-c9611c25e101",     # Frequência máxima (MHz), núcleos E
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
    """Abre o programa de novo pedindo permissão de administrador (UAC).

    Na interface gráfica, a nova cópia roda com pythonw.exe (sem a janela
    preta do console). Como .exe, o próprio .exe já pede administrador.
    """
    import os
    if getattr(sys, "frozen", False):
        params = " ".join(f'"{a}"' for a in sys.argv[1:])
        ctypes.windll.shell32.ShellExecuteW(None, "runas", sys.executable, params,  # type: ignore[attr-defined]
                                            os.path.dirname(sys.executable), 1)
        return
    root = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    script = os.path.join(root, "run.py")
    exe = sys.executable
    if "--cli" not in sys.argv:
        pythonw = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
        if os.path.exists(pythonw):
            exe = pythonw
    params = " ".join(f'"{a}"' for a in [script, *sys.argv[1:]])
    ctypes.windll.shell32.ShellExecuteW(None, "runas", exe, params, root, 1)  # type: ignore[attr-defined]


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


def set_cpu_policy(guid: str, boost: int, epp: int, sched: int, freq_cap_mhz: int = 0) -> list[str]:
    """Grava as opções de CPU de um plano, na tomada e na bateria.

    freq_cap_mhz: clock máximo da CPU (0 = sem limite), nos núcleos P e E.
    Opções que este Windows ou processador não tem são puladas e viram aviso.
    """
    values = {"boost": boost, "max": 100, "epp": epp, "epp1": epp,
              "sched": sched, "sched_short": sched,
              "freq": int(freq_cap_mhz), "freq1": int(freq_cap_mhz)}
    skipped = []
    for key, value in values.items():
        for verb in ("/setacvalueindex", "/setdcvalueindex"):
            out = subprocess.run(["powercfg", verb, guid, SUB_PROCESSOR, PROC_SETTINGS[key], str(value)],
                                 capture_output=True, text=True, errors="replace",
                                 creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
            if out.returncode != 0:
                if not (key in ("freq", "freq1") and not freq_cap_mhz):   # sem limite: não precisa avisar
                    skipped.append(key)
                break
    names = {"epp": "preferência de energia", "epp1": "preferência de energia dos núcleos E",
             "sched": "agendamento híbrido", "sched_short": "agendamento de threads curtas",
             "boost": "modo de turbo", "max": "estado máximo",
             "freq": "clock máximo da CPU", "freq1": "clock máximo dos núcleos E"}
    return [f"Este Windows não oferece o ajuste de {names[k]}; ele foi pulado." for k in skipped]


def set_cpu_freq_cap(guid: str, mhz: int) -> bool:
    """Só o clock máximo da CPU (usado na varredura). Devolve False se o
    Windows não tiver esse ajuste."""
    ok = True
    for key in ("freq", "freq1"):
        for verb in ("/setacvalueindex", "/setdcvalueindex"):
            out = subprocess.run(["powercfg", verb, guid, SUB_PROCESSOR, PROC_SETTINGS[key], str(int(mhz))],
                                 capture_output=True, text=True, errors="replace",
                                 creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
            if out.returncode != 0 and key == "freq":
                ok = False
    return ok


def set_cpu_epp(guid: str, epp: int) -> bool:
    """Só a preferência de energia (núcleos P e E), na tomada e na bateria."""
    ok = True
    for key in ("epp", "epp1"):
        for verb in ("/setacvalueindex", "/setdcvalueindex"):
            out = subprocess.run(["powercfg", verb, guid, SUB_PROCESSOR, PROC_SETTINGS[key], str(int(epp))],
                                 capture_output=True, text=True, errors="replace",
                                 creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
            if out.returncode != 0 and key == "epp":
                ok = False
    return ok


def activate_scheme(guid: str) -> None:
    _run(["powercfg", "/setactive", guid])


def delete_scheme(guid: str) -> None:
    _run(["powercfg", "/delete", guid], check=False)


# ----------------------------------------------------------------------
# Serviços da NVIDIA (desligar/ligar a placa dedicada no modo Eco).
# Mesmos serviços que o G-Helper para e reinicia.
NV_SERVICES = ("NvContainerLocalSystem", "NVDisplay.ContainerLocalSystem")


def _service_state(name: str) -> str:
    """'RUNNING', 'STOPPED', ... (vazio se o serviço não existir)."""
    out = subprocess.run(["sc", "query", name], capture_output=True, text=True, errors="replace",
                         creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
    for line in out.stdout.splitlines():
        if "STATE" in line.upper() or "ESTADO" in line.upper():
            return line.split()[-1].upper()
    return ""


def _sc(verb: str, name: str) -> None:
    subprocess.run(["sc", verb, name], capture_output=True,
                   creationflags=_NO_WINDOW if sys.platform == "win32" else 0)


def _wait_state(name: str, wanted: str, timeout: float) -> None:
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        state = _service_state(name)
        if not state or state == wanted:
            return
        time.sleep(0.2)


def stop_nv_services() -> None:
    """Para os serviços da NVIDIA (antes de desligar a placa no modo Eco).

    v0.5.1: pelo `sc` em vez do PowerShell, que levava 1 a 3 s só para abrir
    a cada serviço.
    """
    for name in NV_SERVICES:
        _sc("stop", name)
    for name in NV_SERVICES:
        _wait_state(name, "STOPPED", 8)


def restart_nv_services() -> None:
    for name in reversed(NV_SERVICES):
        if _service_state(name) not in ("STOPPED", ""):
            _sc("stop", name)
            _wait_state(name, "STOPPED", 8)
        _sc("start", name)


# Programas que também trocam o modo da ASUS ou os ajustes da GPU. Abertos junto
# com o PerfilCerto, os dois brigam: cada troca de perfil dispara a reação do
# outro programa, a troca demora e os valores mudam sozinhos.
CONFLICTING = {"ghelper.exe": "G-Helper", "armourycrate.exe": "Armoury Crate",
               "armourycrate.service.exe": "Armoury Crate", "armourycrate.userssessionhelper.exe": "Armoury Crate",
               "msiafterburner.exe": "MSI Afterburner", "evga precision x1.exe": "EVGA Precision X1",
               "throttlestop.exe": "ThrottleStop"}


def running_process_names() -> set[str]:
    """Nomes (em minúsculas) dos executáveis em execução."""
    names: set[str] = set()
    try:
        psapi = ctypes.WinDLL("psapi")
        arr = (ctypes.c_uint32 * 4096)()
        needed = ctypes.c_uint32()
        if not psapi.EnumProcesses(arr, ctypes.sizeof(arr), ctypes.byref(needed)):
            return names
        for pid in arr[: needed.value // 4]:
            if pid:
                n = process_name(pid)
                if n:
                    names.add(n.lower())
    except Exception:
        pass
    return names


def conflicting_apps() -> list[str]:
    running = running_process_names()
    return sorted({label for exe, label in CONFLICTING.items() if exe in running})


def process_name(pid: int) -> str:
    """Nome do executável de um processo (vazio se não der para ler)."""
    try:
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)  # type: ignore[attr-defined]
        k32.OpenProcess.restype = ctypes.c_void_p
        k32.QueryFullProcessImageNameW.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_wchar_p,
                                                   ctypes.POINTER(ctypes.c_uint32)]
        k32.CloseHandle.argtypes = [ctypes.c_void_p]
        h = k32.OpenProcess(0x1000, False, int(pid))   # PROCESS_QUERY_LIMITED_INFORMATION
        if not h:
            return ""
        try:
            buf = ctypes.create_unicode_buffer(520)
            size = ctypes.c_uint32(len(buf))
            if k32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)):
                return buf.value.rsplit("\\", 1)[-1]
        finally:
            k32.CloseHandle(h)
    except Exception:
        pass
    return ""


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


def split_command(command: str) -> tuple[str, str]:
    """'"C:\\x\\a.exe" "b.py" --bandeja' -> ('C:\\x\\a.exe', '"b.py" --bandeja')."""
    command = command.strip()
    if command.startswith('"'):
        end = command.index('"', 1)
        return command[1:end], command[end + 1:].strip()
    exe, _, args = command.partition(" ")
    return exe, args.strip()


def startup_task_xml(command: str, user: str) -> str:
    """Tarefa de inicialização para notebook. O padrão do schtasks /sc onlogon não
    abre o programa na bateria e o encerra depois de 3 dias ligado."""
    from xml.sax.saxutils import escape
    exe, args = split_command(command)
    return f"""<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>PerfilCerto: aplica o último perfil e mostra o ícone perto do relógio ao entrar no Windows.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{escape(user)}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{escape(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
    <StartWhenAvailable>false</StartWhenAvailable>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{escape(exe)}</Command>
      <Arguments>{escape(args)}</Arguments>
    </Exec>
  </Actions>
</Task>
"""


def install_startup(command: str) -> None:
    import os
    import tempfile
    user = f"{os.environ.get('USERDOMAIN', '')}\\{os.environ.get('USERNAME', '')}".lstrip("\\")
    path = os.path.join(tempfile.gettempdir(), "PerfilCerto-tarefa.xml")
    with open(path, "w", encoding="utf-16") as f:
        f.write(startup_task_xml(command, user))
    try:
        _run(["schtasks", "/create", "/tn", TASK_NAME, "/xml", path, "/f"])
    finally:
        try:
            os.remove(path)
        except OSError:
            pass


def startup_installed() -> bool:
    proc = subprocess.run(["schtasks", "/query", "/tn", TASK_NAME], capture_output=True,
                          creationflags=_NO_WINDOW if sys.platform == "win32" else 0)
    return proc.returncode == 0


def remove_startup() -> None:
    _run(["schtasks", "/delete", "/tn", TASK_NAME, "/f"], check=False)
