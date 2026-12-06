"""Carga na CPU para validar os perfis (não altera nada na CPU).

Cada núcleo lógico roda uma cadeia de contas inteiras com resultado conhecido.
Se algum núcleo devolver um resultado diferente, o processador está instável
naquele perfil — algo raro, já que o PerfilCerto não faz overclock de CPU.

O objetivo principal é ver a temperatura e o clock com o perfil Desempenho
ativo e confirmar que o turbo está funcionando.
"""

from __future__ import annotations

import multiprocessing as mp
import os
import time
from dataclasses import dataclass

_MASK = 0xFFFFFFFFFFFFFFFF


def _chain(seed: int, rounds: int) -> int:
    x = seed
    for _ in range(rounds):
        x = (x * 6364136223846793005 + 1442695040888963407) & _MASK
        x ^= x >> 29
    return x


def _worker(args: tuple[int, int, float]) -> tuple[int, int]:
    seed, rounds, seconds = args
    expected = _chain(seed, rounds)
    ok = bad = 0
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if _chain(seed, rounds) == expected:
            ok += 1
        else:
            bad += 1
    return ok, bad


@dataclass
class CpuOutcome:
    ok: bool
    rounds_ok: int
    rounds_bad: int
    workers: int
    rounds: int = 0
    seconds: float = 0.0

    @property
    def mips(self) -> float:
        """Milhões de iterações da cadeia de contas por segundo (todos os processos juntos)."""
        return self.rounds_ok * self.rounds / self.seconds / 1e6 if self.seconds else 0.0


def run_cpu_stress(seconds: float, rounds: int = 200_000, workers: int | None = None) -> CpuOutcome:
    workers = workers or os.cpu_count() or 4
    jobs = [(1000 + i, rounds, seconds) for i in range(workers)]
    with mp.Pool(workers) as pool:
        results = pool.map(_worker, jobs)
    ok = sum(r[0] for r in results)
    bad = sum(r[1] for r in results)
    return CpuOutcome(ok=bad == 0, rounds_ok=ok, rounds_bad=bad, workers=workers, rounds=rounds, seconds=seconds)
