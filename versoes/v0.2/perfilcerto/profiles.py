"""Os três perfis e como cada um é montado e aplicado.

| Perfil       | CPU (turbo do Windows)  | GPU                                         |
|--------------|-------------------------|---------------------------------------------|
| Economia     | Desativado              | Sem offset, clock máximo limitado a 65%     |
| Equilibrado  | Eficiente agressivo     | 60% do offset do núcleo, metade da memória  |
| Desempenho   | Agressivo               | Offsets aprovados no teste (com margem)     |

Limites de potência da CPU e da GPU NÃO são alterados: continuam os do fabricante.
"""

from __future__ import annotations

import json
import os
from dataclasses import asdict, dataclass

from . import windows
from .safety import LIMITS, SafetyLimits

PROFILE_NAMES = ("economia", "equilibrado", "desempenho")
DISPLAY = {"economia": "Economia", "equilibrado": "Equilibrado", "desempenho": "Desempenho"}
BOOST = {
    "economia": windows.BOOST_DISABLED,
    "equilibrado": windows.BOOST_EFFICIENT_AGGRESSIVE,
    "desempenho": windows.BOOST_AGGRESSIVE,
}


@dataclass
class Profile:
    name: str
    boost_mode: int
    core_offset: int = 0
    mem_offset: int = 0
    gpu_clock_cap_mhz: int = 0      # 0 = sem limite
    scheme_guid: str = ""


def data_dir() -> str:
    # PERFILCERTO_DATA permite usar outra pasta (o modo demonstração usa uma separada).
    path = os.environ.get("PERFILCERTO_DATA") or os.path.join(
        os.environ.get("LOCALAPPDATA") or os.path.expanduser("~"), "PerfilCerto")
    os.makedirs(path, exist_ok=True)
    return path


def config_path() -> str:
    return os.path.join(data_dir(), "config.json")


def _round_down(value: float, step: int) -> int:
    return int(value // step * step)


def build_profiles(core_final: int, mem_final: int, max_gpu_clock: int,
                   limits: SafetyLimits = LIMITS) -> dict[str, Profile]:
    """Monta os três perfis a partir do resultado do ajuste."""
    return {
        "economia": Profile(
            "economia", BOOST["economia"],
            gpu_clock_cap_mhz=int(max_gpu_clock * limits.economy_gpu_clock_fraction) if max_gpu_clock else 0,
        ),
        "equilibrado": Profile(
            "equilibrado", BOOST["equilibrado"],
            core_offset=_round_down(core_final * limits.balanced_core_fraction, limits.core_step_mhz),
            mem_offset=_round_down(mem_final / 2, limits.mem_step_mhz),
        ),
        "desempenho": Profile(
            "desempenho", BOOST["desempenho"],
            core_offset=core_final, mem_offset=mem_final,
        ),
    }


def save_profiles(profiles: dict[str, Profile], extra: dict | None = None) -> None:
    data = {"profiles": {k: asdict(v) for k, v in profiles.items()}}
    if extra:
        data.update(extra)
    with open(config_path(), "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)


def load_profiles() -> dict[str, Profile] | None:
    try:
        with open(config_path(), encoding="utf-8") as fh:
            data = json.load(fh)
    except (OSError, ValueError):
        return None
    return {k: Profile(**v) for k, v in data.get("profiles", {}).items()}


def ensure_schemes(profiles: dict[str, Profile]) -> None:
    """Cria (ou reaproveita) um plano de energia do Windows para cada perfil."""
    windows.unhide_boost_setting()
    for key, prof in profiles.items():
        if not prof.scheme_guid or not windows.scheme_exists(prof.scheme_guid):
            prof.scheme_guid = windows.create_scheme(f"PerfilCerto - {DISPLAY[key]}")
        windows.set_boost_mode(prof.scheme_guid, prof.boost_mode)


def apply_profile(prof: Profile, nvml) -> list[str]:
    """Aplica um perfil. Devolve avisos (não interrompe se a GPU recusar algo)."""
    from .nvml import NVML_CLOCK_GRAPHICS, NVML_CLOCK_MEM, NvmlError

    warnings: list[str] = []
    if prof.scheme_guid:
        windows.activate_scheme(prof.scheme_guid)
    if nvml is None:
        return ["GPU NVIDIA não disponível: só o perfil da CPU foi aplicado."]
    try:
        nvml.set_offset(NVML_CLOCK_GRAPHICS, prof.core_offset)
        nvml.set_offset(NVML_CLOCK_MEM, prof.mem_offset)
    except NvmlError as exc:
        warnings.append(f"Não foi possível ajustar o offset da GPU ({exc}).")
    if prof.gpu_clock_cap_mhz:
        try:
            nvml.lock_max_clock(prof.gpu_clock_cap_mhz)
        except NvmlError as exc:
            warnings.append(f"Não foi possível limitar o clock da GPU ({exc}).")
    else:
        nvml.reset_locked_clock()
    return warnings


def remove_schemes(profiles: dict[str, Profile]) -> None:
    windows.activate_scheme(windows.BALANCED_SCHEME)
    for prof in profiles.values():
        if prof.scheme_guid:
            windows.delete_scheme(prof.scheme_guid)
