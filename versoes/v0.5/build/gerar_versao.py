"""Gera build/versao.txt (dados de versão que o Windows mostra em Propriedades do .exe)."""

import os
import sys

here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(here))
from perfilcerto import __version__  # noqa: E402

nums = tuple(int(x) for x in __version__.split(".")) + (0,)
text = f"""VSVersionInfo(
  ffi=FixedFileInfo(filevers={nums}, prodvers={nums}),
  kids=[StringFileInfo([StringTable('041604B0', [
    StringStruct('CompanyName', 'PerfilCerto'),
    StringStruct('FileDescription', 'PerfilCerto - perfis de energia e desempenho'),
    StringStruct('FileVersion', '{__version__}'),
    StringStruct('ProductName', 'PerfilCerto'),
    StringStruct('ProductVersion', '{__version__}'),
    StringStruct('LegalCopyright', 'GPL-3.0')])]),
    VarFileInfo([VarStruct('Translation', [0x0416, 1200])])]
)
"""
with open(os.path.join(here, "versao.txt"), "w", encoding="utf-8") as fh:
    fh.write(text)
print("versao.txt gerado:", __version__)
