"""Diagnóstico rápido: confere quais funções do PerfilCerto funcionam neste PC.

Leva cerca de 30 segundos e NÃO otimiza nada. Cada verificação é curta e
devolve o sistema como estava:
  - leituras (sensores, driver, planos de energia) só leem;
  - as poucas escritas regravam o valor que já estava em uso (ex.: o mesmo
    offset da GPU) ou são desfeitas na hora (limite de clock).

O resultado vira:
  - capacidades.json, que diz ao resto do programa o que pode ser usado
    neste notebook (funções que falharam ficam desligadas);
  - um relatório do tipo "diagnóstico" na aba Relatórios.

Estados de cada verificação:
  ok     - funciona
  aviso  - funciona com limitação, ou não existe mas tem alternativa
  falha  - não funciona; as funções que dependem dela ficam desligadas
  n/a    - não se aplica a este PC (ex.: sem GPU NVIDIA)
"""

from __future__ import annotations

import json
import os
import platform
import shutil
import subprocess
import sys
import time
from dataclasses import asdict, dataclass, field
from typing import Callable

from . import __version__, profiles

OK, AVISO, FALHA, NA = "ok", "aviso", "falha", "n/a"


@dataclass
class Check:
    grupo: str
    nome: str
    estado: str = NA
    detalhe: str = ""
    afeta: str = ""              # que função do programa depende disto
    segundos: float = 0.0


@dataclass
class Context:
    """Coisas que uma verificação descobre e as seguintes usam."""
    nvml: object = None
    asus: object = None
    max_clock: int = 0
    vals: dict = field(default_factory=dict)


# ----------------------------------------------------------------------
# Verificações. Cada uma recebe o contexto e devolve (estado, detalhe).
def chk_windows(ctx):
    if sys.platform != "win32":
        return FALHA, f"Sistema {platform.system()}: o PerfilCerto só funciona no Windows."
    from .sysinfo import _reg
    nt = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion"
    build = _reg(nt, "CurrentBuild") or "?"
    name = _reg(nt, "ProductName") or "Windows"
    if build.isdigit() and int(build) >= 22000 and "Windows 10" in name:
        name = name.replace("Windows 10", "Windows 11")  # o registro ainda diz "10" no 11
    return OK, f"{name}, compilação {build}"


def chk_admin(ctx):
    from .windows import is_admin
    return (OK, "Rodando como administrador.") if is_admin() else \
        (FALHA, "Sem privilégio de administrador: ajustes de GPU e planos de energia não funcionam.")


def chk_python(ctx):
    v = sys.version_info
    if v < (3, 10):
        return FALHA, f"Python {v.major}.{v.minor}: precisa do 3.10 ou mais novo."
    return OK, f"Python {v.major}.{v.minor}.{v.micro}"


def chk_storage(ctx):
    path = os.path.join(profiles.data_dir(), "teste_escrita.tmp")
    with open(path, "w", encoding="utf-8") as fh:
        fh.write("ok")
    os.remove(path)
    return OK, profiles.data_dir()


def chk_maker(ctx):
    from .sysinfo import _reg
    bios = r"HARDWARE\DESCRIPTION\System\BIOS"
    maker = _reg(bios, "SystemManufacturer") or "desconhecido"
    from .sysinfo import _model
    model = _model(_reg(bios, "SystemProductName")) or ""
    ctx.vals["fabricante"] = maker
    ctx.vals["asus"] = "asus" in maker.lower()
    return OK, f"{maker} {model}".strip()


def chk_asus_acpi(ctx):
    if not ctx.vals.get("asus"):
        return NA, "Notebook não é ASUS: funções da ASUS desligadas."
    from .asus import open_asus
    ctx.asus = open_asus()
    if ctx.asus is None:
        return AVISO, "Interface ACPI da ASUS não encontrada (driver ASUS System Control Interface ausente?)."
    return OK, "Interface ACPI da ASUS disponível."


