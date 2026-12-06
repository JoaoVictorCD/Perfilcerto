"""Testes da v0.4.1: curva da CPU, Economia no ponto mais eficiente, modo Eco
da GPU, aviso de perfis antigos e marcações da pontuação."""

import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))


class DataDir:
    """Pasta de dados temporária para cada teste."""

    def setUp(self):
        self._dir = tempfile.TemporaryDirectory()
        self._old = os.environ.get("PERFILCERTO_DATA")
        os.environ["PERFILCERTO_DATA"] = self._dir.name

    def tearDown(self):
        if self._old is None:
            os.environ.pop("PERFILCERTO_DATA", None)
        else:
            os.environ["PERFILCERTO_DATA"] = self._old
        self._dir.cleanup()


class CpuChoose(unittest.TestCase):
    def test_best_efficiency_above_85(self):
        from perfilcerto.cpu_sweep import choose
        pts = [{"limite": 0, "rate": 58.0, "watts": 88.0},
               {"limite": 70, "rate": 54.0, "watts": 70.0},
               {"limite": 57, "rate": 50.0, "watts": 57.0},
               {"limite": 44, "rate": 44.0, "watts": 44.0}]    # mais eficiente, mas só 76%
        best = choose(pts)
        self.assertEqual(best["limite"], 57)

    def test_no_limit_when_nothing_helps(self):
        from perfilcerto.cpu_sweep import choose
        pts = [{"limite": 0, "rate": 50.0, "watts": 50.0}, {"limite": 40, "rate": 38.0, "watts": 40.0}]
        self.assertEqual(choose(pts)["limite"], 0)


