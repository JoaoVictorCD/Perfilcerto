# Receita do PyInstaller para gerar PerfilCerto.exe (um arquivo só, sem console).
# Uso (no Windows, dentro de versoes/v0.5):
#   python build/gerar_icone.py
#   pyinstaller --noconfirm build/PerfilCerto.spec
# O .exe sai em dist/PerfilCerto.exe.
import os

ROOT = os.path.abspath(os.path.join(SPECPATH, ".."))

a = Analysis(
    [os.path.join(ROOT, "run.py")],
    pathex=[ROOT],
    datas=[(os.path.join(ROOT, "perfilcerto", "ui"), os.path.join("perfilcerto", "ui"))],
    hiddenimports=["perfilcerto.cpu_stress"],
    excludes=["tkinter", "unittest", "pydoc"],
)
pyz = PYZ(a.pure)
exe = EXE(
    pyz, a.scripts, a.binaries, a.datas, [],
    name="PerfilCerto",
    console=False,            # sem a janela preta
    uac_admin=True,           # o Windows pede administrador ao abrir (como o G-Helper)
    icon=os.path.join(SPECPATH, "perfilcerto.ico"),
    version=os.path.join(SPECPATH, "versao.txt"),
    upx=False,
)