def chk_asus_temp(ctx):
    if getattr(ctx, "asus", None) is None:
        return NA, "Sem interface da ASUS."
    cpu, gpu = ctx.asus.cpu_temp(), ctx.asus.gpu_temp()
    fans = ctx.asus.fans_rpm()
    if cpu is None:
        return AVISO, "A BIOS não informou a temperatura da CPU."
    ctx.vals["asus_temp"] = True
    fan_txt = ", ".join(f"{n} {v} RPM" for n, v in zip(("CPU", "GPU"), fans) if v is not None)
    return OK, f"CPU {cpu} °C" + (f", GPU {gpu} °C" if gpu else "") + (f"; ventoinhas: {fan_txt}" if fan_txt else "")


def chk_asus_modes(ctx):
    if getattr(ctx, "asus", None) is None:
        return NA, "Sem interface da ASUS."
    if not ctx.asus.mode_supported():
        return AVISO, "A BIOS não informa o modo de desempenho: os perfis não trocam o modo da ASUS."
    return OK, ("Modos Silencioso, Equilibrado e Turbo disponíveis (trocados junto com os perfis). "
                "Feche o G-Helper ou o Armoury Crate para eles não trocarem o modo por conta própria.")


def chk_conflicts(ctx):
    from . import windows
    apps = windows.conflicting_apps()
    if apps:
        return AVISO, (f"{' e '.join(apps)} aberto: ele também troca o modo da ASUS e os ajustes da GPU. "
                       "Feche-o enquanto usa o PerfilCerto (as trocas de perfil ficam lentas e os valores "
                       "mudam sozinhos).")
    return OK, "Nenhum outro programa de ajuste (G-Helper, Armoury Crate, Afterburner) aberto."


def chk_asus_eco(ctx):
    from . import gpu_eco
    if getattr(ctx, "asus", None) is None:
        return NA, "Sem interface da ASUS."
    ok, why = gpu_eco.supported(ctx.asus)
    if not ok:
        return (NA if "não tem" in why else AVISO), why
    state = "desligada agora (Eco)" if gpu_eco.is_on(ctx.asus) else "ligada agora"
    return OK, (f"Modo Eco disponível; placa dedicada {state}. Ligue \"Desligar a placa de vídeo\" "
                "na aba Perfis para usar no Economia.")


def chk_cpu_name(ctx):
    from .sysinfo import _reg
    name = _reg(r"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") or "?"
    ctx.vals["intel"] = "intel" in name.lower()
    if not ctx.vals["intel"]:
        return AVISO, f"{name}: a v0.3 foi feita para Intel; os perfis de CPU podem funcionar em parte."
    return OK, name


def chk_pdh(ctx):
    from .sensors import _Pdh, base_cpu_mhz
    pdh = _Pdh()
    time.sleep(1)
    util, perf = pdh.sample()
    if util is None:
        return FALHA, "Contadores de desempenho do Windows não responderam."
    base = base_cpu_mhz()
    mhz = int(base * perf / 100) if base and perf else None
    return OK, f"Uso {util:.0f}%, clock {mhz or '?'} MHz"


def chk_ram(ctx):
    from .sensors import ram_mb
    used, total = ram_mb()
    return OK, f"{used / 1024:.1f} de {total / 1024:.1f} GB em uso"


def chk_powercfg(ctx):
    from . import windows
    out = subprocess.run(["powercfg", "/getactivescheme"], capture_output=True, text=True,
                         errors="replace", creationflags=0x08000000)
    if out.returncode != 0:
        return FALHA, "powercfg não respondeu: perfis de CPU indisponíveis."
    missing = []
    for key, guid in windows.PROC_SETTINGS.items():
        q = subprocess.run(["powercfg", "/query", "SCHEME_CURRENT", windows.SUB_PROCESSOR, guid],
                           capture_output=True, text=True, errors="replace", creationflags=0x08000000)
        if q.returncode != 0:
            missing.append(key)
    ctx.vals["cpu_missing"] = missing
    names = {"epp": "preferência de energia", "epp1": "preferência dos núcleos E", "sched": "agendamento híbrido",
             "sched_short": "agendamento de threads curtas", "boost": "modo de turbo", "max": "estado máximo"}
    if "boost" in missing:
        return FALHA, "O Windows não oferece o modo de turbo: perfis de CPU indisponíveis."
    if missing:
        return AVISO, "Indisponíveis neste PC: " + ", ".join(names[m] for m in missing) + "."
    return OK, "Turbo, preferência de energia e agendamento híbrido disponíveis."


