"""Dois cliques aqui: abre o PerfilCerto sem janela de console (preta).

O Windows pede permissão de administrador uma vez e abre a janela do
programa. Para o modo texto, use `python run.py --cli`.
"""

import os
import runpy
import sys

here = os.path.dirname(os.path.abspath(__file__))
sys.argv = [os.path.join(here, "run.py"), *sys.argv[1:]]
sys.path.insert(0, here)
runpy.run_path(sys.argv[0], run_name="__main__")
