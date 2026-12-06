"""Interface de texto do PerfilCerto e orquestração das etapas."""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import sys
import time

from . import __version__, profiles, windows
from .safety import LIMITS

LOG_FILE = None


def log(msg: str = "") -> None:
    if sys.stdout is not None:  # com pythonw.exe não existe console
        print(msg, flush=True)
    global LOG_FILE
    if LOG_FILE is None:
        LOG_FILE = os.path.join(profiles.data_dir(), "perfilcerto.log")
    with open(LOG_FILE, "a", encoding="utf-8") as fh:
        fh.write(f"[{dt.datetime.now():%Y-%m-%d %H:%M:%S}] {msg}\n")


def ask(question: str) -> bool:
    return input(f"{question} [s/n] ").strip().lower() in ("s", "sim", "y")


def open_nvml():
    from .nvml import Nvml
    try:
        return Nvml()
    except Exception as exc:  # sem NVIDIA, driver antigo, etc.
        log(f"GPU NVIDIA não encontrada ({exc}).")
        return None


def driver_major(version: str) -> int:
    try:
        return int(version.split(".")[0])
    except ValueError:
        return 0


# ----------------------------------------------------------------------
def optimize(fast: bool) -> None:
    from .gpu_stress import GpuStress
    from .hardware import HardwareBackend
    from .nvml import NVML_CLOCK_GRAPHICS
    from .tuner import Checkpoint, Tuner

    nvml = open_nvml()
    if nvml is None:
        log("Sem GPU NVIDIA compatível: vou criar só os perfis de CPU.")
        profs = profiles.build_profiles(0, 0, 0)
        profiles.ensure_schemes(profs)
        profiles.save_profiles(profs)
        return

    name, drv = nvml.name(), nvml.driver_version()
    log(f"GPU: {name} | driver {drv}")
    if driver_major(drv) < 555:
        log("O ajuste de clock precisa do driver NVIDIA 555 ou mais novo. Atualize o driver.")
        return

    step_s = 30 if fast else 60
    confirm_s = 180 if fast else 300
    log("")
    log("Como funciona:")
    log(f"  - Vou testar a GPU em passos de {step_s} s, subindo o clock aos poucos.")
    log("  - A tela pode piscar algumas vezes: é o driver reiniciando, faz parte do teste.")
    log("  - Raramente o PC pode travar. Se travar, reinicie e abra o PerfilCerto de novo:")
    log("    ele continua de onde parou.")
    log("  - Deixe o notebook NA TOMADA e não use o PC durante o teste (30 a 60 min).")
    log("  - Nada de voltagem ou potência é alterado: só o clock, dentro do que o driver permite.")
    if not ask("Começar?"):
        return

    cp = Checkpoint(os.path.join(profiles.data_dir(), "checkpoint.json"))
    if cp.data and not cp.interrupted and "result" not in cp.data:
        log("Encontrei um teste anterior incompleto: vou continuar de onde parou.")

    nvml.reset_all()
    stress = GpuStress()
    log("Calibrando o teste...")
    stress.calibrate()
    stress.make_reference()
    backend = HardwareBackend(nvml, stress, log=log)
    log(f"Limite de temperatura da GPU neste teste: {backend.temp_stop} °C")

    tuner = Tuner(backend, cp, LIMITS, step_seconds=step_s, confirm_seconds=confirm_s, log=log)
    t0 = time.monotonic()
    result = tuner.run()
    stress.close()
    nvml.reset_all()
    log(f"Ajuste terminado em {(time.monotonic() - t0) / 60:.0f} min: {result.status}")
    if result.message:
        log(result.message)

    if result.status in ("instavel-de-fabrica", "sem-suporte"):
        core, mem = 0, 0
    else:
        core, mem = result.core_final, result.mem_final

    max_clock = nvml.max_clock_mhz(NVML_CLOCK_GRAPHICS)
    profs = profiles.build_profiles(core, mem, max_clock)
    old = profiles.load_profiles() or {}
    for key, prof in profs.items():  # reaproveita planos criados antes
        if key in old:
            prof.scheme_guid = old[key].scheme_guid
    log("Criando os planos de energia do Windows...")
    profiles.ensure_schemes(profs)

    cpu_info = validate_cpu(profs["desempenho"], fast)

    report = {
        "versao": __version__,
        "data": dt.datetime.now().isoformat(timespec="seconds"),
        "gpu": name, "driver": drv,
        "resultado": result.status, "mensagem": result.message,
        "limite_nucleo": result.core_limit, "limite_memoria": result.mem_limit,
        "final_nucleo": core, "final_memoria": mem,
        "cpu": cpu_info,
        "passos": result.steps,
    }
    profiles.save_profiles(profs, {"perfil_ativo": "equilibrado", "relatorio": report})
    write_report(report, profs)
    profiles.apply_profile(profs["equilibrado"], nvml)
    cp.clear()
    log("Perfil Equilibrado ativado.")
    if ask("Aplicar automaticamente o último perfil escolhido ao ligar o PC?"):
        install_startup()
    nvml.close()


def validate_cpu(prof: profiles.Profile, fast: bool) -> dict:
    from .cpu_stress import run_cpu_stress
    seconds = 60 if fast else 120
    log(f"Validando a CPU no perfil Desempenho por {seconds} s...")
    windows.activate_scheme(prof.scheme_guid)
    before = windows.cpu_temperature_c()
    res = run_cpu_stress(seconds)
    after = windows.cpu_temperature_c()
    log(f"  {res.workers} núcleos lógicos, {'sem erros' if res.ok else 'COM ERROS'}; "
        f"temperatura aproximada {after if after is not None else '?'} °C")
    if after is not None and after >= LIMITS.cpu_temp_stop_c:
        log("  A CPU ficou muito quente. Limpe as ventoinhas e use o perfil Equilibrado.")
    return {"ok": res.ok, "nucleos": res.workers, "temp_antes": before, "temp_depois": after}


