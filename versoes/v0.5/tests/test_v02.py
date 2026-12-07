"""Testes da v0.2: cancelamento, eventos, relatório por execução e servidor."""

import json
import os
import sys
import tempfile
import time
import unittest
import urllib.error
import urllib.request

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))

from test_tuner import FakeGpu, make_tuner  # noqa: E402


class CancelAndEvents(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.cp = os.path.join(self.dir.name, "cp.json")

    def tearDown(self):
        self.dir.cleanup()

    def test_events_and_cancel(self):
        events = []
        gpu = FakeGpu(core_ok=120, mem_ok=300)
        tuner = make_tuner(gpu, self.cp)
        tuner.on_event = events.append
        tuner.should_stop = lambda: gpu.stress_calls >= 4
        res = tuner.run()
        self.assertEqual(res.status, "cancelado")
        self.assertEqual(gpu.applied[-1], (0, 0))
        tipos = [e["tipo"] for e in events]
        self.assertEqual(tipos[:2], ["teste", "passo"])
        # Continua de onde parou na próxima vez
        gpu2 = FakeGpu(core_ok=120, mem_ok=300)
        res2 = make_tuner(gpu2, self.cp).run()
        self.assertEqual(res2.status, "ok")
        self.assertEqual(res2.core_final, 90)
        self.assertNotIn((0, 0), gpu2.applied[:1])  # não repetiu o baseline


class EngineAndServer(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.dir = tempfile.TemporaryDirectory()
        os.environ["PERFILCERTO_DATA"] = cls.dir.name

    @classmethod
    def tearDownClass(cls):
        cls.dir.cleanup()

    def test_report_per_run(self):
        from perfilcerto import demo, engine
        from perfilcerto.sensors import FakeMonitor
        mon = FakeMonitor()
        demo.SPEEDUP = 2000
        rep = engine.optimize(True, lambda m: None, backend_factory=demo.backend_factory(mon), demo=True)
        self.assertEqual(rep["resultado"], "ok")
        folder = os.path.join(engine.reports_dir(), rep["id"])
        for name in ("relatorio.json", "relatorio.txt", "log.txt"):
            self.assertTrue(os.path.exists(os.path.join(folder, name)), name)
        self.assertEqual(engine.list_reports()[0]["id"], rep["id"])
        self.assertIsNone(engine.load_report("../../etc"))

    def test_server_requires_token(self):
        from perfilcerto.server import start_server
        api, server, url = start_server(demo=True)
        base = url.split("?")[0]
        token = url.split("t=")[1]
        try:
            with self.assertRaises(urllib.error.HTTPError) as ctx:
                urllib.request.urlopen(base + "api/estado")
            self.assertEqual(ctx.exception.code, 403)
            req = urllib.request.Request(base + "api/estado", headers={"X-Token": token})
            data = json.load(urllib.request.urlopen(req))
            self.assertTrue(data["demo"])
            self.assertGreater(len(data["sensores"]), 0)
            bad_host = urllib.request.Request(base + "api/estado",
                                              headers={"X-Token": token, "Host": "evil.example:80"})
            with self.assertRaises(urllib.error.HTTPError):
                urllib.request.urlopen(bad_host)
        finally:
            api.shutdown()
            server.shutdown()


if __name__ == "__main__":
    unittest.main()
