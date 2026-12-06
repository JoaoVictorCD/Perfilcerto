"""Os três perfis: cada um segue um princípio.

| Perfil      | Princípio                                              |
|-------------|--------------------------------------------------------|
| Economia    | Consumir o mínimo: código, vídeo e navegador           |
| Equilibrado | Só o necessário, sem cortes agressivos                 |
| Desempenho  | Tudo o que o notebook oferece, nos limites de fábrica  |

O que cada perfil ajusta:

| Ajuste                         | Economia            | Equilibrado              | Desempenho     |
|--------------------------------|---------------------|--------------------------|----------------|
| Turbo da CPU (PERFBOOSTMODE)   | Desligado           | Eficiente agressivo      | Agressivo      |
| Preferência de energia (EPP)   | 80 (economia)       | 50 (meio-termo)          | 0 (desempenho) |
| Núcleos preferidos (híbridos)  | Eficientes (E-cores)| Automático               | Automático     |
| Clock máximo da GPU            | Ponto mais eficiente| Melhor desempenho/watt   | Sem limite     |
|                                | da varredura        | com >= 85% do máximo     |                |
| Offsets da GPU                 | Os aprovados no teste, iguais nos três perfis              |
| Modo da ASUS                   | Silencioso          | Equilibrado              | Turbo          |
| Limite da CPU (v0.4.1)         | —                   | Melhor desempenho/watt   | Sem limite     |
|                                |                     | com >= 85% do máximo     |                |
| Placa dedicada (v0.4.1)        | Desligada (opcional)| Ligada                   | Ligada         |

Os limites do Economia e do Equilibrado vêm das varreduras de eficiência
(engine.efficiency_sweep para a GPU, engine.cpu_sweep para a CPU), que medem
de verdade desempenho e consumo em vários limites. Os limites só REDUZEM o
que o fabricante permite; limites de temperatura continuam os de fábrica.
"""

from __future__ import annotations

import json
import os
from dataclasses import asdict, dataclass, fields

from . import windows
from .safety import LIMITS, SafetyLimits

PROFILE_NAMES = ("economia", "equilibrado", "desempenho")
# Formato dos perfis. Perfis de formato menor foram criados por uma versão
# antiga e não têm tudo o que os princípios de cada perfil pedem.
#   1 = v0.1-v0.3   2 = v0.4.1 (modo da ASUS, curva da CPU, Economia no ponto mais eficiente)
PROFILES_FORMAT = 2
DISPLAY = {"economia": "Economia", "equilibrado": "Equilibrado", "desempenho": "Desempenho"}

# Ajustes de CPU de cada perfil (todos são opções oficiais do Windows)
CPU_POLICY = {
    "economia": {"boost_mode": windows.BOOST_DISABLED, "epp": 80, "sched": windows.SCHED_PREFER_EFFICIENT},
    "equilibrado": {"boost_mode": windows.BOOST_EFFICIENT_AGGRESSIVE, "epp": 50, "sched": windows.SCHED_AUTOMATIC},
    "desempenho": {"boost_mode": windows.BOOST_AGGRESSIVE, "epp": 0, "sched": windows.SCHED_AUTOMATIC},
}


@dataclass
class Profile:
    name: str
    boost_mode: int
    epp: int = 50
    sched: int = 5
    core_offset: int = 0
    mem_offset: int = 0
    gpu_clock_cap_mhz: int = 0      # 0 = sem limite
    asus_mode: int | None = None    # modo da ASUS (Silencioso/Equilibrado/Turbo); None = não usa
    cpu_pl1_w: int = 0              # limite de potência longo da CPU pela BIOS ASUS (0 = o do modo)
    cpu_pl2_w: int = 0              # limite de potência curto
    cpu_freq_cap_mhz: int = 0       # clock máximo da CPU pelo Windows (0 = sem limite)
    scheme_guid: str = ""


def data_dir() -> str:
    # PERFILCERTO_DATA permite usar outra pasta (o modo demonstração usa uma separada).
    path = os.environ.get("PERFILCERTO_DATA") or os.path.join(
        os.environ.get("LOCALAPPDATA") or os.path.expanduser("~"), "PerfilCerto")
    os.makedirs(path, exist_ok=True)
    return path


def config_path() -> str:
    return os.path.join(data_dir(), "config.json")


def build_profiles(core: int, mem: int, economy_cap: int, balanced_cap: int,
                   balanced_cpu: dict | None = None) -> dict[str, Profile]:
    """Monta os três perfis.

    core, mem       - offsets aprovados no teste (usados nos três perfis)
    economy_cap     - clock máximo da GPU no Economia (0 = sem limite)
    balanced_cap    - clock máximo da GPU no Equilibrado (0 = sem limite)
    balanced_cpu    - limite da CPU do Equilibrado, vindo da curva da CPU:
                      {"cpu_pl1_w", "cpu_pl2_w"} ou {"cpu_freq_cap_mhz"}
    """
    from .asus import PROFILE_MODE
    caps = {"economia": economy_cap, "equilibrado": balanced_cap, "desempenho": 0}
    out = {k: Profile(k, core_offset=core, mem_offset=mem, gpu_clock_cap_mhz=caps[k],
                      asus_mode=PROFILE_MODE[k], **CPU_POLICY[k])
           for k in PROFILE_NAMES}
    for key, value in (balanced_cpu or {}).items():
        if key in ("cpu_pl1_w", "cpu_pl2_w", "cpu_freq_cap_mhz"):
            setattr(out["equilibrado"], key, int(value or 0))
    return out


def fallback_caps(max_clock: int, limits: SafetyLimits = LIMITS) -> tuple[int, int]:
    """Limites usados quando a varredura não pôde ser feita."""
    if not max_clock:
        return 0, 0
    return int(max_clock * limits.economy_gpu_clock_fraction), int(max_clock * limits.balanced_min_perf)