def write_report(report: dict, profs: dict) -> None:
    path_json = os.path.join(profiles.data_dir(), "relatorio.json")
    with open(path_json, "w", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2, ensure_ascii=False)
    lines = [
        f"Relatório do PerfilCerto {report['versao']} - {report['data']}",
        f"GPU: {report['gpu']} (driver {report['driver']})",
        f"Resultado: {report['resultado']}",
        f"Maior offset aprovado: núcleo +{report['limite_nucleo']} MHz, memória +{report['limite_memoria']} MHz",
        f"Usado (com margem): núcleo +{report['final_nucleo']} MHz, memória +{report['final_memoria']} MHz",
        "",
        "Perfis:",
    ]
    for key, prof in profs.items():
        cap = f", clock máx. {prof.gpu_clock_cap_mhz} MHz" if prof.gpu_clock_cap_mhz else ""
        lines.append(f"  {profiles.DISPLAY[key]}: turbo CPU modo {prof.boost_mode}, "
                     f"GPU núcleo +{prof.core_offset}, memória +{prof.mem_offset}{cap}")
    lines += ["", "Passos testados:"]
    for s in report["passos"]:
        status = "ok" if s["ok"] else f"FALHOU ({s['reason']})"
        lines.append(f"  {s['fase']:<9} núcleo +{s['core']:<4} memória +{s['mem']:<4} "
                     f"{s['max_gpu_temp']} °C  {status}")
    path_txt = os.path.join(profiles.data_dir(), "relatorio.txt")
    with open(path_txt, "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines))
    log(f"Relatório salvo em {path_txt}")


# ----------------------------------------------------------------------
def apply_named(name: str, quiet: bool = False) -> None:
    profs = profiles.load_profiles()
    if not profs:
        log("Ainda não há perfis. Rode a otimização primeiro.")
        return
    nvml = open_nvml()
    for warn in profiles.apply_profile(profs[name], nvml):
        log(warn)
    with open(profiles.config_path(), encoding="utf-8") as fh:
        data = json.load(fh)
    data["perfil_ativo"] = name
    with open(profiles.config_path(), "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)
    if nvml:
        nvml.close()
    if not quiet:
        log(f"Perfil {profiles.DISPLAY[name]} aplicado.")


def apply_saved() -> None:
    try:
        with open(profiles.config_path(), encoding="utf-8") as fh:
            name = json.load(fh).get("perfil_ativo", "equilibrado")
    except (OSError, ValueError):
        return
    apply_named(name, quiet=True)


def restore() -> None:
    nvml = open_nvml()
    if nvml:
        nvml.reset_all()
        nvml.close()
    profs = profiles.load_profiles()
    if profs:
        profiles.remove_schemes(profs)
    windows.remove_startup()
    try:
        os.remove(profiles.config_path())
    except OSError:
        pass
    log("Tudo voltou ao padrão de fábrica.")


def install_startup() -> None:
    exe = sys.executable
    pythonw = os.path.join(os.path.dirname(exe), "pythonw.exe")
    if os.path.exists(pythonw):
        exe = pythonw
    script = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "run.py"))
    windows.install_startup(f'"{exe}" "{script}" --aplicar-salvo')
    log("Pronto: o perfil será aplicado sempre que você entrar no Windows.")


# ----------------------------------------------------------------------
def menu(fast: bool) -> None:
    while True:
        print()
        print(f"=== PerfilCerto {__version__} ===")
        print("1) Otimizar automaticamente (recomendado na primeira vez)")
        print("2) Aplicar perfil Economia")
        print("3) Aplicar perfil Equilibrado")
        print("4) Aplicar perfil Desempenho")
        print("5) Aplicar o perfil ao ligar o PC")
        print("6) Ver relatório")
        print("7) Restaurar padrão de fábrica")
        print("0) Sair")
        choice = input("> ").strip()
        if choice == "1":
            optimize(fast)
        elif choice in ("2", "3", "4"):
            apply_named(profiles.PROFILE_NAMES[int(choice) - 2])
        elif choice == "5":
            install_startup()
        elif choice == "6":
            path = os.path.join(profiles.data_dir(), "relatorio.txt")
            print(open(path, encoding="utf-8").read() if os.path.exists(path) else "Sem relatório ainda.")
        elif choice == "7":
            if ask("Desfazer todos os ajustes?"):
                restore()
        elif choice == "0":
            return


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(prog="perfilcerto")
    parser.add_argument("--aplicar", choices=profiles.PROFILE_NAMES)
    parser.add_argument("--aplicar-salvo", action="store_true")
    parser.add_argument("--restaurar", action="store_true")
    parser.add_argument("--rapido", action="store_true", help="passos de teste mais curtos")
    args = parser.parse_args(argv)

    if sys.platform != "win32":
        print("O PerfilCerto funciona apenas no Windows.")
        return
    if not windows.is_admin():
        print("O PerfilCerto precisa de permissão de administrador. Abrindo de novo...")
        windows.relaunch_as_admin()
        return

    if args.aplicar:
        apply_named(args.aplicar)
    elif args.aplicar_salvo:
        apply_saved()
    elif args.restaurar:
        restore()
    else:
        menu(args.rapido)
