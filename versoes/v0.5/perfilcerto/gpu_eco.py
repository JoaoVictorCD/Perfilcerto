"""Modo Eco: desligar a placa de vídeo dedicada no perfil Economia (v0.4.1).

Com a placa dedicada desligada, o notebook usa só o vídeo integrado do
processador. Em repouso, o driver da NVIDIA já costuma desligar a placa
sozinho (RTD3); o ganho do Eco aparece quando algum programa (navegador,
launcher, overlay) acorda a placa sem precisar: aí ela gasta alguns watts.
Com o Eco, nenhum programa consegue acordá-la.

Funciona só em notebooks ASUS com o modo Eco na BIOS (o mesmo do Armoury
Crate e do G-Helper), e é opcional: o usuário liga na aba Perfis.

Antes de desligar, o PerfilCerto confere:
  - se o notebook está no modo "Ultimate" (MUX só com a placa dedicada):
    nesse modo a tela depende dela e o Eco não existe;
  - se há XG Mobile ou monitor externo ligado na placa dedicada;
  - se algum programa está usando a placa. O PerfilCerto NÃO fecha
    programas: avisa quais são e deixa a placa ligada.

Sequência (igual à do G-Helper):
  desligar: fechar a NVML -> parar os serviços da NVIDIA -> Eco = 1
  religar:  Eco = 0 -> esperar 5 s -> reiniciar os serviços -> abrir a NVML
            de novo (com novas tentativas, a placa demora a voltar)
"""

from __future__ import annotations

import os
import threading
import time
from typing import Callable

Log = Callable[[str], None]


class GpuHolder:
    """Guarda a conexão com a NVML que o programa inteiro usa.

    Quando a placa é desligada, a conexão é fechada (`release`). Enquanto ela
    estiver desligada (`parked`), ninguém tenta reabrir. Depois de religada,
    `get()` reabre sozinho, no máximo uma tentativa a cada 10 s.
    """

    def __init__(self, nvml=None, opener: Callable[[], object] | None = None,
                 on_change: Callable[[object], None] | None = None):
        self.nvml = nvml
        self.parked = False
        self._opener = opener
        self._on_change = on_change or (lambda n: None)
        self._last_try = 0.0
        self._lock = threading.Lock()

    def get(self):
        with self._lock:
            if self.nvml is None and not self.parked and self._opener is not None \
                    and time.monotonic() - self._last_try > 10:
                self._last_try = time.monotonic()
                self.nvml = self._opener()
                if self.nvml is not None:
                    self._on_change(self.nvml)
            return self.nvml

    def release(self) -> None:
        with self._lock:
            if self.nvml is not None:
                try:
                    self.nvml.close()
                except Exception:
                    pass
            self.nvml = None
            self.parked = True
            self._on_change(None)

    def acquire(self, retries: tuple = (2, 2, 2, 5, 5, 5), log: Log = lambda m: None):
        """Reabre a NVML depois que a placa foi religada."""
        with self._lock:
            self.parked = False
        for wait in retries:
            with self._lock:
                if self.nvml is None and self._opener is not None:
                    self.nvml = self._opener()
                if self.nvml is not None:
                    self._on_change(self.nvml)
                    return self.nvml
            time.sleep(wait)
        log("A placa de vídeo dedicada ainda não respondeu; o monitor tenta de novo sozinho.")
        return None

    def close(self) -> None:
        with self._lock:
            if self.nvml is not None:
                try:
                    self.nvml.close()
                except Exception:
                    pass
                self.nvml = None


def supported(asus) -> tuple[bool, str]:
    """O modo Eco existe neste notebook?"""
    if asus is None:
        return False, "Só existe em notebooks ASUS."
    try:
        state = asus.eco_state()
        if state < 0:
            return False, "A BIOS deste notebook não tem o modo Eco."
        if asus.mux_ultimate():
            return False, ("O notebook está no modo Ultimate (só a placa dedicada). "
                           "Mude para o modo padrão no G-Helper ou no Armoury Crate para usar o Eco.")
    except Exception as exc:
        return False, f"Não foi possível ler o modo Eco ({exc})."
    return True, "Disponível."


def is_on(asus) -> bool:
    """True se a placa dedicada estiver desligada (Eco ativo)."""
    if asus is None:
        return False
    try:
        return asus.eco_state() == 1
    except Exception:
        return False


def apps_using_gpu(nvml) -> list[str] | None:
    """Programas usando a placa. None = não deu para saber."""
    if nvml is None:
        return None
    from . import windows
    try:
        pids = nvml.running_pids()
    except Exception:
        pids = None
    if pids is None:
        try:   # sem lista de processos: usa a ocupação da placa
            return ["(placa em uso)"] if nvml.utilization() > 10 else []
        except Exception:
            return None
    own = os.getpid()
    names = []
    for pid in pids:
        if pid == own:
            continue
        name = windows.process_name(pid) if pid > 0 else ""
        names.append(name or f"processo {pid}")
    return sorted(set(names))


def can_enable(asus, nvml) -> tuple[bool, str]:
    ok, why = supported(asus)
    if not ok:
        return False, why
    try:
        if asus.xg_connected():
            return False, "Há uma XG Mobile conectada."
        if asus.external_display():
            return False, "Há um monitor externo ligado na placa dedicada."
    except Exception:
        pass
    apps = apps_using_gpu(nvml)
    if apps:
        return False, "Programas usando a placa: " + ", ".join(apps[:5]) + \
            (" e outros" if len(apps) > 5 else "") + ". Feche-os e troque de perfil de novo."
    return True, ""


def enable(asus, holder: GpuHolder, log: Log = lambda m: None) -> tuple[bool, str]:
    """Desliga a placa dedicada. Devolve (sucesso, mensagem)."""
    from . import windows
    holder.release()
    windows.stop_nv_services()
    try:
        asus.set_eco(True)
    except Exception as exc:
        disable(asus, holder, log)
        return False, f"A BIOS recusou o modo Eco ({exc})."
    time.sleep(0.5)
    if not is_on(asus):
        disable(asus, holder, log)
        return False, "A BIOS não confirmou o modo Eco; a placa continua ligada."
    log("Placa de vídeo dedicada desligada (modo Eco).")
    return True, "Placa de vídeo dedicada desligada (modo Eco)."


def disable(asus, holder: GpuHolder, log: Log = lambda m: None) -> bool:
    """Religa a placa dedicada e reabre a NVML."""
    from . import windows
    try:
        asus.set_eco(False)
    except Exception as exc:
        log(f"Não foi possível religar a placa dedicada ({exc}).")
        return False
    log("Religando a placa de vídeo dedicada...")
    time.sleep(3)                    # a placa precisa reaparecer para o Windows
    windows.restart_nv_services()
    return holder.acquire(retries=(1, 1, 2, 2, 3, 5), log=log) is not None
