"""Limites de segurança do PerfilCerto.

Todos os limites ficam neste arquivo, num só lugar, para que qualquer pessoa
possa conferir o que o programa pode ou não pode fazer.

Regra geral: o PerfilCerto NUNCA aumenta voltagem, potência máxima ou limite
de temperatura. Ele só mexe no deslocamento (offset) de clock da GPU, e sempre
dentro da faixa que o próprio driver da NVIDIA informa, e no modo de turbo da
CPU que o Windows já oferece.

Desde a v0.4.1 o perfil Equilibrado também pode LIMITAR a CPU (potência pela
BIOS da ASUS, ou clock máximo pelo Windows). Esses limites só ficam abaixo do
que o fabricante já permite: o teto usado é o consumo medido no próprio
notebook com as configurações de fábrica.
"""

from dataclasses import dataclass


@dataclass(frozen=True)
class SafetyLimits:
    # --- GPU: deslocamento de clock -------------------------------------
    # Teto do offset do núcleo, mesmo que o driver permita mais.
    # (v0.3: subiu de 250 para 300; no TUF F16 de teste, +240 passou sem falhas.)
    core_offset_cap_mhz: int = 300
    # Tamanho de cada passo durante a busca.
    core_step_mhz: int = 15
    # Teto do offset da memória, mesmo que o driver permita mais.
    # (v0.3: subiu de 500 para 1000, com passos de 100.)
    mem_offset_cap_mhz: int = 1000
    mem_step_mhz: int = 100
    # Quantos passos voltar depois de achar o limite (margem de segurança).
    margin_steps: int = 2

    # --- Temperaturas ----------------------------------------------------
    # Teste é interrompido se a GPU passar disso. O valor real usado é o
    # menor entre este e (limite de "slowdown" do fabricante - 5 °C).
    gpu_temp_stop_c: int = 87
    # A CPU só é medida de forma aproximada (sensor ACPI do Windows).
    cpu_temp_stop_c: int = 95

    # --- Validação de desempenho da memória ------------------------------
    # Memória de vídeo GDDR6/GDDR7 corrige erros sozinha e fica MAIS LENTA
    # quando instável. Se a banda medida cair mais que isto em relação ao
    # melhor resultado, consideramos que passou do limite.
    mem_bandwidth_drop_pct: float = 1.5

    # --- Varredura de eficiência (perfis Equilibrado e Economia) ----------
    # Limites de clock testados, como fração do clock máximo atingido no teste.
    sweep_fractions: tuple = (1.0, 0.9, 0.8, 0.7, 0.6, 0.5, 0.4)
    sweep_seconds: float = 30
    # Equilibrado: o ponto de maior desempenho por watt que ainda entrega
    # pelo menos esta fração do desempenho máximo ("sem cortes agressivos").
    balanced_min_perf: float = 0.85

    # --- Varredura de eficiência da CPU (perfil Equilibrado, v0.4.1) -----
    # Potência testada, como fração do consumo medido sem limite (BIOS ASUS).
    cpu_power_fractions: tuple = (0.8, 0.65, 0.5)
    # Clock máximo testado, como fração do clock medido sem limite (Windows).
    cpu_clock_fractions: tuple = (0.9, 0.8, 0.7)
    cpu_sweep_seconds: float = 25
    # Menor limite de potência que o PerfilCerto escreve (W).
    cpu_min_power_w: int = 15
    # No perfil, o limite curto (PL2) pode passar o longo (PL1) nesta proporção,
    # para manter a resposta rápida em cargas curtas; nunca acima do medido de fábrica.
    cpu_pl2_ratio: float = 1.3
    # Se o consumo medido passar o limite escrito em mais que isto, a BIOS
    # ignorou o limite (o PerfilCerto passa a usar o limite de clock do Windows).
    cpu_power_tolerance: float = 1.15

    # --- Valores de reserva (quando a GPU não aceita limitar o clock) -----
    balanced_core_fraction: float = 0.6
    economy_gpu_clock_fraction: float = 0.5


LIMITS = SafetyLimits()


def effective_gpu_temp_stop(slowdown_c: int | None, limits: SafetyLimits = LIMITS) -> int:
    """Temperatura de parada da GPU, respeitando o limite do fabricante."""
    if slowdown_c and slowdown_c > 0:
        return min(limits.gpu_temp_stop_c, slowdown_c - 5)
    return limits.gpu_temp_stop_c


def clamp_offset(value: int, driver_min: int, driver_max: int, cap: int) -> int:
    """Mantém um offset dentro da faixa do driver E do teto do PerfilCerto.

    Nunca devolve valor negativo: o PerfilCerto não faz underclock por offset.
    """
    upper = min(driver_max, cap)
    lower = max(0, driver_min)
    return max(lower, min(value, upper))
