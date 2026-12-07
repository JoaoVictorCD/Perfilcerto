"""Testes da v0.3: escolha dos limites por eficiência, relatórios e bandeja."""

import json
import os
import sys
import tempfile
import time
import unittest

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))


def pts(rows):
    return [{"frac": f, "cap": c, "ok": ok, "rate": r, "watts": w} for f, c, ok, r, w in rows]


class ChooseCaps(unittest.TestCase):
    def test_balanced_is_best_perf_per_watt_above_85(self):
        from perfilcerto.engine import choose_caps
        p = pts([(1.0, 0, True, 10.0, 72), (0.9, 2700, True, 9.0, 58), (0.8, 2400, True, 8.0, 47),
                 (0.7, 2100, True, 7.0, 38), (0.4, 1200, True, 4.0, 22)])
        eco, bal, why = choose_caps(p)
        self.assertEqual(bal, 2700)          # 0.8 seria mais eficiente, mas fica abaixo de 85%
        self.assertEqual(eco, 2100)          # v0.4.1: o ponto mais eficiente da curva
        self.assertIn("Equilibrado", why)

    def test_no_limit_when_full_speed_is_most_efficient(self):
        from perfilcerto.engine import choose_caps
        p = pts([(1.0, 0, True, 10.0, 50), (0.9, 2700, True, 9.0, 50)])
        eco, bal, _ = choose_caps(p)
        self.assertEqual(bal, 0)
        self.assertEqual(eco, 0)             # v0.4.1: sem limite já é o mais eficiente

    def test_failed_points_are_ignored(self):
        from perfilcerto.engine import choose_caps
        p = pts([(1.0, 0, True, 10.0, 72), (0.9, 2700, False, 0, 0), (0.5, 1500, False, 0, 0),
                 (0.6, 1800, True, 6.0, 30)])
        eco, bal, _ = choose_caps(p)
        self.assertEqual(eco, 1800)
        self.assertEqual(bal, 0)

    def test_without_reference_falls_back(self):
        from perfilcerto.engine import choose_caps
        eco, bal, why = choose_caps(pts([(1.0, 0, False, 0, 0)]))
        self.assertEqual((eco, bal), (0, 0))