def chk_cpu_load(ctx):
    """8 s de carga: confere o turbo, o sensor de temperatura e o medidor de consumo."""
    import threading

    from .cpu_stress import run_cpu_stress
    from .sensors import CpuPowerMeter, _Pdh, base_cpu_mhz
    from .windows import cpu_temperature_c

    t0 = cpu_temperature_c()
    meter, pdh = CpuPowerMeter(), _Pdh()
    watts, perfs, stop = [], [], threading.Event()

    def sample():
        while not stop.is_set():
            w = meter.read_w()
            if w:
                watts.append(w)
            _, perf = pdh.sample()
            if perf:
                perfs.append(perf)
            stop.wait(1)

    th = threading.Thread(target=sample, daemon=True)
    th.start()
    res = run_cpu_stress(8, rounds=50_000)
    stop.set()
    th.join(2)
    t1 = cpu_temperature_c()
    base = base_cpu_mhz()
    peak = int(base * max(perfs) / 100) if base and perfs else None
    ctx.vals.update(cpu_temp_ok=t0 is not None and t1 is not None and (t1 - t0 >= 2 or t1 > 45),
                    cpu_power=bool(watts), cpu_peak_mhz=peak, cpu_base_mhz=base)
    parts = [f"{res.workers} núcleos sem erros" if res.ok else "ERROS DE CÁLCULO na CPU"]
    if peak and base:
        parts.append(f"clock máximo {peak} MHz (base {base})")
    if not res.ok:
        return FALHA, "; ".join(parts)
    return OK, "; ".join(parts)


def chk_cpu_temp(ctx):
    if ctx.vals.get("asus_temp"):
        return OK, "Temperatura lida da BIOS da ASUS (o sensor genérico do Windows não é usado)."
    if ctx.vals.get("cpu_temp_ok"):
        return OK, "O sensor do Windows reage à carga."
    return AVISO, ("O sensor de temperatura do Windows não reagiu à carga (valor fixo): a temperatura "
                   "da CPU fica como '—'." + (" O módulo ASUS deve resolver isso." if ctx.vals.get("asus") else ""))


def chk_cpu_power(ctx):
    if ctx.vals.get("cpu_power"):
        return OK, "Medidor de energia do Windows disponível: consumo da CPU no Monitor."
    return AVISO, "Este notebook não expõe o medidor de energia do Windows: consumo da CPU indisponível."


def chk_nvml(ctx):
    from .nvml import Nvml
    try:
        ctx.nvml = Nvml()
    except FileNotFoundError:
        return NA, "Sem GPU NVIDIA ou driver não instalado."
    name, drv = ctx.nvml.name(), ctx.nvml.driver_version()
    snap = ctx.nvml.snapshot()
    from .engine import driver_major
    detail = f"{name}, driver {drv}; {snap.temp_c} °C, {snap.power_w:.0f} W, {snap.core_mhz} MHz"
    if driver_major(drv) < 555:
        return AVISO, detail + ". Driver anterior ao 555: ajuste de clock indisponível."
    return OK, detail


