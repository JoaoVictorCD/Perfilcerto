"""Testes do algoritmo com uma GPU simulada (rodam em qualquer sistema).

    python -m unittest discover -s tests
"""

import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))

from perfilcerto.profiles import build_profiles  # noqa: E402
from perfilcerto.safety import SafetyLimits, clamp_offset, effective_gpu_temp_stop  # noqa: E402
from perfilcerto.tuner import Checkpoint, Outcome, Range, Tuner  # noqa: E402


class FakeGpu:
    """GPU simulada: estável até `core_ok`/`mem_ok`; acima disso falha."""

    def __init__(self, core_ok=120, mem_ok=300, core_max=1000, mem_max=3000,
                 band_drop_from=None, hot=False, broken=False, crash_at_core=None,
                 confirm_flaky=0):
        self.core_ok, self.mem_ok = core_ok, mem_ok
        self.core_max, self.mem_max = core_max, mem_max
        self.band_drop_from = band_drop_from
        self.hot, self.broken = hot, broken
        self.crash_at_core = crash_at_core
        self.confirm_flaky = confirm_flaky      # quantas confirmações falham
        self.core = self.mem = 0
        self.applied = []
        self.recovers = 0
        self.stress_calls = 0

    def ranges(self):
        return Range(-1000, self.core_max), Range(-1000, self.mem_max)

    def apply(self, core, mem):
        self.core, self.mem = core, mem
        self.applied.append((core, mem))

    def stress(self, seconds):
        self.stress_calls += 1
        if self.crash_at_core is not None and self.core >= self.crash_at_core:
            raise SystemExit("PC travou")
        if self.broken:
            return Outcome(False, "erro-calculo", 300.0, 70)
        if self.hot:
            return Outcome(False, "temperatura", 300.0, 90)
        band = 300.0 + self.mem * 0.05
        if self.band_drop_from is not None and self.mem >= self.band_drop_from:
            band = 250.0
        if seconds >= 200 and self.confirm_flaky > 0:
            self.confirm_flaky -= 1
            return Outcome(False, "erro-calculo", band, 75)
        if self.core > self.core_ok:
            return Outcome(False, "driver", band, 75)
        if self.mem > self.mem_ok:
            return Outcome(False, "erro-memoria", band, 75)
        return Outcome(True, "", band, 75)

    def recover(self):
        self.recovers += 1


def make_tuner(gpu, cp_path, limits=None):
    return Tuner(gpu, Checkpoint(cp_path), limits or SafetyLimits(),
                 step_seconds=1, confirm_seconds=300, log=lambda m: None)


class TunerTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.cp = os.path.join(self.dir.name, "cp.json")

    def tearDown(self):
        self.dir.cleanup()

    def test_finds_limits_with_margin(self):
        gpu = FakeGpu(core_ok=120, mem_ok=300)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.status, "ok")
        self.assertEqual(res.core_limit, 120)          # 15-em-15 até 120
        self.assertEqual(res.core_final, 90)           # 2 passos de margem
        self.assertEqual(res.mem_limit, 300)           # 100-em-100 até 300
        self.assertEqual(res.mem_final, 100)
        self.assertEqual(gpu.applied[-1], (0, 0))      # termina no padrão
        self.assertGreaterEqual(gpu.recovers, 1)       # queda do driver tratada

    def test_never_exceeds_caps(self):
        gpu = FakeGpu(core_ok=10_000, mem_ok=10_000)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.core_limit, 300)          # 20 x 15 = teto 300
        self.assertEqual(res.mem_limit, 1000)
        self.assertTrue(all(c <= 300 and m <= 1000 for c, m in gpu.applied))

    def test_respects_driver_range(self):
        gpu = FakeGpu(core_ok=10_000, mem_ok=10_000, core_max=100, mem_max=200)
        res = make_tuner(gpu, self.cp).run()
        self.assertLessEqual(res.core_limit, 100)
        self.assertLessEqual(res.mem_limit, 200)
        self.assertTrue(all(c <= 100 and m <= 200 for c, m in gpu.applied))

    def test_unstable_from_factory_changes_nothing(self):
        gpu = FakeGpu(broken=True)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.status, "instavel-de-fabrica")
        self.assertEqual(gpu.applied, [(0, 0), (0, 0)])

    def test_too_hot_stops(self):
        gpu = FakeGpu(hot=True)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.status, "temperatura")
        self.assertEqual(res.core_final, 0)

    def test_bandwidth_drop_counts_as_failure(self):
        gpu = FakeGpu(core_ok=60, mem_ok=10_000, band_drop_from=400)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.mem_limit, 300)

    def test_confirm_failure_backs_off(self):
        gpu = FakeGpu(core_ok=120, mem_ok=300, confirm_flaky=2)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.status, "ok")
        self.assertEqual(res.mem_final, 0)             # recuou a memória uma vez (100 -> 0)
        self.assertEqual(res.core_final, 75)           # e o núcleo uma vez

    def test_resumes_after_pc_crash(self):
        gpu = FakeGpu(core_ok=10_000, mem_ok=300, crash_at_core=105)
        with self.assertRaises(SystemExit):
            make_tuner(gpu, self.cp).run()
        # "Reinicia o PC": GPU nova, mesmo checkpoint
        gpu2 = FakeGpu(core_ok=10_000, mem_ok=300)
        res = make_tuner(gpu2, self.cp).run()
        self.assertEqual(res.core_limit, 90)           # 105 travou -> último bom 90
        self.assertEqual(res.core_final, 60)
        self.assertNotIn(105, [c for c, _ in gpu2.applied])
        self.assertEqual(res.mem_limit, 300)

    def test_no_support(self):
        gpu = FakeGpu(core_max=0, mem_max=0)
        res = make_tuner(gpu, self.cp).run()
        self.assertEqual(res.status, "sem-suporte")
        self.assertEqual(gpu.stress_calls, 0)


class SafetyTests(unittest.TestCase):
    def test_clamp(self):
        self.assertEqual(clamp_offset(400, -500, 1000, 250), 250)
        self.assertEqual(clamp_offset(400, -500, 100, 250), 100)
        self.assertEqual(clamp_offset(-50, -500, 1000, 250), 0)

    def test_temp_stop_uses_manufacturer_limit(self):
        self.assertEqual(effective_gpu_temp_stop(87), 82)
        self.assertEqual(effective_gpu_temp_stop(100), 87)
        self.assertEqual(effective_gpu_temp_stop(None), 87)


class ProfileTests(unittest.TestCase):
    def test_build(self):
        p = build_profiles(210, 400, 1196, 2691)
        for k in p:
            self.assertEqual((p[k].core_offset, p[k].mem_offset), (210, 400))
        self.assertEqual(p["economia"].gpu_clock_cap_mhz, 1196)
        self.assertEqual(p["equilibrado"].gpu_clock_cap_mhz, 2691)
        self.assertEqual(p["desempenho"].gpu_clock_cap_mhz, 0)
        self.assertEqual((p["economia"].boost_mode, p["economia"].epp, p["economia"].sched), (0, 80, 4))
        self.assertEqual((p["equilibrado"].boost_mode, p["equilibrado"].epp), (4, 50))
        self.assertEqual((p["desempenho"].boost_mode, p["desempenho"].epp), (2, 0))


if __name__ == "__main__":
    unittest.main()
