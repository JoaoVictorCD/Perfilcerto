"""Limites de segurança do PerfilCerto.

Todos os limites ficam neste arquivo, num só lugar, para que qualquer pessoa
possa conferir o que o programa pode ou não pode fazer.

Regra geral: o PerfilCerto NUNCA aumenta voltagem, potência máxima ou limite
de temperatura. Ele só mexe no deslocamento (offset) de clock da GPU, e sempre
dentro da faixa que o próprio driver da NVIDIA informa, e no modo de turbo da
CPU que o Windows já oferece.
"""

from dataclasses import dataclass


@dataclass(frozen=True)
class SafetyLimits:
    # --- GPU: deslocamento de clock -------------------------------------
    # Teto do offset do núcleo, mesmo que o driver permita mais.
    core_offset_cap_mhz: int = 250
    # Tamanho de cada passo durante a busca.
    core_step_mhz: int = 15
    # Teto do offset da memória, mesmo que o driver permita mais.
    mem_offset_cap_mhz: int = 500
    mem_step_mhz: int = 50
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

    # --- Perfil Equilibrado -----------------------------------------------
    # Fração do offset estável usada no perfil Equilibrado.
    balanced_core_fraction: float = 0.6

    # --- Economia ---------------------------------------------------------
    # Clock máximo da GPU no perfil Economia, como fração do clock máximo.
    economy_gpu_clock_fraction: float = 0.65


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