def chk_offsets(ctx):
    if ctx.nvml is None:
        return NA, "Sem GPU NVIDIA."
    from .nvml import NVML_CLOCK_GRAPHICS, NVML_CLOCK_MEM, NvmlError
    try:
        core = ctx.nvml.get_offset(NVML_CLOCK_GRAPHICS)
        mem = ctx.nvml.get_offset(NVML_CLOCK_MEM)
        # Escrita de teste: regrava o MESMO valor que já está em uso (não muda nada)
        ctx.nvml.set_offset(NVML_CLOCK_GRAPHICS, core.current)
        ctx.nvml.set_offset(NVML_CLOCK_MEM, mem.current)
    except NvmlError as exc:
        if exc.not_supported:
            return FALHA, "O driver não permite ajustar o offset de clock desta GPU."
        from .nvml import TRANSIENT
        if exc.code in TRANSIENT:
            # Já foram 3 tentativas com a NVML reaberta. Costuma acontecer logo
            # depois de a placa ser religada (modo Eco) ou acordar: não é falha da placa.
            return AVISO, (f"O driver respondeu 'erro desconhecido' ({exc.code}) mesmo depois de 3 "
                           "tentativas. Costuma passar sozinho: use a placa por alguns segundos "
                           "(um vídeo, um jogo) e rode o diagnóstico de novo.")
        return FALHA, f"Erro ao ajustar o offset: {exc}"
    if core.maximum <= 0:
        return FALHA, "O driver informa faixa de offset zero para esta GPU."
    return OK, (f"Núcleo: atual +{core.current}, faixa {core.minimum} a +{core.maximum} MHz; "
                f"memória: atual +{mem.current}, faixa {mem.minimum} a +{mem.maximum} MHz")


def chk_lock(ctx):
    if ctx.nvml is None:
        return NA, "Sem GPU NVIDIA."
    from .nvml import NVML_CLOCK_GRAPHICS, NvmlError
    ctx.max_clock = ctx.nvml.max_clock_mhz(NVML_CLOCK_GRAPHICS)
    profs = profiles.load_profiles() or {}
    from .engine import active_profile
    active = profs.get(active_profile() or "")
    try:
        # Trava no clock máximo (não muda nada na prática) e desfaz em seguida
        ctx.nvml.lock_max_clock(ctx.max_clock)
    except NvmlError as exc:
        return (FALHA if not exc.not_supported else AVISO), \
            "A GPU não aceita limitar o clock: Economia e Equilibrado usam limites por regra."
    finally:
        if active and active.gpu_clock_cap_mhz:
            try:
                ctx.nvml.lock_max_clock(active.gpu_clock_cap_mhz)   # volta o limite do perfil ativo
            except NvmlError:
                pass
        else:
            ctx.nvml.reset_locked_clock()
    return OK, f"Limite de clock aceito (máximo do driver: {ctx.max_clock} MHz)."


def chk_cuda(ctx):
    if ctx.nvml is None:
        return NA, "Sem GPU NVIDIA."
    from .gpu_stress import GpuStress
    from .safety import effective_gpu_temp_stop

    stress = GpuStress()
    try:
        stress.calibrate()
        stress.make_reference()
        stop = effective_gpu_temp_stop(ctx.nvml.slowdown_temperature())

        def sample():
            s = ctx.nvml.snapshot()
            return s.temp_c, s.power_w, s.core_mhz
        out = stress.run(4, sample, stop)
    finally:
        stress.close()
    if not out.ok:
        return FALHA, f"Teste curto da GPU falhou ({out.reason}): " + "; ".join(out.details)
    return OK, (f"Kernels compilados e conferidos; {out.alu_runs} rodadas de cálculo, "
                f"memória {stress.mem_elems * 4 // 2**20} MB sem erros, banda {out.bandwidth_gbps or 0:.0f} GB/s")


def chk_tdr_log(ctx):
    from .windows import count_display_resets
    n = count_display_resets(7 * 24 * 3600 * 1000)
    msg = f"Log de eventos legível; {n} queda(s) do driver de vídeo nos últimos 7 dias."
    return (AVISO, msg + " Quedas sem teste em andamento podem indicar instabilidade.") if n else (OK, msg)


def chk_edge(ctx):
    from .server import _find_edge
    path = _find_edge()
    return (OK, "Microsoft Edge encontrado: a janela abre em modo aplicativo.") if path else \
        (AVISO, "Edge não encontrado: a interface abre no navegador padrão.")


def chk_tray(ctx):
    import ctypes
    shell32 = ctypes.WinDLL("shell32")
    return (OK, "API da bandeja disponível.") if hasattr(shell32, "Shell_NotifyIconW") else \
        (FALHA, "API da bandeja indisponível.")


