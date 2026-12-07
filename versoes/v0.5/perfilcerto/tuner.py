"""O algoritmo de ajuste automático.

Este arquivo NÃO conversa com o hardware diretamente: ele recebe um "backend"
com quatro operações (aplicar offsets, rodar estresse, ler faixas, recuperar
de queda). Assim a lógica pode ser testada com um hardware simulado
(veja tests/test_tuner.py).

Fases:
  1. baseline  - testa no clock de fábrica. Se falhar, o PC já tem problema
                 (poeira, driver, defeito) e NÃO ajustamos nada.
  2. core      - sobe o offset do núcleo em passos até falhar.
  3. mem       - com o núcleo já definido, sobe o offset da memória.
  4. confirm   - teste mais longo com os dois juntos; se falhar, recua.

Cada passo é gravado num arquivo de checkpoint ANTES de ser testado. Se o PC
travar e reiniciar no meio, ao abrir de novo o programa sabe qual valor
estava sendo testado e o considera reprovado.
"""

from __future__ import annotations

import json
import os
from dataclasses import asdict, dataclass, field
from typing import Callable, Protocol

from .safety import LIMITS, SafetyLimits, clamp_offset


@dataclass
class Outcome:
    ok: bool
    reason: str = ""
    bandwidth_gbps: float | None = None
    max_gpu_temp: int = 0
    max_core_mhz: int = 0
    alu_rate: float = 0.0
    avg_power_w: float = 0.0


@dataclass
class Range:
    minimum: int
    maximum: int


class Backend(Protocol):
    def ranges(self) -> tuple[Range, Range]: ...           # (núcleo, memória)
    def apply(self, core: int, mem: int) -> None: ...
    def stress(self, seconds: float) -> Outcome: ...
    def recover(self) -> None: ...                          # depois de queda do driver


@dataclass
class TuneResult:
    status: str                      # "ok", "instavel-de-fabrica", "temperatura", "sem-suporte"
    core_limit: int = 0              # maior offset que passou
    mem_limit: int = 0
    core_final: int = 0              # com margem de segurança
    mem_final: int = 0
    steps: list[dict] = field(default_factory=list)
    message: str = ""


class Cancelled(Exception):
    """O usuário pediu para parar."""


class Checkpoint:
    """Guarda o progresso em JSON para sobreviver a travamentos."""

    def __init__(self, path: str):
        self.path = path
        self.data: dict = {}
        if os.path.exists(path):
            try:
                with open(path, encoding="utf-8") as fh:
                    self.data = json.load(fh)
            except (OSError, ValueError):
                self.data = {}

    def save(self) -> None:
        tmp = self.path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(self.data, fh, indent=2)
            fh.flush()
            os.fsync(fh.fileno())
        os.replace(tmp, self.path)

    def clear(self) -> None:
        self.data = {}
        try:
            os.remove(self.path)
        except OSError:
            pass

    @property
    def interrupted(self) -> bool:
        return bool(self.data.get("testing"))


