"""Testes da v0.4.1 e v0.4.2: curva da CPU (EPP), Economia no ponto mais eficiente, modo Eco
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
    """v0.4.2: a curva da CPU usa a preferência de energia (EPP) do Windows."""

    def run_sweep(self, backend):
        from perfilcerto import cpu_sweep
        cpu_sweep.DemoCpuBackend.SPEED = 10_000
        events = []
        out = cpu_sweep.sweep(backend, True, lambda m: None, events.append, lambda: False)
        return out, events

    def test_picks_epp_and_restores(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        b = DemoCpuBackend()
        out, events = self.run_sweep(b)
        self.assertEqual(out["tipo"], "epp")
        self.assertIn(out["perfil"].get("epp"), (70, 85))
        best = next(p for p in out["pontos"] if p["limite"] == out["perfil"]["epp"])
        self.assertGreaterEqual(best["perf_pct"], 85)
        self.assertEqual(b.epp, 50)                              # plano volta à EPP de partida
        self.assertTrue(any(e["tipo"] == "ponto_cpu" for e in events))

    def test_no_change_when_epp_does_nothing(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out, _ = self.run_sweep(DemoCpuBackend(ignores_epp=True))
        self.assertEqual(out["perfil"], {})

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


class AsusModes(DataDir, unittest.TestCase):
    def test_no_power_limit_is_written(self):
        from perfilcerto import profiles
        profs = profiles.build_profiles(0, 0, 1500, 2700, {"cpu_freq_cap_mhz": 0})
        asus = FakeAsus()
        for name in ("equilibrado", "desempenho", "economia"):
            profiles.apply_profile(profs[name], None, asus, {"perfis_cpu": False})
        self.assertEqual(asus.calls, [("mode", 0), ("mode", 1), ("mode", 2)])
        self.assertFalse(any(c[0] == "pl" for c in asus.calls))

    def test_old_limit_is_cleared_once(self):
        from perfilcerto import profiles
        profiles.write_config_values(limite_cpu_aplicado=True)     # deixado pela v0.4.1
        prof = profiles.build_profiles(0, 0, 0, 0)["desempenho"]
        asus = FakeAsus()
        profiles.apply_profile(prof, None, asus, {"perfis_cpu": False})
        profiles.apply_profile(prof, None, asus, {"perfis_cpu": False})
        self.assertEqual(asus.calls, [("reset", 1), ("mode", 1)])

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
        self.assertIn(bal.epp, (70, 85))
        self.assertEqual(bal.cpu_pl1_w, 0)
        self.assertIn("Curva de eficiência da CPU", engine.report_text(engine.load_report(rep["id"])))


class ScoreFlags(unittest.TestCase):
    def test_text_marks_thermal_limit(self):
        from perfilcerto import benchmark
        d = {"versao": "0.4.1", "inicio": "x", "resultado": "ok", "mensagem": "",
             "resultados": [{"rotulo": "Desempenho", "total": 1000,
                             "bruto": {"cpu_multi_mips": 40, "limite_termico_cpu": True}, "notas": {}}]}
        self.assertIn("CPU no limite de temperatura", benchmark.text(d))



class Score3D(unittest.TestCase):
    def test_render_result_parsing(self):
        from perfilcerto import benchmark

        class N:
            def snapshot(self):
                from perfilcerto.nvml import GpuSnapshot
                return GpuSnapshot(70, 60.0, 2800, 6000, 99)
        res = {"renderer": "ANGLE (NVIDIA, NVIDIA GeForce RTX 5050 Laptop GPU Direct3D11)",
               "cena": {"fps": 71.2, "fps_min": 66.0}, "geometria": {"fps": 98.5, "fps_min": 90.1, "triangulos": 23592960}}
        out = benchmark._render(lambda s: res, N(), 1, lambda m: None)
        self.assertEqual(out["render_cena_fps"], 71.2)
        self.assertEqual(out["render_geo_fps"], 98.5)
        out = benchmark._render(lambda s: dict(res, renderer="ANGLE (Intel, UHD Graphics)"), N(), 1, lambda m: None)
        self.assertTrue(out["render_integrada"])
        self.assertNotIn("render_cena_fps", out)               # placa integrada: fora da nota
        self.assertIn("erro_3d", benchmark._render(lambda s: None, N(), 1, lambda m: None))

    def test_server_render_handshake(self):
        import threading
        from perfilcerto.server import Api
        api = Api.__new__(Api)
        api._render = None
        api._bench_cancel = threading.Event()
        ev = threading.Event()
        api._render = {"id": "abc", "event": ev, "result": None}
        self.assertTrue(api.render_continue("abc")["continuar"])
        self.assertFalse(api.render_continue("xyz")["continuar"])
        self.assertFalse(api.render_result({"id": "xyz"})["ok"])
        self.assertTrue(api.render_result({"id": "abc", "cena": {"fps": 1}})["ok"])
        self.assertTrue(ev.is_set())
        api._bench_cancel.set()
        self.assertFalse(api.render_continue("abc")["continuar"])


class NvmlRetry(unittest.TestCase):
    def test_unknown_error_is_retried_with_reopen(self):
        import perfilcerto.nvml as nv

        class Lib:
            def __init__(self, fails):
                self.fails, self.calls = fails, []

            def __getattr__(self, name):
                def f(*a):
                    self.calls.append(name)
                    if name == "nvmlDeviceSetClockOffsets" and self.fails:
                        self.fails -= 1
                        return 999
                    return 0
                return f
        n = nv.Nvml.__new__(nv.Nvml)
        n._dev = None
        n._lib = Lib(2)
        old = nv.time.sleep
        nv.time.sleep = lambda s: None
        try:
            n.set_offset(nv.NVML_CLOCK_GRAPHICS, 45)          # passa na 3ª tentativa
            self.assertEqual(n._lib.calls.count("nvmlInit_v2"), 2)
            n._lib = Lib(5)
            with self.assertRaises(nv.NvmlError):
                n.set_offset(nv.NVML_CLOCK_GRAPHICS, 45)
            n._lib = Lib(0)
            n._lib.__class__.__getattr__ = lambda self, name: (lambda *a: 3)   # sem suporte: não repete
            with self.assertRaises(nv.NvmlError):
                n.set_offset(nv.NVML_CLOCK_GRAPHICS, 45)
        finally:
            nv.time.sleep = old


class TurboCheck(unittest.TestCase):
    def test_flags_contained_turbo(self):
        from perfilcerto.benchmark import turbo_check
        r = lambda p, v: {"perfil": p, "bruto": {"cpu_single_mips": v}}   # noqa: E731
        self.assertIn("contido", turbo_check([r("economia", 4.59), r("desempenho", 5.64)]))   # TUF, 06/12 20:27
        self.assertIsNone(turbo_check([r("economia", 4.35), r("desempenho", 9.14)]))          # TUF, 06/12 18:08
        self.assertIsNone(turbo_check([r("desempenho", 9.14)]))


if __name__ == "__main__":
    unittest.main()
