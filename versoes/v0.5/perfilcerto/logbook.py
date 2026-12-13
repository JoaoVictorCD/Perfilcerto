"""Registro de eventos e de quedas (v0.5.1).

Grava em %LOCALAPPDATA%\\PerfilCerto\\perfilcerto.log:
  - início e fim do programa (e o motivo do fim);
  - cada troca de perfil, com o tempo de cada etapa;
  - qualquer erro não tratado, em qualquer thread.

Grava em falhas.log a pilha de execução se o programa cair por um erro
nativo (o que acontece numa biblioteca em C, como o driver da placa de
vídeo): sem isso, o programa só "fechava do nada", sem deixar rastro.
"""

from __future__ import annotations

import faulthandler
import logging
import logging.handlers
import os
import sys
import threading
import time
from contextlib import contextmanager

log = logging.getLogger("perfilcerto")
_crash_file = None


def setup(data_dir: str) -> None:
    global _crash_file
    if log.handlers:
        return
    os.makedirs(data_dir, exist_ok=True)
    handler = logging.handlers.RotatingFileHandler(os.path.join(data_dir, "perfilcerto.log"),
                                                   maxBytes=1_000_000, backupCount=2, encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s [%(threadName)s] %(message)s"))
    log.addHandler(handler)
    log.setLevel(logging.INFO)
    try:
        _crash_file = open(os.path.join(data_dir, "falhas.log"), "a", encoding="utf-8")
        faulthandler.enable(_crash_file, all_threads=True)
    except OSError:
        pass

    def excepthook(exc_type, exc, tb):
        log.error("Erro não tratado", exc_info=(exc_type, exc, tb))
        sys.__excepthook__(exc_type, exc, tb)

    def thread_hook(args):
        if args.exc_type is SystemExit:
            return
        log.error(f"Erro não tratado na thread {args.thread.name if args.thread else '?'}",
                  exc_info=(args.exc_type, args.exc_value, args.exc_traceback))

    sys.excepthook = excepthook
    threading.excepthook = thread_hook


@contextmanager
def timed(what: str):
    """Registra quanto tempo uma etapa levou (e se deu erro)."""
    start = time.monotonic()
    try:
        yield
    except Exception:
        log.exception(f"{what}: erro depois de {time.monotonic() - start:.1f} s")
        raise
    else:
        took = time.monotonic() - start
        if took >= 0.05:
            log.info(f"{what}: {took:.2f} s")
