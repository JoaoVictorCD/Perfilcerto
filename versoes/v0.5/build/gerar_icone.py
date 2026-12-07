"""Gera build/perfilcerto.ico (o mesmo ícone da bandeja) para o .exe."""

import os
import sys

here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(here))
from perfilcerto.tray import make_icon_bytes  # noqa: E402

with open(os.path.join(here, "perfilcerto.ico"), "wb") as fh:
    fh.write(make_icon_bytes())
print("perfilcerto.ico gerado")
