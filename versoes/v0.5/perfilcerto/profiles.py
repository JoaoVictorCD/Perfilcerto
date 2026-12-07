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
| Modo da ASUS (v0.5)            | Silencioso          | Silencioso ou Equilibrado| Turbo          |
|                                |                     | (medido: curva da CPU)   |                |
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
#   1 = v0.1-v0.3   2 = v0.4.1   3 = v0.4.2   4 = v0.5 (modo da ASUS do Equilibrado medido)
PROFILES_FORMAT = 4
MANUAL = "manual"
DISPLAY = {"economia": "Economia", "equilibrado": "Equilibrado", "desempenho": "Desempenho", "manual": "Manual"}

# Fonte dos três perfis principais (v0.5):
#   "perfilcerto" - os ajustes medidos pelo PerfilCerto
#   "fabrica"     - os modos oficiais da ASUS, plano Equilibrado do Windows e GPU de fábrica
SOURCES = ("perfilcerto", "fabrica")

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
    cpu_pl1_w: int = 0              # (v0.4.1, não é mais usado: a BIOS mantinha o limite)
    cpu_pl2_w: int = 0
    cpu_freq_cap_mhz: int = 0       # clock máximo da CPU pelo Windows (0 = sem limite)
    scheme_guid: str = ""
    fan_cpu: list | None = None     # curva de ventoinha (só no perfil Manual): 8 pontos [temp, %]
    fan_gpu: list | None = None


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
                      {"cpu_freq_cap_mhz": MHz}
    """
    from .asus import PROFILE_MODE
    caps = {"economia": economy_cap, "equilibrado": balanced_cap, "desempenho": 0}
    out = {k: Profile(k, core_offset=core, mem_offset=mem, gpu_clock_cap_mhz=caps[k],
                      asus_mode=PROFILE_MODE[k], **CPU_POLICY[k])
           for k in PROFILE_NAMES}
    for key, value in (balanced_cpu or {}).items():
        if key == "cpu_freq_cap_mhz":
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
                "funcionando, mas o Equilibrado ainda não passou pela nova curva da CPU (modo "
                "Silencioso x Equilibrado da ASUS). Rode a otimização de novo para atualizar.")
    return None


def source() -> str:
    s = read_config().get("fonte", "perfilcerto")
    return s if s in SOURCES else "perfilcerto"


def set_source(value: str) -> None:
    if value not in SOURCES:
        raise ValueError(value)
    write_config_values(fonte=value)


def load_manual() -> Profile | None:
    data = read_config().get(MANUAL)
    if not data:
        return None
    known = {f.name for f in fields(Profile)}
    return Profile(**{k: v for k, v in data.items() if k in known})


def default_manual() -> Profile:
    """Ponto de partida do perfil Manual: o Equilibrado medido (ou o padrão)."""
    base = (load_profiles() or {}).get("equilibrado")
    if base is None:
        from .asus import PROFILE_MODE
        return Profile(MANUAL, asus_mode=PROFILE_MODE["equilibrado"], **CPU_POLICY["equilibrado"])
    d = asdict(base)
    d.update(name=MANUAL, scheme_guid="", fan_cpu=None, fan_gpu=None)
    return Profile(**d)


def save_manual(prof: Profile) -> None:
    prof.name = MANUAL
    write_config_values(**{MANUAL: asdict(prof)})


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
    """Troca o modo da ASUS e cuida das curvas de ventoinha.

    Nenhum limite de potência é escrito (v0.4.2). Se uma curva de ventoinha
    do perfil Manual foi gravada antes, a curva de fábrica do novo modo é
    gravada de volta depois da troca de modo.
    """
    from . import fans

    warnings: list[str] = []
    cfg = read_config()
    try:
        if cfg.get("limite_cpu_aplicado"):
            ok = asus.reset_power_limits(prof.asus_mode)   # limpa o que a v0.4.1 escreveu
            write_config_values(limite_cpu_aplicado=False)
        else:
            ok = asus.set_mode(prof.asus_mode)
        if not ok:
            warnings.append("A BIOS da ASUS recusou a troca de modo.")
    except Exception as exc:
        warnings.append(f"Não foi possível trocar o modo da ASUS ({exc}).")
        return warnings

    wants_fans = bool(prof.fan_cpu or prof.fan_gpu)
    factory = fans.factory_curves(asus, cfg)
    if factory and not cfg.get("curvas_fabrica"):
        write_config_values(curvas_fabrica={str(m): c for m, c in factory.items()})
    try:
        if cfg.get("curva_ventoinha_aplicada") and factory:
            for fan in fans.FANS:                      # volta à curva de fábrica do modo
                asus.set_fan_curve(fan, factory[prof.asus_mode][fan])
        wrote = False
        if wants_fans:
            if not factory:
                warnings.append("Não foi possível ler as curvas de fábrica: as curvas de ventoinha "
                                "do perfil Manual não foram aplicadas.")
            else:
                for fan, curve in (("cpu", prof.fan_cpu), ("gpu", prof.fan_gpu)):
                    if curve:
                        pts, _ = fans.validate(curve, fans.floor_for(factory, fan))
                        if asus.set_fan_curve(fan, pts):
                            wrote = True
                        else:
                            warnings.append(f"A BIOS recusou a curva da ventoinha da {fan.upper()}.")
        if wrote != bool(cfg.get("curva_ventoinha_aplicada")):
            write_config_values(curva_ventoinha_aplicada=wrote)
    except Exception as exc:
        warnings.append(f"Não foi possível ajustar as ventoinhas ({exc}).")
    return warnings


def remove_schemes(profiles: dict[str, Profile]) -> None:
    windows.activate_scheme(windows.BALANCED_SCHEME)
    for prof in profiles.values():
        if prof.scheme_guid:
            windows.delete_scheme(prof.scheme_guid)