class Reports(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        os.environ["PERFILCERTO_DATA"] = self.dir.name

    def tearDown(self):
        self.dir.cleanup()

    def test_legacy_v01_report_is_migrated(self):
        from perfilcerto import engine
        with open(os.path.join(self.dir.name, "relatorio.json"), "w", encoding="utf-8") as fh:
            json.dump({"versao": "0.1.0", "data": "2026-12-06T14:54:47", "resultado": "ok",
                       "final_nucleo": 210, "final_memoria": 400, "passos": []}, fh)
        open(os.path.join(self.dir.name, "relatorio.txt"), "w").write("texto")
        reps = engine.list_reports()
        self.assertEqual(len(reps), 1)
        self.assertEqual(reps[0]["final_nucleo"], 210)
        self.assertFalse(os.path.exists(os.path.join(self.dir.name, "relatorio.json")))
        self.assertIsNotNone(engine.load_report(reps[0]["id"]))

    def test_report_written_during_run_and_has_sweep(self):
        from perfilcerto import demo, engine
        from perfilcerto.sensors import FakeMonitor
        demo.SPEEDUP = 2000
        seen = []

        def on_event(e):
            if e["tipo"] == "passo" and not seen:
                seen.append(engine.list_reports())  # já existe durante a execução

        rep = engine.optimize(True, lambda m: None, on_event,
                              backend_factory=demo.backend_factory(FakeMonitor()), demo=True)
        self.assertEqual(seen[0][0]["resultado"], "em-andamento")
        self.assertEqual(rep["resultado"], "ok")
        ef = rep["eficiencia"]
        self.assertTrue(ef["suportado"])
        self.assertEqual(len(ef["pontos"]), 7)
        cfg = json.load(open(os.path.join(self.dir.name, "config.json"), encoding="utf-8"))
        caps = {k: v["gpu_clock_cap_mhz"] for k, v in cfg["profiles"].items()}
        self.assertEqual(caps["desempenho"], 0)
        self.assertGreater(caps["equilibrado"], caps["economia"])
        saved = engine.load_report(rep["id"])
        self.assertIn("Varredura de eficiência", open(os.path.join(engine.reports_dir(), rep["id"],
                                                                  "relatorio.txt"), encoding="utf-8").read())
        self.assertEqual(saved["resultado"], "ok")


class Diagnostics(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        os.environ["PERFILCERTO_DATA"] = self.dir.name

    def tearDown(self):
        self.dir.cleanup()

    def test_demo_run_saves_capabilities_and_report(self):
        from perfilcerto import diagnostics, engine
        rep = diagnostics.run(lambda m: None, demo=True)
        self.assertEqual(len(rep["verificacoes"]), len(diagnostics.CHECKS))
        caps = diagnostics.load_capabilities()
        self.assertTrue(caps["otimizacao_gpu"])
        self.assertTrue(caps["temperatura_cpu"])   # na demo, a temperatura vem da ASUS
        self.assertTrue(caps["asus_modos"])
        listed = engine.list_reports()[0]
        self.assertEqual(listed["tipo"], "diagnostico")
        self.assertIn("Funções liberadas", engine.report_text(engine.load_report(listed["id"])))

    def test_export_txt(self):
        from perfilcerto import diagnostics, engine
        rep = diagnostics.run(lambda m: None, demo=True)
        path = engine.export_report_txt(rep["id"], demo=True)
        text = open(path, encoding="utf-8-sig").read()
        self.assertIn("Diagnóstico do PerfilCerto", text)
        self.assertIn("Informações do sistema", text)
        self.assertIn("Funções liberadas", text)
        self.assertTrue(os.path.basename(path).startswith("PerfilCerto_diagnostico_"))
        self.assertIsNone(engine.export_report_txt("../../x"))

    def test_capabilities_turn_off_dependent_features(self):
        from perfilcerto.diagnostics import AVISO, FALHA, OK, Check, capabilities
        names = ["Administrador", "Driver NVIDIA (NVML)", "Ajuste de offset", "Teste curto (CUDA)",
                 "Limite de clock", "Planos de energia"]
        checks = [Check("g", n, OK) for n in names]
        self.assertTrue(capabilities(checks)["otimizacao_gpu"])
        checks[2].estado = FALHA                    # offset não suportado
        caps = capabilities(checks)
        self.assertFalse(caps["otimizacao_gpu"])
        self.assertTrue(caps["perfis_cpu"])
        checks[5].estado = AVISO                    # perfis de CPU continuam com aviso
        self.assertTrue(capabilities(checks)["perfis_cpu"])

    def test_one_failing_check_does_not_stop_the_others(self):
        from perfilcerto import diagnostics
        original = diagnostics.CHECKS
        try:
            def boom(ctx):
                raise RuntimeError("quebrou")
            diagnostics.CHECKS = [("G", "A", boom, "x"), ("G", "B", lambda ctx: ("ok", "fine"), "y")]
            rep = diagnostics.run(lambda m: None)
            self.assertEqual([c["estado"] for c in rep["verificacoes"]], ["falha", "ok"])
        finally:
            diagnostics.CHECKS = original


class Tray(unittest.TestCase):
    def test_icon_and_menu(self):
        from perfilcerto.tray import make_icon_bytes, menu_items
        ico = make_icon_bytes()
        self.assertEqual(ico[:6], b"\x00\x00\x01\x00\x01\x00")
        items = menu_items("desempenho", True)
        checked = [t for i, t, f in items if f & 0x8]
        self.assertEqual(checked, ["Desempenho", "Perfis do PerfilCerto"])   # v0.5: fonte marcada
        self.assertTrue(all(f & 0x1 for i, t, f in menu_items(None, False) if 100 <= i < 103))


if __name__ == "__main__":
    unittest.main()
