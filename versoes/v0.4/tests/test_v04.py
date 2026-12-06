"""Testes da v0.4: módulo ASUS (protocolo), pontuação e correções."""

import os
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))


class AsusProtocol(unittest.TestCase):
    def test_build_call_layout(self):
        from perfilcerto.asus import DEVS, DSTS, PERFORMANCE_MODE, TEMP_CPU, build_call
        raw = build_call(DSTS, TEMP_CPU)
        self.assertEqual(struct.unpack("<IIIi", raw), (DSTS, 8, TEMP_CPU, 0))
        raw = build_call(DEVS, PERFORMANCE_MODE, 2)
        self.assertEqual(struct.unpack("<IIIi", raw), (DEVS, 8, PERFORMANCE_MODE, 2))

    def test_decoding(self):
        from perfilcerto.asus import decode_fan_rpm, decode_get, decode_temp
        self.assertEqual(decode_get(struct.pack("<i", 65536 + 61) + b"\0" * 12), 61)
        self.assertLess(decode_get(struct.pack("<i", 0) + b"\0" * 12), 0)   # não suportado
        self.assertEqual(decode_temp(61), 61)
        self.assertIsNone(decode_temp(0))
        self.assertIsNone(decode_temp(-1))
        self.assertEqual(decode_fan_rpm(26), 2600)
        self.assertIsNone(decode_fan_rpm(-5))

    def test_profile_modes(self):
        from perfilcerto.profiles import build_profiles
        p = build_profiles(0, 0, 0, 0)
        self.assertEqual((p["economia"].asus_mode, p["equilibrado"].asus_mode, p["desempenho"].asus_mode), (2, 0, 1))


class FakeAsus:
    def __init__(self):
        self.modes = []

    def set_mode(self, m):
        self.modes.append(m)
        return True


class ReducedFunctionality(unittest.TestCase):
    def test_caps_skip_unavailable_parts(self):
        from perfilcerto import profiles
        prof = profiles.build_profiles(0, 0, 1200, 0)["economia"]
        asus = FakeAsus()
        warn = profiles.apply_profile(prof, None, asus, {"asus_modos": False, "perfis_cpu": False})
        self.assertEqual(asus.modes, [])                     # modo da ASUS desligado pelo diagnóstico
        self.assertTrue(any("GPU NVIDIA" in w for w in warn))
        warn = profiles.apply_profile(prof, None, asus, {"asus_modos": True, "perfis_cpu": False})
        self.assertEqual(asus.modes, [2])


class Scores(unittest.TestCase):
    def test_reference_is_1000(self):
        from perfilcerto.benchmark import REFERENCE, scores
        s = scores(dict(REFERENCE, gpu_w=50, cpu_w=40))
        self.assertEqual(s["total"], 1000)
        self.assertEqual(s["gpu_pontos_por_w"], 20.0)
        self.assertEqual(s["cpu_pontos_por_w"], 25.0)

    def test_weak_part_pulls_total_down(self):
        from perfilcerto.benchmark import REFERENCE, scores
        raw = dict(REFERENCE)
        raw["gpu_gflops"] = REFERENCE["gpu_gflops"] / 4      # GPU 250 pontos, resto 1000
        self.assertEqual(scores(raw)["total"], 794)          # média geométrica das 6 notas (v0.4.2)

    def test_demo_compare_three_profiles(self):
        d = tempfile.TemporaryDirectory()
        os.environ["PERFILCERTO_DATA"] = d.name
        try:
            from perfilcerto import benchmark, engine, profiles
            profiles.save_profiles(profiles.build_profiles(90, 100, 1200, 2700), {"perfil_ativo": "equilibrado"})
            rep = benchmark.run(True, lambda m: None, demo=True)
            self.assertEqual([r["perfil"] for r in rep["resultados"]], list(profiles.PROFILE_NAMES))
            totals = {r["perfil"]: r["total"] for r in rep["resultados"]}
            self.assertGreater(totals["desempenho"], totals["economia"])
            self.assertIn("Pontuação do PerfilCerto", engine.report_text(engine.load_report(rep["id"])))
            self.assertEqual(engine.list_reports()[0]["melhor"], max(totals.values()))
        finally:
            d.cleanup()


class Fixes(unittest.TestCase):
    def test_model_dedupe(self):
        from perfilcerto.sysinfo import _model
        self.assertEqual(_model("ASUS TUF Gaming F16 FX608JHR_FX608JHR"), "ASUS TUF Gaming F16 FX608JHR")
        self.assertEqual(_model("Legion 5 15ACH6H"), "Legion 5 15ACH6H")
        self.assertEqual(_model("A_B"), "A_B")


if __name__ == "__main__":
    unittest.main()
