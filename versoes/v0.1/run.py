"""Ponto de entrada: dê dois cliques neste arquivo ou rode `python run.py`."""

import multiprocessing
import sys

from perfilcerto.app import main

if __name__ == "__main__":
    multiprocessing.freeze_support()  # necessário quando virar .exe
    try:
        main()
    except KeyboardInterrupt:
        print("\nInterrompido.")
    except Exception as exc:  # mostra o erro em vez de fechar a janela
        import traceback
        traceback.print_exc()
        print(f"\nErro: {exc}")
    # Na inicialização automática (--aplicar-salvo) não há janela para esperar.
    if "--aplicar-salvo" not in sys.argv:
        try:
            input("\nPressione Enter para fechar...")
        except (EOFError, RuntimeError):
            pass
