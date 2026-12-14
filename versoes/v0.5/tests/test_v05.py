"""Testes da v0.5: curva da CPU por modo da ASUS, perfil Manual, curvas de
ventoinha, perfis de fábrica e comparação na pontuação."""

import os
import sys
import unittest

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))
from tests.test_v041 import DataDir  # noqa: E402


def run_sweep(backend, gpu=None):
    from perfilcerto import cpu_sweep
    cpu_sweep.DemoCpuBackend.SPEED = 10_000
    return cpu_sweep.sweep(backend, True, lambda m: None, lambda e: None, lambda: False, gpu_check=gpu)


class ModeCurve(unittest.TestCase):
    def test_silent_wins_when_efficient(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        b = DemoCpuBackend(silent_factor=0.88)
        out = run_sweep(b, gpu=lambda m: 100.0 if m == 0 else 97.0)
        self.assertEqual(out["perfil"], {"asus_mode": 2})
        self.assertEqual([p["rotulo"] for p in out["pontos"]],
                         ["Equilibrado", "Silencioso", "Equilibrado (de novo)"])
        self.assertEqual(b.mode, 0)                       # termina no modo Equilibrado

    def test_drift_invalidates(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out = run_sweep(DemoCpuBackend(drift=0.05))       # notebook esquentando a cada medição
        self.assertEqual(out["perfil"], {})
        self.assertIn("diferiram", out["motivo"])

    def test_silent_too_slow(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out = run_sweep(DemoCpuBackend(silent_factor=0.6))
        self.assertEqual(out["perfil"], {})

    def test_threshold_80(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out = run_sweep(DemoCpuBackend(silent_factor=0.848), gpu=lambda m: 100.0)   # o caso real do TUF
        self.assertEqual(out["perfil"], {"asus_mode": 2})

    def test_gpu_drop_keeps_balanced(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out = run_sweep(DemoCpuBackend(), gpu=lambda m: 100.0 if m == 0 else 80.0)
        self.assertEqual(out["perfil"], {})
        self.assertIn("placa de vídeo", out["motivo"])

    def test_no_asus(self):
        from perfilcerto.cpu_sweep import DemoCpuBackend
        out = run_sweep(DemoCpuBackend(has_modes=False))
        self.assertEqual(out["perfil"], {})


class FanCurves(unittest.TestCase):
    FLOOR = [(30, 0), (40, 10), (50, 20), (60, 30), (70, 45), (80, 60), (90, 75), (100, 90)]

    def test_floor_and_monotonic(self):
        from perfilcerto import fans
        user = [(30, 0), (40, 0), (50, 0), (60, 50), (70, 40), (80, 40), (90, 100), (100, 100)]
        pts, notes = fans.validate(user, self.FLOOR)
        self.assertEqual(pts[1], (40, 10))               # levantado ao piso
        self.assertEqual(pts[4], (70, 50))               # não pode descer
        self.assertEqual(pts[5], (80, 60))
        self.assertTrue(notes)

    def test_rejects_bad_curves(self):
        from perfilcerto import fans
        with self.assertRaises(ValueError):
            fans.validate([(30, 0)] * 8, self.FLOOR)      # temperaturas repetidas
        with self.assertRaises(ValueError):
            fans.validate([(30, 0)] * 7, self.FLOOR)
        with self.assertRaises(ValueError):
            fans.validate([(10, 0), (40, 10), (50, 20), (60, 30), (70, 45), (80, 60), (90, 75), (100, 90)], None)

    def test_protocol(self):
        from perfilcerto import asus
        raw = bytes([30, 40, 50, 60, 70, 80, 90, 100, 0, 10, 20, 30, 45, 60, 75, 90])
        self.assertEqual(asus.decode_fan_curve(raw), self.FLOOR)
        self.assertEqual(asus.encode_fan_curve(self.FLOOR), raw)
        self.assertIsNone(asus.decode_fan_curve(bytes(16)))
        from perfilcerto import fans
        # curva real do TUF F16 (CPU, Equilibrado): 70 °C repetido quatro vezes
        tuf = asus.decode_fan_curve(bytes.fromhex("3C41454646464661050A0C10151B2464"))
        self.assertEqual(tuf, [(60, 5), (65, 10), (69, 12), (70, 16), (70, 21), (70, 27), (70, 36), (97, 100)])
        self.assertEqual(fans.validate(tuf, tuf)[0], tuf)
        self.assertGreater(fans.interpolate(tuf, 71), 36)
        self.assertEqual(asus.fan_mode_arg(1), 2)        # a BIOS troca Turbo e Silencioso na leitura
        self.assertEqual(asus.fan_mode_arg(2), 1)
        call = asus.build_call_bytes(asus.DEVS, asus.FAN_CURVE_CPU, raw)
        self.assertEqual(len(call), 8 + 4 + 16)


class FakeAsusFans:
    def __init__(self):
        self.calls = []
        base = [(30, 0), (40, 10), (50, 20), (60, 30), (70, 45), (80, 60), (90, 75), (100, 90)]
        self.factory = {m: [(t, min(100, v + 10 * (m == 1) - 0 * m)) for t, v in base] for m in (0, 1, 2)}

    def set_mode(self, m):
        self.calls.append(("mode", m))
        return True

    def reset_power_limits(self, m):
        return self.set_mode(m)

    def fan_curve(self, fan, mode):
        return self.factory[mode]

    def set_fan_curve(self, fan, pts):
        self.calls.append(("fan", fan, tuple(pts[0])))
        return True


class ManualProfile(DataDir, unittest.TestCase):
    def test_save_validates_limits(self):
        from perfilcerto import engine, profiles
        profiles.save_profiles(profiles.build_profiles(270, 400, 1526, 2746))
        asus = FakeAsusFans()
        prof, _ = engine.save_manual({"asus_mode": 2, "boost_mode": 4, "epp": 60, "core_offset": 150,
                                      "mem_offset": 200, "gpu_clock_cap_mhz": 2441}, asus)
        self.assertEqual((prof.asus_mode, prof.core_offset, prof.gpu_clock_cap_mhz), (2, 150, 2441))
        with self.assertRaises(ValueError):
            engine.save_manual({"core_offset": 300}, asus)       # acima do aprovado (+270)
        with self.assertRaises(ValueError):
            engine.save_manual({"epp": 120}, asus)
        user = [[30, 0], [40, 0], [50, 0], [60, 40], [70, 50], [80, 70], [90, 90], [100, 100]]
        prof, notes = engine.save_manual({"fan_cpu": user}, asus)
        self.assertEqual(prof.fan_cpu[1], [40, 10])              # piso do Silencioso
        self.assertTrue(notes)

    def test_fans_written_and_cleared(self):
        from perfilcerto import engine, profiles
        asus = FakeAsusFans()
        engine.save_manual({"asus_mode": 0, "fan_cpu": [[30, 20], [40, 30], [50, 40], [60, 50], [70, 60],
                                                        [80, 70], [90, 90], [100, 100]]}, asus)
        prof = profiles.load_manual()
        profiles.apply_profile(prof, None, asus, {"perfis_cpu": False}, skip_gpu=True)
        self.assertIn(("fan", "cpu", (30, 20)), asus.calls)
        self.assertTrue(profiles.read_config()["curva_ventoinha_aplicada"])
        asus.calls.clear()
        other = profiles.build_profiles(0, 0, 0, 0)["desempenho"]
        profiles.apply_profile(other, None, asus, {"perfis_cpu": False}, skip_gpu=True)
        self.assertEqual(asus.calls[0], ("mode", 1))
        self.assertIn(("fan", "cpu", (30, 10)), asus.calls)      # curva de fábrica do Turbo de volta
        self.assertFalse(profiles.read_config()["curva_ventoinha_aplicada"])


class Sources(DataDir, unittest.TestCase):
    def test_factory_profile(self):
        from perfilcerto import engine, profiles, windows
        profiles.save_profiles(profiles.build_profiles(270, 400, 1526, 2746))
        self.assertEqual(engine.resolve_profile("economia").core_offset, 270)
        profiles.set_source("fabrica")
        f = engine.resolve_profile("economia")
        self.assertEqual((f.core_offset, f.gpu_clock_cap_mhz, f.asus_mode), (0, 0, 2))
        self.assertEqual(f.scheme_guid, windows.BALANCED_SCHEME)

    def test_score_compare_factory_demo(self):
        from perfilcerto import benchmark, profiles
        profiles.save_profiles(profiles.build_profiles(270, 400, 1526, 2746), {"perfil_ativo": "equilibrado"})
        rep = benchmark.run(True, lambda m: None, demo=True, compare_factory=True)
        self.assertEqual(len(rep["resultados"]), 6)
        self.assertEqual(rep["resultados"][0]["rotulo"], "Economia (fábrica)")
        self.assertEqual(profiles.source(), "perfilcerto")      # fonte original de volta

    def test_tray_menu(self):
        from perfilcerto.tray import menu_items
        items = menu_items("manual", False, True, "fabrica")
        names = {t: f for i, t, f in items}
        self.assertFalse(names["Economia"] & 0x1)              # fábrica: usável sem otimização
        self.assertTrue(names["Manual"] & 0x8)
        self.assertTrue(names["Perfis de fábrica (ASUS)"] & 0x8)


class Frozen(unittest.TestCase):
    def test_startup_command(self):
        from perfilcerto import engine
        old = getattr(sys, "frozen", None)
        try:
            sys.frozen = True
            self.assertTrue(engine.startup_command().endswith('" --bandeja'))
            self.assertIn(sys.executable, engine.startup_command())
        finally:
            if old is None:
                del sys.frozen
            else:
                sys.frozen = old


if __name__ == "__main__":
    unittest.main()


class V051(DataDir, unittest.TestCase):
    def test_conflicting_apps(self):
        from perfilcerto import windows
        old = windows.running_process_names
        windows.running_process_names = lambda: {"ghelper.exe", "explorer.exe", "msiafterburner.exe"}
        try:
            self.assertEqual(windows.conflicting_apps(), ["G-Helper", "MSI Afterburner"])
        finally:
            windows.running_process_names = old

    def test_service_state_parsing(self):
        from perfilcerto import windows

        class R:
            stdout = "NOME_DO_SERVIÇO: NVDisplay.ContainerLocalSystem\n        ESTADO             : 4  RUNNING\n"
        old = windows.subprocess.run
        windows.subprocess.run = lambda *a, **k: R()
        try:
            self.assertEqual(windows._service_state("x"), "RUNNING")
        finally:
            windows.subprocess.run = old

    def test_switch_runs_in_background_one_at_a_time(self):
        import threading
        import time
        from perfilcerto import engine, profiles
        from perfilcerto.server import Api
        profiles.save_profiles(profiles.build_profiles(270, 400, 1526, 2746))
        api = Api(demo=False) if False else Api.__new__(Api)
        api.demo, api.asus, api.gpu, api.tray = False, None, None, None
        api.job = type("J", (), {"running": False, "log": staticmethod(lambda m: None)})()
        api._apply_lock, api.troca, api._eco_cache = threading.Lock(), None, None
        gate = threading.Event()
        old = engine.apply_named
        engine.apply_named = lambda *a, **k: (gate.wait(5), ["ok"])[1]
        try:
            r = api.perfil_async("equilibrado")
            self.assertEqual(r, {"ok": True, "aplicando": "equilibrado"})
            self.assertEqual(api.troca["estado"], "aplicando")
            self.assertIn("erro", api.perfil_async("desempenho"))     # já trocando
            gate.set()
            for _ in range(50):
                if api.troca["estado"] == "ok":
                    break
                time.sleep(0.05)
            self.assertEqual((api.troca["estado"], api.troca["avisos"]), ("ok", ["ok"]))
        finally:
            engine.apply_named = old

    def test_timed_logs(self):
        from perfilcerto import logbook, profiles
        logbook.setup(profiles.data_dir())
        import time as _t
        with logbook.timed("Etapa de teste"):
            _t.sleep(0.06)
        for h in logbook.log.handlers:
            h.flush()
        with open(os.path.join(profiles.data_dir(), "perfilcerto.log"), encoding="utf-8") as fh:
            self.assertIn("Etapa de teste", fh.read())
        for h in list(logbook.log.handlers):
            logbook.log.removeHandler(h)
            h.close()
