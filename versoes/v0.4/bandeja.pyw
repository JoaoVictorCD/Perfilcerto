"""Dois cliques aqui: abre só o ícone do PerfilCerto na bandeja, sem janela de console."""

import os
import runpy
import sys

here = os.path.dirname(os.path.abspath(__file__))
sys.argv = [os.path.join(here, "run.py"), "--bandeja"]
sys.path.insert(0, here)
runpy.run_path(sys.argv[0], run_name="__main__")