class CpuSweep(unittest.TestCase):
    def run_sweep(self, backend):
        from perfilcerto import cpu_sweep
        cpu_sweep.DemoCpuBackend.SPEED = 10_000
        events = []
        out = cpu_sweep.sweep(backend, True, lambda m: None, events.append, lambda: False)
        return out, events

    def test_power_limit_with_asus(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        b = DemoCpuBackend()
        out, events = self.run_sweep(b)
        self.assertEqual(out["tipo"], "potencia")
        prof = out["perfil"]
        ref = out["pontos"][0]["watts"]
        self.assertLess(prof["cpu_pl1_w"], ref)
        self.assertGreaterEqual(prof["cpu_pl2_w"], prof["cpu_pl1_w"])
        self.assertLessEqual(prof["cpu_pl2_w"], ref)            # nunca acima do medido de fábrica
        self.assertEqual(b.power, 0)                             # limites de fábrica restaurados
        self.assertTrue(any(e["tipo"] == "ponto_cpu" for e in events))

    def test_falls_back_to_clock_when_bios_ignores_power(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        b = DemoCpuBackend(ignores_power=True)
        out, _ = self.run_sweep(b)
        self.assertEqual(out["tipo"], "clock")
        self.assertIn("cpu_freq_cap_mhz", out["perfil"])
        self.assertEqual((b.power, b.freq), (0, 0))

    def test_clock_when_not_asus(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out, _ = self.run_sweep(DemoCpuBackend(power_supported=False))
        self.assertEqual(out["tipo"], "clock")

    def test_no_power_meter(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        b = DemoCpuBackend()
        b.can_measure = False
        out, _ = self.run_sweep(b)
        self.assertEqual(out["perfil"], {})


class FakeAsus:
    def __init__(self, eco=0, mux=1, display=0, xg=0):
        self.calls = []
        self.eco = eco
        self.mux, self.display, self.xg = mux, display, xg

    def set_mode(self, m):
        self.calls.append(("mode", m))
        return True

    def reset_power_limits(self, m):
        self.calls.append(("reset", m))
        return True

    def set_power_limits(self, a, b):
        self.calls.append(("pl", a, b))
        return True

    def eco_state(self):
        return self.eco

    def mux_ultimate(self):
        return self.mux == 0

    def xg_connected(self):
        return self.xg == 1

    def external_display(self):
        return self.display == 1

    def set_eco(self, on):
        self.calls.append(("eco", on))
        self.eco = 1 if on else 0
        return True


class FakeNvml:
    def __init__(self, pids=()):
        self.pids = list(pids)
        self.closed = False

    def running_pids(self):
        return self.pids

    def utilization(self):
        return 0

    def close(self):
        self.closed = True

    def set_offset(self, *a):
        pass

    def lock_max_clock(self, *a):
        pass

    def reset_locked_clock(self):
        pass


class AsusPowerProfile(DataDir, unittest.TestCase):
    def test_balanced_writes_limit_and_next_profile_clears_it(self):
        from perfilcerto import profiles
        profs = profiles.build_profiles(0, 0, 1500, 2700, {"cpu_pl1_w": 57, "cpu_pl2_w": 74})
        asus = FakeAsus()
        profiles.apply_profile(profs["equilibrado"], None, asus, {"perfis_cpu": False})
        self.assertEqual(asus.calls, [("mode", 0), ("pl", 57, 74)])
        self.assertTrue(profiles.read_config()["limite_cpu_aplicado"])
        asus.calls.clear()
        profiles.apply_profile(profs["desempenho"], None, asus, {"perfis_cpu": False})
        self.assertEqual(asus.calls, [("reset", 1)])           # passa por outro modo: BIOS recarrega
        self.assertFalse(profiles.read_config()["limite_cpu_aplicado"])
        asus.calls.clear()
        profiles.apply_profile(profs["economia"], None, asus, {"perfis_cpu": False})
        self.assertEqual(asus.calls, [("mode", 2)])

    def test_external_display_rule(self):
        from perfilcerto.asus import external_display_from_status
        self.assertFalse(external_display_from_status(-1))
        self.assertFalse(external_display_from_status(0x00))
        self.assertTrue(external_display_from_status(0x11))
        self.assertFalse(external_display_from_status(0x10))


class Eco(DataDir, unittest.TestCase):
    def setUp(self):
        super().setUp()
        from perfilcerto import windows
        self._saved = (windows.stop_nv_services, windows.restart_nv_services, windows.process_name)
        windows.stop_nv_services = lambda: None
        windows.restart_nv_services = lambda: None
        windows.process_name = lambda pid: f"app{pid}.exe"
        import perfilcerto.gpu_eco as ge
        self._sleep = ge.time.sleep
        ge.time.sleep = lambda s: None

    def tearDown(self):
        from perfilcerto import windows
        windows.stop_nv_services, windows.restart_nv_services, windows.process_name = self._saved
        import perfilcerto.gpu_eco as ge
        ge.time.sleep = self._sleep
        super().tearDown()

    def test_checks(self):
        from perfilcerto import gpu_eco
        self.assertFalse(gpu_eco.can_enable(None, None)[0])
        self.assertFalse(gpu_eco.can_enable(FakeAsus(eco=-1), None)[0])
        ok, why = gpu_eco.can_enable(FakeAsus(mux=0), None)
        self.assertFalse(ok)
        self.assertIn("Ultimate", why)
        ok, why = gpu_eco.can_enable(FakeAsus(display=1), None)
        self.assertFalse(ok)
        ok, why = gpu_eco.can_enable(FakeAsus(), FakeNvml([os.getpid(), 4242]))
        self.assertFalse(ok)
        self.assertIn("app4242.exe", why)                        # o próprio programa não conta
        self.assertTrue(gpu_eco.can_enable(FakeAsus(), FakeNvml([os.getpid()]))[0])

    def test_apply_named_switches_gpu_off_and_on(self):
        from perfilcerto import engine, gpu_eco, profiles
        profiles.save_profiles(profiles.build_profiles(90, 100, 1500, 2700), {"perfil_ativo": "equilibrado"})
        profiles.write_config_values(eco_gpu_economia=True)
        asus = FakeAsus()
        nv = FakeNvml()
        opened = []
        holder = gpu_eco.GpuHolder(nv, opener=lambda: opened.append(1) or FakeNvml())
        engine.apply_named("economia", asus=asus, gpu=holder, log=lambda m: None)
        self.assertEqual(asus.eco, 1)
        self.assertTrue(nv.closed)
        self.assertIsNone(holder.get())                           # desligada: não tenta reabrir
        engine.apply_named("desempenho", asus=asus, gpu=holder, log=lambda m: None)
        self.assertEqual(asus.eco, 0)
        self.assertIsNotNone(holder.nvml)
        self.assertEqual(engine.active_profile(), "desempenho")

    def test_score_keeps_gpu_on(self):
        from perfilcerto import engine, gpu_eco, profiles
        profiles.save_profiles(profiles.build_profiles(90, 100, 1500, 2700), {"perfil_ativo": "equilibrado"})
        profiles.write_config_values(eco_gpu_economia=True)
        asus = FakeAsus()
        holder = gpu_eco.GpuHolder(FakeNvml(), opener=FakeNvml)
        engine.apply_named("economia", asus=asus, gpu=holder, log=lambda m: None, allow_eco=False)
        self.assertEqual(asus.eco, 0)

    def test_gpu_in_use_stays_on(self):
        from perfilcerto import engine, gpu_eco, profiles
        profiles.save_profiles(profiles.build_profiles(90, 100, 1500, 2700), {"perfil_ativo": "equilibrado"})
        profiles.write_config_values(eco_gpu_economia=True)
        asus = FakeAsus()
        holder = gpu_eco.GpuHolder(FakeNvml([999]), opener=FakeNvml)
        warn = engine.apply_named("economia", asus=asus, gpu=holder, log=lambda m: None)
        self.assertEqual(asus.eco, 0)
        self.assertTrue(any("app999.exe" in w for w in warn))


class Outdated(DataDir, unittest.TestCase):
    def test_old_profiles_flagged(self):
        from perfilcerto import profiles
        old = {"profiles": {"economia": {"name": "economia", "boost_mode": 0}}, "perfil_ativo": "economia"}
        with open(profiles.config_path(), "w", encoding="utf-8") as fh:
            json.dump(old, fh)
        self.assertIn("versão antiga", profiles.outdated())
        profiles.save_profiles(profiles.build_profiles(0, 0, 0, 0))
        self.assertIsNone(profiles.outdated())


class DemoOptimize(DataDir, unittest.TestCase):
    def test_demo_run_has_cpu_curve(self):
        from perfilcerto import cpu_sweep, engine, profiles
        from perfilcerto.demo import backend_factory
        from perfilcerto.sensors import FakeMonitor
        import perfilcerto.demo as demo
        cpu_sweep.DemoCpuBackend.SPEED = 10_000
        demo.SPEEDUP = 10_000
        rep = engine.optimize(True, lambda m: None, backend_factory=backend_factory(FakeMonitor()), demo=True)
        self.assertTrue(rep["eficiencia_cpu"]["pontos"])
        bal = profiles.load_profiles()["equilibrado"]
        self.assertTrue(bal.cpu_pl1_w)
        self.assertIn("Curva de eficiência da CPU", engine.report_text(engine.load_report(rep["id"])))


class ScoreFlags(unittest.TestCase):
    def test_text_marks_thermal_limit(self):
        from perfilcerto import benchmark
        d = {"versao": "0.4.1", "inicio": "x", "resultado": "ok", "mensagem": "",
             "resultados": [{"rotulo": "Desempenho", "total": 1000,
                             "bruto": {"cpu_multi_mips": 40, "limite_termico_cpu": True}, "notas": {}}]}
        self.assertIn("CPU no limite de temperatura", benchmark.text(d))


if __name__ == "__main__":
    unittest.main()