class Tuner:
    def __init__(self, backend: Backend, checkpoint: Checkpoint,
                 limits: SafetyLimits = LIMITS,
                 step_seconds: float = 60, confirm_seconds: float = 300,
                 log: Callable[[str], None] = print,
                 on_event: Callable[[dict], None] | None = None,
                 should_stop: Callable[[], bool] | None = None):
        self.b = backend
        self.cp = checkpoint
        self.lim = limits
        self.step_seconds = step_seconds
        self.confirm_seconds = confirm_seconds
        self.log = log
        self.on_event = on_event or (lambda e: None)
        self.should_stop = should_stop or (lambda: False)
        self.result = TuneResult(status="ok")

    # ------------------------------------------------------------------
    def _record(self, phase: str, core: int, mem: int, out: Outcome) -> None:
        step = {"fase": phase, "core": core, "mem": mem, **asdict(out)}
        self.result.steps.append(step)
        self.cp.data.setdefault("steps", []).append(step)
        self.on_event({"tipo": "passo", **step})

    def _test(self, phase: str, core: int, mem: int, seconds: float) -> Outcome:
        if self.should_stop():
            raise Cancelled()
        # Grava ANTES de testar: se travar, sabemos o que estava em teste.
        self.cp.data["testing"] = {"fase": phase, "core": core, "mem": mem}
        self.cp.save()
        self.on_event({"tipo": "teste", "fase": phase, "core": core, "mem": mem, "segundos": seconds})
        self.b.apply(core, mem)
        out = self.b.stress(seconds)
        self.cp.data["testing"] = None
        if self.should_stop():
            # Cancelado no meio: o passo não conta como aprovado nem reprovado.
            self.cp.save()
            raise Cancelled()
        self._record(phase, core, mem, out)
        self.cp.save()
        if not out.ok and out.reason == "driver":
            self.b.recover()
        return out

    def _resume_failure(self) -> None:
        """Se o PC travou no meio do teste anterior, marca aquele passo como reprovado."""
        t = self.cp.data.get("testing")
        if not t:
            return
        self.log(f"O teste anterior travou o PC em {t['fase']} "
                 f"(núcleo +{t['core']}, memória +{t['mem']}). Esse valor foi reprovado.")
        self.cp.data.setdefault("crashed", []).append(t)
        self.cp.data["testing"] = None
        self.cp.save()

    def _crashed_at(self, phase: str) -> int | None:
        values = [c["core"] if phase == "core" else c["mem"]
                  for c in self.cp.data.get("crashed", []) if c["fase"] == phase]
        return min(values) if values else None

    # ------------------------------------------------------------------
    def _search(self, phase: str, step: int, cap: int, rng: Range, fixed: int) -> int:
        """Sobe em passos até falhar. Devolve o último valor aprovado."""
        done = self.cp.data.get(f"{phase}_done")
        if done is not None:
            return done
        last_good = self.cp.data.get(f"{phase}_last_good", 0)
        crash_at = self._crashed_at(phase)
        best_band: float | None = self.cp.data.get("best_band")
        upper = clamp_offset(cap, rng.minimum, rng.maximum, cap)
        value = last_good + step
        while value <= upper:
            if crash_at is not None and value >= crash_at:
                self.log(f"Parando em +{last_good}: +{crash_at} travou o PC antes.")
                break
            core, mem = (value, 0) if phase == "core" else (fixed, value)
            self.log(f"Testando {'núcleo' if phase == 'core' else 'memória'} +{value} MHz...")
            out = self._test(phase, core, mem, self.step_seconds)
            if out.ok and phase == "mem" and out.bandwidth_gbps and best_band:
                drop = (best_band - out.bandwidth_gbps) / best_band * 100
                if drop > self.lim.mem_bandwidth_drop_pct:
                    out = Outcome(False, "banda", out.bandwidth_gbps, out.max_gpu_temp, out.max_core_mhz)
                    self.log(f"  Banda caiu {drop:.1f}%: a memória está corrigindo erros.")
                    if self.result.steps:      # o passo já foi gravado como aprovado: corrige
                        self.result.steps[-1].update(ok=False, reason="banda")
            if out.reason == "temperatura":
                self.result.status = "temperatura"
                break
            if not out.ok:
                self.log(f"  Reprovado ({out.reason}).")
                break
            self.log("  Aprovado.")
            last_good = value
            if out.bandwidth_gbps and (best_band is None or out.bandwidth_gbps > best_band):
                best_band = out.bandwidth_gbps
                self.cp.data["best_band"] = best_band
            self.cp.data[f"{phase}_last_good"] = last_good
            self.cp.save()
            value += step
        self.cp.data[f"{phase}_done"] = last_good
        self.cp.save()
        return last_good

    def run(self) -> TuneResult:
        try:
            return self._run()
        except Cancelled:
            self.b.apply(0, 0)
            self.result.status = "cancelado"
            self.result.message = ("Teste cancelado. A GPU voltou ao padrão de fábrica; "
                                   "na próxima otimização o teste continua de onde parou.")
            return self.result

    def _run(self) -> TuneResult:
        self._resume_failure()
        core_rng, mem_rng = self.b.ranges()
        if core_rng.maximum <= 0:
            self.result.status = "sem-suporte"
            self.result.message = "O driver não permite ajustar o clock desta GPU."
            return self.result

        # 1. Baseline
        if not self.cp.data.get("baseline_ok"):
            self.log("Testando no clock de fábrica...")
            out = self._test("baseline", 0, 0, self.step_seconds)
            if not out.ok:
                self.b.apply(0, 0)
                self.result.status = ("temperatura" if out.reason == "temperatura"
                                      else "instavel-de-fabrica")
                self.result.message = ("A GPU falhou no teste mesmo sem nenhum ajuste. "
                                       "Nada foi alterado. Verifique limpeza, temperatura e driver.")
                return self.result
            self.cp.data["baseline_ok"] = True
            self.cp.data["best_band"] = out.bandwidth_gbps
            self.cp.save()

        # 2. Núcleo
        core_good = self._search("core", self.lim.core_step_mhz,
                                 self.lim.core_offset_cap_mhz, core_rng, 0)
        core_final = max(0, core_good - self.lim.margin_steps * self.lim.core_step_mhz)

        # 3. Memória
        mem_good = 0
        if self.result.status == "ok":
            mem_good = self._search("mem", self.lim.mem_step_mhz,
                                    self.lim.mem_offset_cap_mhz, mem_rng, core_final)
        mem_final = max(0, mem_good - self.lim.margin_steps * self.lim.mem_step_mhz)

        # 4. Confirmação: se falhar, recua memória e núcleo alternadamente
        if self.result.status == "ok" and (core_final or mem_final):
            self.log("Teste final de confirmação...")
            turn = "mem"
            while True:
                out = self._test("confirm", core_final, mem_final, self.confirm_seconds)
                if out.ok:
                    break
                if out.reason == "temperatura":
                    self.result.status = "temperatura"
                    break
                if core_final == 0 and mem_final == 0:
                    break
                if turn == "mem" and mem_final > 0:
                    mem_final = max(0, mem_final - self.lim.mem_step_mhz)
                elif core_final > 0:
                    core_final = max(0, core_final - self.lim.core_step_mhz)
                else:
                    mem_final = max(0, mem_final - self.lim.mem_step_mhz)
                turn = "core" if turn == "mem" else "mem"
                self.log(f"  Recuando para núcleo +{core_final}, memória +{mem_final}.")

        if self.result.status == "temperatura":
            self.result.message = ("A GPU chegou ao limite de temperatura. Os ajustes "
                                   "foram mantidos conservadores; limpe as ventoinhas.")

        self.b.apply(0, 0)
        self.result.core_limit, self.result.mem_limit = core_good, mem_good
        self.result.core_final, self.result.mem_final = core_final, mem_final
        self.cp.data["result"] = asdict(self.result) | {"steps": None}
        self.cp.save()
        return self.result
