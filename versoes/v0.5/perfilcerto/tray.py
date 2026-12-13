"""Ícone do PerfilCerto na bandeja do Windows (perto do relógio).

Desde a v0.4, a bandeja faz parte do MESMO programa da janela: fechar ou
minimizar a janela deixa o PerfilCerto rodando aqui, e "Sair" encerra tudo.

Clique (esquerdo ou direito) no ícone: menu com os três perfis (o ativo
marcado), "Abrir PerfilCerto" e "Sair".

Feito só com a API do Windows (Shell_NotifyIcon) via ctypes, sem pacotes
extras. A janela de mensagens da bandeja vive numa thread própria.
"""

from __future__ import annotations

import ctypes
import os
import struct
import subprocess
import sys
import threading
from ctypes import wintypes

from . import engine, profiles

# ----------------------------------------------------------------------
# Ícone gerado pelo próprio programa (32x32, sem arquivos de imagem)
ICON_SIZE = 32


def make_icon_bytes() -> bytes:
    """Ícone .ico: fundo escuro, borda cáqui e três barras crescentes (os três perfis)."""
    n = ICON_SIZE
    bg, edge, low = (0x0D, 0x10, 0x0C), (0xC8, 0xB4, 0x5A), (0x5B, 0x64, 0x53)   # cores RGB
    bars = ((6, 10, low), (13, 16, edge), (20, 22, edge))                        # (x, altura, cor)
    rows = []
    for row in range(n):                    # row 0 = linha de cima da imagem
        line = []
        for x in range(n):
            c = bg
            if x < 2 or x >= n - 2 or row < 2 or row >= n - 2:
                c = edge
            for x0, h, color in bars:
                if x0 <= x < x0 + 5 and n - 5 - h <= row < n - 5:
                    c = color
            line.append(bytes((c[2], c[1], c[0], 255)))   # o formato guarda BGRA
        rows.append(b"".join(line))
    xor = b"".join(reversed(rows))          # .ico guarda as linhas de baixo para cima
    and_mask = b"\x00" * (((n + 31) // 32) * 4 * n)
    header = struct.pack("<IiiHHIIiiII", 40, n, n * 2, 1, 32, 0, len(xor) + len(and_mask), 0, 0, 0, 0)
    image = header + xor + and_mask
    icondir = struct.pack("<HHH", 0, 1, 1)
    entry = struct.pack("<BBBBHHII", n, n, 0, 0, 1, 32, len(image), 6 + 16)
    return icondir + entry + image


def icon_path() -> str:
    path = os.path.join(profiles.data_dir(), "perfilcerto.ico")
    data = make_icon_bytes()
    try:
        with open(path, "rb") as fh:
            if fh.read() == data:
                return path
    except OSError:
        pass
    with open(path, "wb") as fh:
        fh.write(data)
    return path


MENU_PROFILES = (*profiles.PROFILE_NAMES, profiles.MANUAL)


def menu_items(active: str | None, has_profiles: bool, has_manual: bool = False,
               source: str = "perfilcerto") -> list[tuple[int, str, int]]:
    """(id, texto, flags) de cada linha do menu. Separado para poder ser testado."""
    MF_STRING, MF_GRAYED, MF_CHECKED, MF_SEPARATOR = 0x0, 0x1, 0x8, 0x800
    fabrica = source == "fabrica"
    items = [(0, "PerfilCerto" + (" · fábrica ASUS" if fabrica else ""), MF_STRING | MF_GRAYED),
             (0, "", MF_SEPARATOR)]
    for i, key in enumerate(MENU_PROFILES):
        flags = MF_STRING
        usable = has_manual if key == profiles.MANUAL else (has_profiles or fabrica)
        if not usable:
            flags |= MF_GRAYED
        if key == active:
            flags |= MF_CHECKED
        items.append((100 + i, profiles.DISPLAY[key], flags))
    items += [(0, "", MF_SEPARATOR),
              (300, "Perfis do PerfilCerto", MF_STRING | (0 if fabrica else MF_CHECKED)),
              (301, "Perfis de fábrica (ASUS)", MF_STRING | (MF_CHECKED if fabrica else 0)),
              (0, "", MF_SEPARATOR), (200, "Abrir PerfilCerto", MF_STRING), (201, "Sair", MF_STRING)]
    return items


# ----------------------------------------------------------------------
# API do Windows
if sys.platform == "win32":
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    shell32 = ctypes.WinDLL("shell32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

    LRESULT = ctypes.c_ssize_t
    WNDPROC = ctypes.WINFUNCTYPE(LRESULT, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)

    class WNDCLASSW(ctypes.Structure):
        _fields_ = [("style", wintypes.UINT), ("lpfnWndProc", WNDPROC), ("cbClsExtra", ctypes.c_int),
                    ("cbWndExtra", ctypes.c_int), ("hInstance", wintypes.HINSTANCE), ("hIcon", wintypes.HICON),
                    ("hCursor", wintypes.HANDLE), ("hbrBackground", wintypes.HBRUSH),
                    ("lpszMenuName", wintypes.LPCWSTR), ("lpszClassName", wintypes.LPCWSTR)]

    class GUID(ctypes.Structure):
        _fields_ = [("Data1", wintypes.DWORD), ("Data2", wintypes.WORD), ("Data3", wintypes.WORD),
                    ("Data4", ctypes.c_ubyte * 8)]

    class NOTIFYICONDATAW(ctypes.Structure):
        _fields_ = [("cbSize", wintypes.DWORD), ("hWnd", wintypes.HWND), ("uID", wintypes.UINT),
                    ("uFlags", wintypes.UINT), ("uCallbackMessage", wintypes.UINT), ("hIcon", wintypes.HICON),
                    ("szTip", wintypes.WCHAR * 128), ("dwState", wintypes.DWORD), ("dwStateMask", wintypes.DWORD),
                    ("szInfo", wintypes.WCHAR * 256), ("uVersion", wintypes.UINT),
                    ("szInfoTitle", wintypes.WCHAR * 64), ("dwInfoFlags", wintypes.DWORD),
                    ("guidItem", GUID), ("hBalloonIcon", wintypes.HICON)]

    user32.DefWindowProcW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    user32.DefWindowProcW.restype = LRESULT
    user32.CreateWindowExW.argtypes = [wintypes.DWORD, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.DWORD,
                                       ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                                       wintypes.HWND, wintypes.HMENU, wintypes.HINSTANCE, wintypes.LPVOID]
    user32.CreateWindowExW.restype = wintypes.HWND
    user32.RegisterClassW.argtypes = [ctypes.POINTER(WNDCLASSW)]
    user32.RegisterClassW.restype = wintypes.ATOM
    user32.LoadImageW.argtypes = [wintypes.HINSTANCE, wintypes.LPCWSTR, wintypes.UINT, ctypes.c_int,
                                  ctypes.c_int, wintypes.UINT]
    user32.LoadImageW.restype = wintypes.HANDLE
    user32.CreatePopupMenu.restype = wintypes.HMENU
    user32.AppendMenuW.argtypes = [wintypes.HMENU, wintypes.UINT, ctypes.c_size_t, wintypes.LPCWSTR]
    user32.TrackPopupMenu.argtypes = [wintypes.HMENU, wintypes.UINT, ctypes.c_int, ctypes.c_int,
                                      ctypes.c_int, wintypes.HWND, wintypes.LPVOID]
    user32.TrackPopupMenu.restype = ctypes.c_int
    user32.DestroyMenu.argtypes = [wintypes.HMENU]
    user32.GetCursorPos.argtypes = [ctypes.POINTER(wintypes.POINT)]
    user32.SetForegroundWindow.argtypes = [wintypes.HWND]
    user32.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    user32.GetMessageW.argtypes = [ctypes.POINTER(wintypes.MSG), wintypes.HWND, wintypes.UINT, wintypes.UINT]
    user32.TranslateMessage.argtypes = [ctypes.POINTER(wintypes.MSG)]
    user32.DispatchMessageW.argtypes = [ctypes.POINTER(wintypes.MSG)]
    user32.DispatchMessageW.restype = LRESULT
    user32.RegisterWindowMessageW.argtypes = [wintypes.LPCWSTR]
    user32.RegisterWindowMessageW.restype = wintypes.UINT
    user32.DestroyWindow.argtypes = [wintypes.HWND]
    user32.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
    user32.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    user32.GetClassNameW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    shell32.Shell_NotifyIconW.argtypes = [wintypes.DWORD, ctypes.POINTER(NOTIFYICONDATAW)]
    shell32.Shell_NotifyIconW.restype = wintypes.BOOL
    kernel32.GetModuleHandleW.argtypes = [wintypes.LPCWSTR]
    kernel32.GetModuleHandleW.restype = wintypes.HMODULE
    kernel32.CreateMutexW.argtypes = [wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR]
    kernel32.CreateMutexW.restype = wintypes.HANDLE

WM_DESTROY, WM_COMMAND, WM_NULL, WM_CLOSE = 0x0002, 0x0111, 0x0000, 0x0010
WM_LBUTTONUP, WM_RBUTTONUP, WM_LBUTTONDBLCLK = 0x0202, 0x0205, 0x0203
SW_HIDE, SW_SHOW, SW_RESTORE = 0, 5, 9
TRAY_CLASS = "PerfilCertoBandeja"
WM_TRAY = 0x8000 + 1          # WM_APP + 1
NIM_ADD, NIM_MODIFY, NIM_DELETE = 0, 1, 2
NIF_MESSAGE, NIF_ICON, NIF_TIP = 0x1, 0x2, 0x4
IMAGE_ICON, LR_LOADFROMFILE = 1, 0x10
TPM_RIGHTBUTTON, TPM_RETURNCMD, TPM_NONOTIFY = 0x2, 0x100, 0x80
ERROR_ALREADY_EXISTS = 183


class TrayApp:
    """Ícone + menu. As ações chegam por funções passadas pelo servidor."""

    def __init__(self, on_profile, on_open, on_exit, on_source=None):
        self.on_profile, self.on_open, self.on_exit = on_profile, on_open, on_exit
        self.on_source = on_source
        self.hinst = kernel32.GetModuleHandleW(None)
        self._wndproc = WNDPROC(self._proc)      # guardado para não ser coletado
        wc = WNDCLASSW()
        wc.lpfnWndProc = self._wndproc
        wc.hInstance = self.hinst
        wc.lpszClassName = TRAY_CLASS
        user32.RegisterClassW(ctypes.byref(wc))
        # Registrado ANTES de criar a janela: o Windows já manda mensagens para
        # ela durante a criação (antes isso gerava AttributeError no log).
        self.taskbar_created = user32.RegisterWindowMessageW("TaskbarCreated")
        self.hwnd = user32.CreateWindowExW(0, TRAY_CLASS, "PerfilCerto", 0, 0, 0, 0, 0,
                                           None, None, self.hinst, None)
        self.hicon = user32.LoadImageW(None, icon_path(), IMAGE_ICON, 0, 0, LR_LOADFROMFILE)
        self.nid = NOTIFYICONDATAW()
        self.nid.cbSize = ctypes.sizeof(NOTIFYICONDATAW)
        self.nid.hWnd = self.hwnd
        self.nid.uID = 1
        self.nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP
        self.nid.uCallbackMessage = WM_TRAY
        self.nid.hIcon = self.hicon
        self.refresh()
        shell32.Shell_NotifyIconW(NIM_ADD, ctypes.byref(self.nid))

    def refresh(self, extra: str = "") -> None:
        active = engine.active_profile()
        tip = (f"PerfilCerto - {profiles.DISPLAY.get(active, 'sem perfil')}"
           + (" (fábrica)" if profiles.source() == "fabrica" and active != profiles.MANUAL else "")
           + (f" ({extra})" if extra else ""))
        self.nid.szTip = tip[:127]
        if getattr(self, "hwnd", None):
            shell32.Shell_NotifyIconW(NIM_MODIFY, ctypes.byref(self.nid))

    def _show_menu(self) -> None:
        menu = user32.CreatePopupMenu()
        for item_id, text, flags in menu_items(engine.active_profile(), profiles.load_profiles() is not None,
                                               profiles.load_manual() is not None, profiles.source()):
            user32.AppendMenuW(menu, flags, item_id, text or None)
        pt = wintypes.POINT()
        user32.GetCursorPos(ctypes.byref(pt))
        user32.SetForegroundWindow(self.hwnd)   # sem isto o menu não fecha ao clicar fora
        cmd = user32.TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                                    pt.x, pt.y, 0, self.hwnd, None)
        user32.PostMessageW(self.hwnd, WM_NULL, 0, 0)
        user32.DestroyMenu(menu)
        if 100 <= cmd < 100 + len(MENU_PROFILES):
            name = MENU_PROFILES[cmd - 100]
            self.refresh("aplicando...")
            threading.Thread(target=self._apply, args=(name,), daemon=True).start()
        elif cmd in (300, 301) and self.on_source is not None:
            src = "perfilcerto" if cmd == 300 else "fabrica"
            self.refresh("aplicando...")
            threading.Thread(target=lambda: (self.on_source(src), self.refresh()), daemon=True).start()
        elif cmd == 200:
            threading.Thread(target=self.on_open, daemon=True).start()
        elif cmd == 201:
            self.on_exit()

    def _apply(self, name: str) -> None:
        warnings = self.on_profile(name)
        self.refresh("com avisos" if warnings else "")

    def _proc(self, hwnd, msg, wparam, lparam):
        if msg == WM_TRAY and (lparam & 0xFFFF) in (WM_LBUTTONUP, WM_RBUTTONUP):
            self._show_menu()
            return 0
        if msg == WM_TRAY and (lparam & 0xFFFF) == WM_LBUTTONDBLCLK:
            threading.Thread(target=self.on_open, daemon=True).start()
            return 0
        if msg == getattr(self, "taskbar_created", None) and hasattr(self, "nid"):   # o Explorer reiniciou
            shell32.Shell_NotifyIconW(NIM_ADD, ctypes.byref(self.nid))
            return 0
        if msg == WM_DESTROY:
            shell32.Shell_NotifyIconW(NIM_DELETE, ctypes.byref(self.nid))
            user32.PostQuitMessage(0)
            return 0
        return user32.DefWindowProcW(hwnd, msg, wparam, lparam)

    def stop(self) -> None:
        user32.PostMessageW(self.hwnd, WM_CLOSE, 0, 0)

    def run(self) -> None:
        msg = wintypes.MSG()
        while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            user32.TranslateMessage(ctypes.byref(msg))
            user32.DispatchMessageW(ctypes.byref(msg))


def start_tray(on_profile, on_open, on_exit, on_source=None) -> "TrayApp | None":
    """Cria o ícone numa thread própria. Devolve None se não for possível."""
    if sys.platform != "win32":
        return None
    ready, box = threading.Event(), {}

    def body():
        try:
            box["tray"] = TrayApp(on_profile, on_open, on_exit, on_source)
        except Exception as exc:  # sem bandeja, o programa segue só com a janela
            box["error"] = exc
            return
        finally:
            ready.set()
        box["tray"].run()

    threading.Thread(target=body, daemon=True).start()
    ready.wait(5)
    return box.get("tray")


# ----------------------------------------------------------------------
# Janela do PerfilCerto (aberta pelo Edge): esconder, mostrar e fechar
def app_windows() -> list[int]:
    """Janelas do Edge cujo título é o da página do PerfilCerto."""
    if sys.platform != "win32":
        return []
    found: list[int] = []
    EnumProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(hwnd, _):
        title, cls = ctypes.create_unicode_buffer(256), ctypes.create_unicode_buffer(64)
        user32.GetWindowTextW(hwnd, title, 256)
        user32.GetClassNameW(hwnd, cls, 64)
        # Título EXATO: antes qualquer janela do navegador começando com "PerfilCerto"
        # (como a página da documentação) era escondida ou fechada junto (v0.5.1).
        if title.value == APP_TITLE and cls.value.startswith("Chrome_WidgetWin"):
            found.append(hwnd)
        return True

    user32.EnumWindows(EnumProc(cb), 0)
    return found


APP_TITLE = "PerfilCerto"      # o <title> da janela (ui/index.html)


def hide_windows() -> None:
    for h in app_windows():
        user32.ShowWindow(h, SW_HIDE)


def windows_minimized() -> bool:
    wins = app_windows()
    return bool(wins) and all(user32.IsIconic(h) for h in wins)


def hide_minimized_windows() -> None:
    """Manda para a bandeja só as janelas que estão minimizadas de verdade."""
    for h in app_windows():
        if user32.IsIconic(h):
            user32.ShowWindow(h, SW_HIDE)


def show_windows() -> bool:
    wins = app_windows()
    for h in wins:
        user32.ShowWindow(h, SW_SHOW)
        user32.ShowWindow(h, SW_RESTORE)
        user32.SetForegroundWindow(h)
    return bool(wins)


def close_windows() -> None:
    for h in app_windows():
        user32.PostMessageW(h, WM_CLOSE, 0, 0)


def single_instance() -> bool:
    """True se este é o único PerfilCerto aberto (com janela ou na bandeja)."""
    if sys.platform != "win32":
        return True
    kernel32.CreateMutexW(None, False, "Local\\PerfilCertoApp")
    return ctypes.get_last_error() != ERROR_ALREADY_EXISTS