def chk_schtasks(ctx):
    out = subprocess.run(["schtasks", "/query", "/tn", "PerfilCerto", "/fo", "LIST", "/v"],
                         capture_output=True, text=True, errors="replace", creationflags=0x08000000)
    if out.returncode != 0:
        if shutil.which("schtasks"):
            return OK, "Agendador disponível; inicialização com o Windows desligada."
        return FALHA, "Agendador de tarefas indisponível."
    # A linha do comando (o rótulo muda com o idioma do Windows, então procuramos o run.py)
    cmd = next((l.split(":", 1)[1].strip() for l in out.stdout.splitlines()
                if "run.py" in l.lower() or "perfilcerto.exe" in l.lower()), "")
    from .engine import startup_target
    if cmd and os.path.normcase(startup_target()) not in os.path.normcase(cmd):
        return AVISO, ("A inicialização com o Windows aponta para outra pasta (versão antiga). "
                       "Marque a opção de novo na aba Perfis.")
    return OK, "Inicialização com o Windows ativa e apontando para esta versão."


# Ordem, grupo, nome, função e o que depende dela
CHECKS: list[tuple[str, str, Callable, str]] = [
    ("Sistema", "Windows", chk_windows, "tudo"),
    ("Sistema", "Administrador", chk_admin, "ajustes de GPU e de CPU"),
    ("Sistema", "Python", chk_python, "tudo"),
    ("Sistema", "Pasta de dados", chk_storage, "perfis e relatórios"),
    ("Sistema", "Fabricante", chk_maker, "módulos por marca"),
    ("Sistema", "Interface ASUS (ACPI)", chk_asus_acpi, "módulo ASUS"),
    ("Sistema", "Sensores da ASUS", chk_asus_temp, "temperatura real da CPU, ventoinhas"),
    ("Sistema", "Modos da ASUS", chk_asus_modes, "modo da ASUS junto com o perfil"),
    ("Sistema", "Modo Eco da GPU (ASUS)", chk_asus_eco, "desligar a placa dedicada no Economia"),
    ("Sistema", "Outros programas de ajuste", chk_conflicts, "trocas de perfil sem briga"),
    ("Processador", "Identificação", chk_cpu_name, "perfis de CPU"),
    ("Processador", "Contadores de uso e clock", chk_pdh, "Monitor"),
    ("Processador", "Planos de energia", chk_powercfg, "perfis de CPU"),
    ("Processador", "Carga de 8 s", chk_cpu_load, "validação da CPU"),
    ("Processador", "Sensor de temperatura", chk_cpu_temp, "Monitor, relatório"),
    ("Processador", "Medidor de consumo", chk_cpu_power, "Monitor, relatório"),
    ("Memória", "Leitura de RAM", chk_ram, "Monitor"),
    ("Placa de vídeo", "Driver NVIDIA (NVML)", chk_nvml, "Monitor, otimização da GPU"),
    ("Placa de vídeo", "Ajuste de offset", chk_offsets, "otimização da GPU"),
    ("Placa de vídeo", "Limite de clock", chk_lock, "perfis Economia e Equilibrado"),
    ("Placa de vídeo", "Teste curto (CUDA)", chk_cuda, "otimização da GPU"),
    ("Placa de vídeo", "Log de quedas do driver", chk_tdr_log, "detecção de instabilidade"),
    ("Interface", "Janela (Edge)", chk_edge, "janela do programa"),
    ("Interface", "Bandeja", chk_tray, "ícone na bandeja"),
    ("Interface", "Inicialização com o Windows", chk_schtasks, "aplicar perfil ao ligar"),
]