def save_profiles(profiles: dict[str, Profile], extra: dict | None = None) -> None:
    data = {}
    try:
        with open(config_path(), encoding="utf-8") as fh:
            data = json.load(fh)
    except (OSError, ValueError):
        pass
    data["profiles"] = {k: asdict(v) for k, v in profiles.items()}
    data["formato_perfis"] = PROFILES_FORMAT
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
    known = {f.name for f in fields(Profile)}
    out = {}
    for k, v in data.get("profiles", {}).items():
        out[k] = Profile(**{kk: vv for kk, vv in v.items() if kk in known})  # aceita config antiga
    return out or None


def read_config() -> dict:
    try:
        with open(config_path(), encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return {}


def write_config_values(**values) -> None:
    data = read_config()
    data.update(values)
    with open(config_path(), "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)


def outdated() -> str | None:
    """Mensagem se os perfis salvos forem de uma versão antiga (None = estão em dia)."""
    data = read_config()
    if not data.get("profiles"):
        return None
    if int(data.get("formato_perfis", 1)) < PROFILES_FORMAT:
        return ("Seus perfis foram criados por uma versão antiga do PerfilCerto. Eles continuam "
                "funcionando, mas não têm o modo da ASUS, o limite da CPU no Equilibrado e o "
                "Economia no ponto mais eficiente. Rode a otimização de novo para atualizar.")
    return None


def eco_gpu_enabled() -> bool:
    """O usuário pediu para desligar a placa dedicada no Economia?"""
    return bool(read_config().get("eco_gpu_economia", False))


def ensure_schemes(profiles: dict[str, Profile]) -> list[str]:
    """Cria (ou reaproveita) um plano de energia do Windows para cada perfil.

    Devolve avisos de ajustes que este Windows não oferece (não é erro).
    """
    windows.unhide_processor_settings()
    warnings: list[str] = []
    for key, prof in profiles.items():
        if not prof.scheme_guid or not windows.scheme_exists(prof.scheme_guid):
            prof.scheme_guid = windows.create_scheme(f"PerfilCerto - {DISPLAY[key]}")
        warnings += windows.set_cpu_policy(prof.scheme_guid, prof.boost_mode, prof.epp, prof.sched,
                                           prof.cpu_freq_cap_mhz)
    return sorted(set(warnings))


def apply_profile(prof: Profile, nvml, asus=None, caps: dict | None = None,
                  skip_gpu: bool = False) -> list[str]:
    """Aplica um perfil. Devolve avisos (não interrompe se algo for recusado).

    `caps` é o mapa de funções liberadas pelo diagnóstico: o que não
    funcionou neste PC é pulado (funcionalidade reduzida).
    `skip_gpu`: não mexe na placa dedicada (ela vai ser desligada no modo Eco).
    """
    from .nvml import NVML_CLOCK_GRAPHICS, NVML_CLOCK_MEM, NvmlError

    caps = caps or {}
    allowed = lambda key: caps.get(key, True)   # sem diagnóstico: tenta tudo  # noqa: E731
    warnings: list[str] = []
    if prof.scheme_guid and allowed("perfis_cpu"):
        windows.activate_scheme(prof.scheme_guid)
    if asus is not None and prof.asus_mode is not None and allowed("asus_modos"):
        warnings += _apply_asus(prof, asus)
    if skip_gpu:
        return warnings
    if nvml is None:
        return warnings + ["GPU NVIDIA não disponível: a placa de vídeo não foi ajustada."]
    try:
        nvml.set_offset(NVML_CLOCK_GRAPHICS, prof.core_offset)
        nvml.set_offset(NVML_CLOCK_MEM, prof.mem_offset)
    except NvmlError as exc:
        warnings.append(f"Não foi possível ajustar o offset da GPU ({exc}).")
    if prof.gpu_clock_cap_mhz and allowed("limite_clock_gpu"):
        try:
            nvml.lock_max_clock(prof.gpu_clock_cap_mhz)
        except NvmlError as exc:
            warnings.append(f"Não foi possível limitar o clock da GPU ({exc}).")
    else:
        nvml.reset_locked_clock()
    return warnings


def _apply_asus(prof: Profile, asus) -> list[str]:
    """Modo da ASUS e, no Equilibrado, o limite de potência da CPU.

    Trocar de modo faz a BIOS recarregar os limites de fábrica. Se o
    PerfilCerto escreveu um limite antes e o modo não muda, passamos por outro
    modo para limpar o limite antigo.
    """
    warnings: list[str] = []
    wrote_before = bool(read_config().get("limite_cpu_aplicado"))
    try:
        if wrote_before:
            ok = asus.reset_power_limits(prof.asus_mode)
        else:
            ok = asus.set_mode(prof.asus_mode)
        if not ok:
            warnings.append("A BIOS da ASUS recusou a troca de modo.")
        wrote = False
        if prof.cpu_pl1_w:
            if asus.set_power_limits(prof.cpu_pl1_w, prof.cpu_pl2_w or prof.cpu_pl1_w):
                wrote = True
            else:
                warnings.append("A BIOS da ASUS recusou o limite de potência da CPU.")
        if wrote != wrote_before:
            write_config_values(limite_cpu_aplicado=wrote)
    except Exception as exc:
        warnings.append(f"Não foi possível ajustar o modo da ASUS ({exc}).")
    return warnings


def remove_schemes(profiles: dict[str, Profile]) -> None:
    windows.activate_scheme(windows.BALANCED_SCHEME)
    for prof in profiles.values():
        if prof.scheme_guid:
            windows.delete_scheme(prof.scheme_guid)
