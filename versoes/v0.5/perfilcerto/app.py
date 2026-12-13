"""Ponto de entrada: decide entre a interface gráfica e a de texto."""

from __future__ import annotations

import argparse
import datetime as dt
import os
import sys

from . import __version__, engine, profiles, windows


def log(msg: str = "") -> None:
    if sys.stdout is not None:  # com pythonw.exe não existe console
        print(msg, flush=True)
    path = os.path.join(profiles.data_dir(), "perfilcerto.log")
    with open(path, "a", encoding="utf-8") as fh:
        fh.write(f"[{dt.datetime.now():%Y-%m-%d %H:%M:%S}] {msg}\n")


def ask(question: str) -> bool:
    return input(f"{question} [s/n] ").strip().lower() in ("s", "sim", "y")


def cli_optimize(fast: bool) -> None:
    log("Como funciona:")
    log(f"  - A GPU é testada em passos de {30 if fast else 60} s, subindo o clock aos poucos.")
    log("  - A tela pode piscar: é o driver reiniciando, faz parte do teste.")
    log("  - Se o PC travar, reinicie e abra o PerfilCerto de novo: ele continua de onde parou.")
    log("  - Deixe o notebook NA TOMADA e não use o PC durante o teste (30 a 60 min).")
    if not ask("Começar?"):
        return
    engine.optimize(fast, log)
    if ask("Iniciar com o Windows (aplica o perfil e mostra o ícone na bandeja)?"):
        engine.install_startup()
        log("Pronto: ao entrar no Windows, o perfil é aplicado e o ícone aparece na bandeja.")


def menu(fast: bool) -> None:
    while True:
        print()
        print(f"=== PerfilCerto {__version__} (modo texto) ===")
        print("1) Otimizar automaticamente")
        print("2) Aplicar perfil Economia")
        print("3) Aplicar perfil Equilibrado")
        print("4) Aplicar perfil Desempenho")
        print("5) Iniciar com o Windows (perfil + ícone na bandeja)")
        print("6) Ver último relatório")
        print("7) Restaurar padrão de fábrica")
        print("8) Diagnóstico rápido (~30 s)")
        print("0) Sair")
        choice = input("> ").strip()
        if choice == "1":
            cli_optimize(fast)
        elif choice in ("2", "3", "4"):
            name = profiles.PROFILE_NAMES[int(choice) - 2]
            for warn in engine.apply_named(name, log=log):
                log(warn)
            log(f"Perfil {profiles.DISPLAY[name]} aplicado.")
        elif choice == "5":
            engine.install_startup()
            log("Pronto: ao entrar no Windows, o perfil é aplicado e o ícone aparece na bandeja.")
        elif choice == "6":
            reports = engine.list_reports()
            if reports:
                print(engine.report_text(engine.load_report(reports[0]["id"]) or {}))
            else:
                print("Sem relatórios ainda.")
        elif choice == "7":
            if ask("Desfazer todos os ajustes?"):
                engine.restore()
                log("Tudo voltou ao padrão de fábrica.")
        elif choice == "8":
            from .diagnostics import run
            rep = run(log)
            log(f"Arquivo para enviar: {engine.export_report_txt(rep['id'])}")
        elif choice == "0":
            return


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(prog="perfilcerto")
    parser.add_argument("--cli", action="store_true", help="usar o modo texto em vez da janela")
    parser.add_argument("--demo", action="store_true",
                        help="abre a janela com hardware simulado (não altera nada no PC)")
    parser.add_argument("--aplicar", choices=profiles.PROFILE_NAMES)
    parser.add_argument("--aplicar-salvo", action="store_true")
    parser.add_argument("--bandeja", action="store_true",
                        help="ícone na bandeja com o seletor de perfis (aplica o último perfil)")
    parser.add_argument("--restaurar", action="store_true")
    parser.add_argument("--diagnostico", action="store_true",
                        help="confere em ~30 s quais funções funcionam neste PC (não otimiza nada)")
    parser.add_argument("--rapido", action="store_true", help="passos de teste mais curtos")
    args = parser.parse_args(argv)

    if not args.demo:
        from . import logbook, __version__
        logbook.setup(profiles.data_dir())
        logbook.log.info(f"PerfilCerto {__version__} iniciado: {' '.join(sys.argv[1:]) or '(janela)'}"
                         f"{' [.exe]' if getattr(sys, 'frozen', False) else ''}")

    if args.demo:  # não precisa de Windows nem de administrador
        from .server import run_gui
        run_gui(demo=True)
        return

    if sys.platform != "win32":
        print("O PerfilCerto funciona apenas no Windows. Use --demo para ver a interface.")
        return
    if not windows.is_admin():
        print("O PerfilCerto precisa de permissão de administrador. Abrindo de novo...")
        windows.relaunch_as_admin()
        return

    if args.aplicar:
        for warn in engine.apply_named(args.aplicar, log=log):
            log(warn)
    elif args.aplicar_salvo:
        engine.apply_saved()
    elif args.bandeja:
        from .server import run_gui
        run_gui(demo=False, show_window=False)
    elif args.diagnostico:
        from .diagnostics import run
        rep = run(log)
        log(f"Arquivo para enviar: {engine.export_report_txt(rep['id'])}")
    elif args.restaurar:
        engine.restore()
        log("Tudo voltou ao padrão de fábrica.")
    elif args.cli:
        menu(args.rapido)
    else:
        from .server import run_gui
        run_gui(demo=False)