def capabilities(checks: list[Check]) -> dict:
    """Traduz o resultado em quais funções do programa podem ser usadas."""
    st = {c.nome: c.estado for c in checks}
    ok = lambda *names: all(st.get(n) == OK for n in names)                      # noqa: E731
    usable = lambda *names: all(st.get(n) in (OK, AVISO) for n in names)         # noqa: E731
    return {
        "otimizacao_gpu": ok("Administrador", "Driver NVIDIA (NVML)", "Teste curto (CUDA)")
                          and usable("Ajuste de offset"),
        "limite_clock_gpu": ok("Administrador", "Limite de clock"),
        "perfis_cpu": usable("Administrador", "Planos de energia"),
        "monitor_gpu": usable("Driver NVIDIA (NVML)"),
        "monitor_cpu": ok("Contadores de uso e clock"),
        "temperatura_cpu": ok("Sensor de temperatura"),
        "consumo_cpu": ok("Medidor de consumo"),
        "bandeja": ok("Bandeja"),
        "inicializacao": usable("Inicialização com o Windows"),
        "asus_acpi": ok("Interface ASUS (ACPI)"),
        "asus_modos": ok("Modos da ASUS"),
        "asus_eco_gpu": ok("Modo Eco da GPU (ASUS)"),
    }


def capabilities_path() -> str:
    return os.path.join(profiles.data_dir(), "capacidades.json")


def load_capabilities() -> dict | None:
    try:
        with open(capabilities_path(), encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return None


def run(log: Callable[[str], None] = print, on_check: Callable[[dict], None] | None = None,
        demo: bool = False) -> dict:
    """Roda todas as verificações, grava capacidades e relatório e devolve o resultado."""
    from .engine import RunReport

    on_check = on_check or (lambda c: None)
    report = RunReport("diagnostico")
    ctx = Context()
    results: list[Check] = []
    log(f"Diagnóstico do PerfilCerto {__version__}: {len(CHECKS)} verificações.")
    try:
        for grupo, nome, fn, afeta in CHECKS:
            c = Check(grupo, nome, afeta=afeta)
            t = time.monotonic()
            if demo:
                c.estado, c.detalhe = _demo_result(nome)
            else:
                try:
                    c.estado, c.detalhe = fn(ctx)
                except Exception as exc:  # uma verificação nunca derruba as outras
                    c.estado, c.detalhe = FALHA, f"{type(exc).__name__}: {exc}"
            c.segundos = round(time.monotonic() - t, 1)
            results.append(c)
            line = f"[{c.estado.upper():>5}] {grupo} / {nome}: {c.detalhe}"
            report.log(line)
            log(line)
            on_check(asdict(c))
            report.data["verificacoes"] = [asdict(x) for x in results]
            report.save()
    finally:
        if ctx.nvml is not None:
            ctx.nvml.close()
        if getattr(ctx, "asus", None) is not None:
            ctx.asus.close()
    caps = capabilities(results)
    counts = {s: sum(1 for c in results if c.estado == s) for s in (OK, AVISO, FALHA, NA)}
    resultado = "falhas" if counts[FALHA] else "avisos" if counts[AVISO] else "ok"
    report.data.update(resultado=resultado, capacidades=caps, contagem=counts,
                       mensagem=f"{counts[OK]} ok, {counts[AVISO]} avisos, {counts[FALHA]} falhas, "
                                f"{counts[NA]} não se aplicam.")
    with open(capabilities_path(), "w", encoding="utf-8") as fh:
        json.dump({"versao": __version__, "data": report.data["inicio"], **caps}, fh, indent=2, ensure_ascii=False)
    report.finish()
    log(report.data["mensagem"])
    return report.data


def _demo_result(nome: str) -> tuple[str, str]:
    demo = {
        "Interface ASUS (ACPI)": (OK, "Interface ACPI da ASUS disponível (simulado)."),
        "Sensores da ASUS": (OK, "CPU 58 °C, GPU 47 °C; ventoinhas: CPU 2600 RPM, GPU 2700 RPM (simulado)."),
        "Sensor de temperatura": (OK, "Temperatura lida da BIOS da ASUS (simulado)."),
        "Medidor de consumo": (AVISO, "Medidor de energia do Windows indisponível (simulado)."),
        "Log de quedas do driver": (OK, "Log de eventos legível; 0 quedas nos últimos 7 dias (simulado)."),
        "Modo Eco da GPU (ASUS)": (OK, "Modo Eco disponível; placa dedicada ligada agora (simulado)."),
        "Outros programas de ajuste": (OK, "Nenhum outro programa de ajuste aberto (simulado)."),
    }
    time.sleep(0.15)
    return demo.get(nome, (OK, "Funcionando (simulado)."))
