"""Ponto de entrada: dê dois cliques neste arquivo ou rode `python run.py`."""

import multiprocessing
import sys

from perfilcerto.app import main

if __name__ == "__main__":
    multiprocessing.freeze_support()  # necessário quando virar .exe
    if sys.stdout is None:  # pythonw.exe (bandeja, inicialização): sem console
        import os
        base = os.path.join(os.environ.get("LOCALAPPDATA") or os.path.expanduser("~"), "PerfilCerto")
        os.makedirs(base, exist_ok=True)
        sys.stdout = sys.stderr = open(os.path.join(base, "saida.log"), "a", encoding="utf-8", buffering=1)
    try:
        main()
    except KeyboardInterrupt:
        print("\nInterrompido.")
    except Exception as exc:  # mostra o erro em vez de fechar a janela
        import traceback
        traceback.print_exc()
        print(f"\nErro: {exc}")
    # Na inicialização automática (--aplicar-salvo) não há janela para esperar.
    if sys.stdin is not None and not {"--aplicar-salvo", "--bandeja"} & set(sys.argv):
        try:
            input("\nPressione Enter para fechar...")
        except (EOFError, RuntimeError):
            pass
