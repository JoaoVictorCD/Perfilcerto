"""Interface gráfica: um servidor local + uma janela do Edge em modo aplicativo.

Por que assim: não precisa instalar nada (o Python já traz um servidor HTTP e o
Windows já traz o Edge), a janela fica leve e a interface é um único arquivo
HTML em perfilcerto/ui/index.html, fácil de estudar e de mudar.

Segurança: o programa roda como administrador, então o servidor
  - só escuta em 127.0.0.1 (nenhum outro computador alcança);
  - exige um código secreto aleatório (token) em toda chamada da API,
    para que nenhum site aberto no navegador consiga mandar comandos;
  - confere o cabeçalho Host, contra ataques de "DNS rebinding".
"""

from __future__ import annotations

import json
import os
import secrets
import shutil
import subprocess
import sys
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

from . import __version__, benchmark, diagnostics, engine, profiles, sysinfo
from .safety import LIMITS

UI_FILE = os.path.join(os.path.dirname(__file__), "ui", "index.html")
RENDER_FILE = os.path.join(os.path.dirname(__file__), "ui", "render.html")

# Faixas da barra de progresso por fase (início, fim) em %
PHASES = {"baseline": (0, 4), "core": (4, 40), "mem": (40, 66), "confirm": (66, 75),
          "eficiencia": (75, 89), "cpu": (89, 100)}
PHASE_NAMES = {"baseline": "Teste de fábrica", "core": "Núcleo da GPU", "mem": "Memória da GPU",
               "confirm": "Confirmação", "eficiencia": "Eficiência da GPU", "cpu": "Curva e validação da CPU"}


class Job:
    """Estado da otimização que roda em segundo plano."""

    def __init__(self):
        self.lock = threading.Lock()
        self.thread: threading.Thread | None = None
        self.cancel = threading.Event()
        self.reset()

    def reset(self) -> None:
        self.state = {
            "estado": "parado", "fase": None, "fase_nome": None, "progresso": 0,
            "teste": None, "passos": [], "eficiencia": [], "eficiencia_cpu": [], "log": [], "inicio": None, "fim": None,
            "relatorio": None, "mensagem": None,
        }

    def log(self, msg: str) -> None:
        with self.lock:
            self.state["log"].append(f"{time.strftime('%H:%M:%S')}  {msg}")
            del self.state["log"][:-400]

    def event(self, e: dict) -> None:
        with self.lock:
            st = self.state
            if e["tipo"] == "teste":
                st["fase"], st["fase_nome"] = e["fase"], PHASE_NAMES.get(e["fase"])
                st["teste"] = {"core": e.get("core"), "mem": e.get("mem"), "segundos": e["segundos"],
                               "inicio": time.time(), "cap": e.get("cap"), "limite": e.get("limite"),
                               "medida": e.get("medida")}
                lo, hi = PHASES.get(e["fase"], (0, 100))
                frac = 0.0
                if e["fase"] == "eficiencia":
                    frac = e["indice"] / e["total"]
                elif e["fase"] == "core":
                    frac = e["core"] / LIMITS.core_offset_cap_mhz
                elif e["fase"] == "mem":
                    frac = e["mem"] / LIMITS.mem_offset_cap_mhz
                elif e["fase"] == "cpu":
                    frac = len(st["eficiencia_cpu"]) / 6
                st["progresso"] = max(st["progresso"], int(lo + (hi - lo) * min(frac, 1.0)))
            elif e["tipo"] == "passo":
                st["passos"].append({k: e[k] for k in ("fase", "core", "mem", "ok", "reason",
                                                       "bandwidth_gbps", "max_gpu_temp")})
                st["teste"] = None
            elif e["tipo"] == "ponto":
                st["eficiencia"].append({k: v for k, v in e.items() if k != "tipo"})
                st["teste"] = None
            elif e["tipo"] == "ponto_cpu":
                st["eficiencia_cpu"].append({k: v for k, v in e.items() if k != "tipo"})
                st["teste"] = None
            elif e["tipo"] == "fase":
                st["fase"], st["fase_nome"] = e["fase"], PHASE_NAMES.get(e["fase"])
                st["progresso"] = max(st["progresso"], PHASES[e["fase"]][0])
                st["teste"] = None

    def snapshot(self) -> dict:
        with self.lock:
            return json.loads(json.dumps(self.state))

    @property
    def running(self) -> bool:
        return self.thread is not None and self.thread.is_alive()


class Api:
    def __init__(self, demo: bool):
        self.demo = demo
        self.job = Job()
        from . import gpu_eco
        self.gpu = None          # GpuHolder: a conexão com a NVML, que some no modo Eco
        self.asus = None
        self.last_seen: float | None = None
        self._eco_cache: tuple[float, dict] | None = None
        if demo:
            from .sensors import FakeMonitor
            self.monitor = FakeMonitor()
            self._demo_eco = False
        else:
            from .asus import open_asus
            from .sensors import Monitor
            self.asus = open_asus()
            eco_on = gpu_eco.is_on(self.asus)
            nvml = None if eco_on else engine.open_nvml(lambda m: None)
            # Só lê os sensores com a janela aberta (pedidos nos últimos 15 s):
            # na bandeja, a GPU pode dormir e economizar bateria.
            self.monitor = Monitor(nvml, asus=self.asus,
                                   active=lambda: self.last_seen is not None and time.monotonic() - self.last_seen < 15)
            self.gpu = gpu_eco.GpuHolder(nvml, opener=lambda: engine.open_nvml(lambda m: None),
                                         on_change=lambda n: setattr(self.monitor, "nvml", n))
            self.gpu.parked = eco_on
        self.monitor.start()
        self._sysinfo = None
        self.last_seen: float | None = None   # último pedido da janela (monotonic)
        self.diag = {"estado": "parado", "verificacoes": [], "mensagem": None, "relatorio": None}
        last = next((r for r in engine.list_reports() if r.get("tipo") == "diagnostico"), None)
        if last:  # mostra o último diagnóstico ao abrir o programa
            rep = engine.load_report(last["id"]) or {}
            self.diag.update(estado="concluido", verificacoes=rep.get("verificacoes", []),
                             mensagem=rep.get("mensagem"), relatorio=last["id"])
        self._diag_thread: threading.Thread | None = None
        self.bench = {"estado": "parado", "etapa": None, "resultados": [], "mensagem": None, "relatorio": None,
                      "historico": self._bench_history()}
        self._bench_thread: threading.Thread | None = None
        self._bench_cancel = threading.Event()
        self.close_at: float | None = None     # quando a janela avisou que fechou
        self.tray = None
        self.open_window = lambda: None
        self.url: str | None = None           # endereço da janela (com o token)
        self._apply_lock = threading.Lock()
        self.troca: dict | None = None        # última troca de perfil (para a janela acompanhar)
        self._conflicts: tuple[float, list] = (0.0, [])
        self._render: dict | None = None      # teste 3D em andamento

    @property
    def nvml(self):
        return self.gpu.get() if self.gpu is not None else None

    def eco(self) -> dict:
        """Estado do modo Eco (placa dedicada desligada no Economia)."""
        from . import gpu_eco
        now = time.monotonic()
        if self._eco_cache and now - self._eco_cache[0] < 3:
            return self._eco_cache[1]
        if self.demo:
            info = {"suportado": True, "motivo": "Modo demonstração.", "ativo": self._demo_eco and
                    engine.active_profile() == "economia"}
        else:
            ok, why = gpu_eco.supported(self.asus)
            info = {"suportado": ok, "motivo": why, "ativo": gpu_eco.is_on(self.asus)}
        info["ligado_no_economia"] = profiles.eco_gpu_enabled()
        self._eco_cache = (now, info)
        return info

    def set_eco(self, ativar: bool) -> dict:
        if self.job.running or self.busy():
            return {"erro": self.busy() or "Espere a otimização terminar."}
        profiles.write_config_values(eco_gpu_economia=bool(ativar))
        self._eco_cache = None
        if self.demo:
            self._demo_eco = bool(ativar)
            return {"ok": True, "avisos": ["Modo demonstração: nada foi alterado no PC."]}
        avisos: list[str] = []
        if engine.active_profile() == "economia":     # aplica agora
            avisos = engine.apply_named("economia", asus=self.asus, gpu=self.gpu, log=self.job.log)
        self._eco_cache = None
        return {"ok": True, "avisos": avisos}

    # -- leitura -------------------------------------------------------
    def estado(self) -> dict:
        profs = profiles.load_profiles() or {}
        if self.gpu is not None:
            self.gpu.get()      # reabre a NVML se a placa voltou
        manual = profiles.load_manual()
        return {
            "troca": self.troca,
            "conflitos": self.conflicts(),
            "fonte": profiles.source(),
            "manual": vars(manual) if manual else None,
            "eco": self.eco(),
            "perfis_desatualizados": profiles.outdated(),
            "versao": __version__, "demo": self.demo,
            "sensores": self.monitor.snapshot(),
            "cpu_temp_confiavel": getattr(self.monitor, "cpu_temp_reliable", True),
            "job": self.job.snapshot(),
            "perfil_ativo": engine.active_profile(),
            "perfis": {k: vars(v) for k, v in profs.items()},
            "diagnostico": json.loads(json.dumps(self.diag)),
            "pontuacao": json.loads(json.dumps(self.bench)),
            "capacidades": diagnostics.load_capabilities(),
        }

    def busy(self) -> str | None:
        if self.job.running:
            return "Espere a otimização terminar."
        for th, what in ((self._diag_thread, "o diagnóstico"), (self._bench_thread, "a pontuação")):
            if th is not None and th.is_alive():
                return f"Espere {what} terminar."
        return None

    @staticmethod
    def _bench_history() -> list[dict]:
        hist = []
        for r in engine.list_reports():
            if r.get("tipo") != "pontuacao":
                continue
            rep = engine.load_report(r["id"]) or {}
            for res in rep.get("resultados", []):
                hist.append({"id": r["id"], "inicio": r["inicio"], "rotulo": res["rotulo"], "total": res["total"]})
        return hist[:30]

    def pontuar(self, todos: bool, fabrica: bool = False) -> dict:
        why = self.busy()
        if why:
            return {"erro": why}
        self._bench_cancel.clear()
        self.bench.update(estado="rodando", etapa=None, resultados=[], mensagem=None, relatorio=None)

        def on_event(e):
            if e["tipo"] == "etapa":
                self.bench["etapa"] = {"perfil": e["perfil"], "rotulo": e.get("rotulo"), "indice": e["indice"],
                                       "total": e["total"], "inicio": time.time()}
            elif e["tipo"] == "resultado":
                self.bench["resultados"].append({k: v for k, v in e.items() if k != "tipo"})

        def work():
            try:
                rep = benchmark.run(todos, self.job.log, on_event, self._bench_cancel.is_set, demo=self.demo,
                                    gpu=self.gpu, render=None if self.demo else self.render_test,
                                    compare_factory=fabrica)
                self.bench.update(estado="concluido" if rep.get("resultado") == "ok" else rep.get("resultado"),
                                  mensagem=rep.get("mensagem"), relatorio=rep.get("id"))
            except Exception as exc:
                self.bench.update(estado="erro", mensagem=str(exc))
            finally:
                self.bench.update(etapa=None, historico=self._bench_history())

        self._bench_thread = threading.Thread(target=work, daemon=True)
        self._bench_thread.start()
        return {"ok": True}

    def diagnosticar(self) -> dict:
        why = self.busy()
        if why:
            return {"erro": why}
        self.diag = {"estado": "rodando", "verificacoes": [], "mensagem": None, "relatorio": None}

        def work():
            from . import gpu_eco
            eco_was = not self.demo and gpu_eco.is_on(self.asus)
            try:
                if eco_was:   # o diagnóstico confere a placa dedicada: religa durante o teste
                    gpu_eco.disable(self.asus, self.gpu, self.job.log)
                rep = diagnostics.run(lambda m: None, self.diag["verificacoes"].append, demo=self.demo)
                self.diag.update(estado="concluido", mensagem=rep.get("mensagem"), relatorio=rep.get("id"))
            except Exception as exc:
                self.diag.update(estado="erro", mensagem=str(exc))
            finally:
                if eco_was and engine.active_profile() == "economia":
                    engine.apply_named("economia", asus=self.asus, gpu=self.gpu, log=self.job.log)
                self._eco_cache = None

        self._diag_thread = threading.Thread(target=work, daemon=True)
        self._diag_thread.start()
        return {"ok": True}

    def sistema(self) -> dict:
        if self._sysinfo is None:
            self._sysinfo = sysinfo.demo() if self.demo else sysinfo.collect(self.nvml)
        startup = False
        if not self.demo:
            from . import windows
            startup = windows.startup_installed()
        return {"grupos": self._sysinfo, "inicializacao": startup}

    # -- ações ---------------------------------------------------------
    def otimizar(self, rapido: bool) -> dict:
        if self.job.running:
            return {"erro": "Já existe uma otimização em andamento."}
        why = self.busy()
        if why:
            return {"erro": why}
        self.job.reset()
        self.job.cancel.clear()
        self.job.state.update(estado="rodando", inicio=time.time(), fase_nome="Preparando")

        def work():
            factory = None
            if self.demo:
                from .demo import backend_factory
                factory = backend_factory(self.monitor)
            try:
                if not self.demo:
                    from . import gpu_eco
                    if gpu_eco.is_on(self.asus):    # a otimização precisa da placa dedicada
                        gpu_eco.disable(self.asus, self.gpu, self.job.log)
                        self._eco_cache = None
                rep = engine.optimize(rapido, self.job.log, self.job.event,
                                      self.job.cancel.is_set, backend_factory=factory,
                                      demo=self.demo)
                final = "cancelado" if rep.get("resultado") == "cancelado" else "concluido"
                self.job.state.update(estado=final, mensagem=rep.get("mensagem"),
                                      relatorio=rep.get("id"))
                self.job.state["teste"] = None
                if final == "concluido":
                    self.job.state.update(progresso=100, fase_nome="Finalizada")
            except Exception as exc:
                self.job.state.update(estado="erro", mensagem=str(exc))
            finally:
                self.job.state["fim"] = time.time()

        self.job.thread = threading.Thread(target=work, daemon=True)
        self.job.thread.start()
        return {"ok": True}

    def cancelar(self) -> dict:
        self.job.cancel.set()
        self.job.log("Cancelamento pedido: terminando o passo atual com segurança...")
        return {"ok": True}

    def perfil(self, nome: str) -> dict:
        if nome not in (*profiles.PROFILE_NAMES, profiles.MANUAL):
            return {"erro": "Perfil desconhecido."}
        if self.job.running:
            return {"erro": "Espere a otimização terminar."}
        if self.demo:
            data = _read_config()
            data["perfil_ativo"] = nome
            _write_config(data)
            self._eco_cache = None
            avisos = ["Modo demonstração: nada foi alterado no PC."]
            self.troca = {"id": self.troca["id"] + 1 if self.troca else 1, "perfil": nome, "inicio": time.time(),
                          "estado": "ok", "avisos": avisos, "segundos": 0.0}
            return {"ok": True, "avisos": avisos}
        from .logbook import log, timed
        with self._apply_lock:              # uma troca de cada vez (janela e bandeja)
            self.troca = {"id": self.troca["id"] + 1 if self.troca else 1, "perfil": nome,
                          "inicio": time.time(), "estado": "aplicando", "avisos": [], "segundos": None}
            log.info(f"Trocando para {nome} (fonte {profiles.source()})")
            t0 = time.monotonic()
            try:
                with timed(f"Troca para {nome}"):
                    avisos = engine.apply_named(nome, asus=self.asus, gpu=self.gpu, log=self.job.log)
            except Exception as exc:
                avisos = [f"Erro ao aplicar o perfil: {exc}"]
            self.troca.update(estado="ok", avisos=avisos, segundos=round(time.monotonic() - t0, 1))
            for a in avisos:
                log.info(f"  aviso: {a}")
        self._eco_cache = None
        if self.tray is not None:
            self.tray.refresh()
        return {"ok": True, "avisos": avisos}

    def perfil_async(self, nome: str) -> dict:
        """Para a janela: a troca roda em segundo plano e a tela acompanha pelo estado."""
        if nome not in (*profiles.PROFILE_NAMES, profiles.MANUAL):
            return {"erro": "Perfil desconhecido."}
        if self.job.running:
            return {"erro": "Espere a otimização terminar."}
        if self._apply_lock.locked():
            return {"erro": "Já estou trocando de perfil. Espere terminar."}
        if self.demo:
            return self.perfil(nome)
        threading.Thread(target=self.perfil, args=(nome,), name="troca-de-perfil", daemon=True).start()
        time.sleep(0.05)
        return {"ok": True, "aplicando": nome}

    def conflicts(self) -> list[str]:
        """Outros programas que trocam o modo da ASUS ou os ajustes da GPU (lido a cada 10 s)."""
        now = time.monotonic()
        if self.demo or now - self._conflicts[0] < 10:
            return self._conflicts[1]
        found = windows.conflicting_apps() if sys.platform == "win32" else []
        self._conflicts = (now, found)
        return found

    # -- fonte dos perfis e perfil Manual (v0.5) ------------------------
    def fonte(self, valor: str) -> dict:
        if valor not in profiles.SOURCES:
            return {"erro": "Fonte desconhecida."}
        if self.job.running or self.busy():
            return {"erro": self.busy() or "Espere a otimização terminar."}
        if self._apply_lock.locked():
            return {"erro": "Já estou trocando de perfil. Espere terminar."}
        profiles.set_source(valor)
        ativo = engine.active_profile()
        if ativo and ativo != profiles.MANUAL:
            return self.perfil_async(ativo)    # reaplica o perfil ativo na nova fonte
        if self.tray is not None:
            self.tray.refresh()
        return {"ok": True, "avisos": []}

    def manual_info(self) -> dict:
        prof = profiles.load_manual() or profiles.default_manual()
        lim = engine.manual_limits(None if self.demo else self.asus, self.nvml)
        if self.demo and not lim["curvas_fabrica"]:
            lim.update(_demo_fan_limits())
        return {"perfil": vars(prof), "limites": lim, "salvo": profiles.load_manual() is not None}

    def manual_save(self, form: dict) -> dict:
        if self.job.running or self.busy():
            return {"erro": self.busy() or "Espere a otimização terminar."}
        if self.demo and not profiles.read_config().get("curvas_fabrica"):
            profiles.write_config_values(curvas_fabrica=_demo_fan_limits()["curvas_fabrica"])
        try:
            prof, notas = engine.save_manual(form, None if self.demo else self.asus, self.nvml)
        except ValueError as exc:
            return {"erro": str(exc)}
        avisos = list(notas)
        if engine.active_profile() == profiles.MANUAL:
            avisos += self.perfil(profiles.MANUAL).get("avisos", [])
        return {"ok": True, "avisos": avisos, "perfil": vars(prof)}

    def restaurar(self) -> dict:
        if self.job.running:
            return {"erro": "Espere a otimização terminar."}
        if not self.demo:
            engine.restore(gpu=self.gpu)
            self._eco_cache = None
        else:
            try:
                os.remove(profiles.config_path())
            except OSError:
                pass
        return {"ok": True}

    def inicializacao(self, ativar: bool) -> dict:
        if self.demo:
            return {"ok": True}
        from . import windows
        if ativar:
            engine.install_startup()
        else:
            windows.remove_startup()
        return {"ok": True}

    # -- teste 3D da pontuação ------------------------------------------
    def render_test(self, seconds: float) -> dict | None:
        """Abre a janela do teste 3D e espera o resultado (None = não respondeu)."""
        if self.demo or not self.url or sys.platform != "win32":
            return None
        nonce = secrets.token_hex(8)
        ev = threading.Event()
        self._render = {"id": nonce, "event": ev, "result": None}
        base, token = self.url.split("?")[0], self.url.split("t=")[1]
        open_render_window(f"{base}render?t={token}&id={nonce}&s={int(seconds)}&w=5")
        end = time.monotonic() + 2 * (seconds + 5) + 90
        while time.monotonic() < end and not ev.is_set() and not self._bench_cancel.is_set():
            ev.wait(1)
        r, self._render = self._render, None
        return r["result"] if r and ev.is_set() else None

    def render_result(self, body: dict) -> dict:
        r = self._render
        if not r or body.get("id") != r["id"]:
            return {"ok": False}
        r["result"] = {k: v for k, v in body.items() if k != "id"}
        r["event"].set()
        return {"ok": True}

    def render_continue(self, rid: str) -> dict:
        r = self._render
        return {"continuar": bool(r and rid == r["id"] and not self._bench_cancel.is_set())}

    def shutdown(self) -> None:
        if self.job.running:
            self.cancelar()
            self.job.thread.join(timeout=120)
        self._bench_cancel.set()
        self.monitor.stop()
        if self.gpu is not None:
            self.gpu.close()
        if self.asus is not None:
            self.asus.close()


def _read_config() -> dict:
    try:
        with open(profiles.config_path(), encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return {}


def _write_config(data: dict) -> None:
    with open(profiles.config_path(), "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)


# ----------------------------------------------------------------------
def make_handler(api: Api, token: str, port_ref: list):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):  # silencioso
            pass

        def _host_ok(self) -> bool:
            host = self.headers.get("Host", "")
            return host in (f"127.0.0.1:{port_ref[0]}", f"localhost:{port_ref[0]}")

        def _send(self, code: int, body: bytes, ctype: str) -> None:
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.send_header("Content-Security-Policy",
                             "default-src 'self'; style-src 'self' 'unsafe-inline'; "
                             "script-src 'self' 'unsafe-inline'; connect-src 'self'")
            self.end_headers()
            self.wfile.write(body)

        def _json(self, data, code: int = 200) -> None:
            self._send(code, json.dumps(data, ensure_ascii=False).encode(), "application/json; charset=utf-8")

        def _authorized(self) -> bool:
            ok = self._host_ok() and secrets.compare_digest(self.headers.get("X-Token", ""), token)
            if ok:
                api.last_seen = time.monotonic()
            return ok

        def do_GET(self):
            url = urlparse(self.path)
            if not self._host_ok():
                return self._send(403, b"forbidden", "text/plain")
            if url.path == "/":
                if not secrets.compare_digest(parse_qs(url.query).get("t", [""])[0], token):
                    return self._send(403, b"forbidden", "text/plain")
                with open(UI_FILE, encoding="utf-8") as fh:
                    html = fh.read()
                return self._send(200, html.encode(), "text/html; charset=utf-8")
            if url.path == "/render":
                if not secrets.compare_digest(parse_qs(url.query).get("t", [""])[0], token):
                    return self._send(403, b"forbidden", "text/plain")
                with open(RENDER_FILE, encoding="utf-8") as fh:
                    html = fh.read()
                return self._send(200, html.encode(), "text/html; charset=utf-8")
            if not self._authorized():
                return self._json({"erro": "não autorizado"}, 403)
            if url.path == "/api/estado":
                return self._json(api.estado())
            if url.path == "/api/manual":
                return self._json(api.manual_info())
            if url.path == "/api/render-continuar":
                return self._json(api.render_continue(parse_qs(url.query).get("id", [""])[0]))
            if url.path == "/api/sistema":
                return self._json(api.sistema())
            if url.path == "/api/relatorios":
                return self._json(engine.list_reports())
            if url.path == "/api/relatorio":
                rep = engine.load_report(parse_qs(url.query).get("id", [""])[0])
                return self._json(rep or {"erro": "não encontrado"}, 200 if rep else 404)
            return self._json({"erro": "não encontrado"}, 404)

        def do_POST(self):
            if not self._authorized():
                return self._json({"erro": "não autorizado"}, 403)
            length = min(int(self.headers.get("Content-Length", 0) or 0), 10_000)
            try:
                body = json.loads(self.rfile.read(length) or b"{}")
            except ValueError:
                body = {}
            path = urlparse(self.path).path
            try:
                if path == "/api/otimizar":
                    return self._json(api.otimizar(bool(body.get("rapido"))))
                if path == "/api/cancelar":
                    return self._json(api.cancelar())
                if path == "/api/perfil":
                    return self._json(api.perfil_async(str(body.get("nome", ""))))
                if path == "/api/restaurar":
                    return self._json(api.restaurar())
                if path == "/api/inicializacao":
                    return self._json(api.inicializacao(bool(body.get("ativar"))))
                if path == "/api/render-resultado":
                    return self._json(api.render_result(body))
                if path == "/api/fonte":
                    return self._json(api.fonte(str(body.get("fonte", ""))))
                if path == "/api/manual":
                    return self._json(api.manual_save(body))
                if path == "/api/eco":
                    return self._json(api.set_eco(bool(body.get("ativar"))))
                if path == "/api/exportar":
                    out = engine.export_report_txt(str(body.get("id", "")), api.nvml, demo=api.demo)
                    if not out:
                        return self._json({"erro": "Relatório não encontrado."}, 404)
                    if not api.demo:
                        engine.show_in_explorer(out)
                    return self._json({"ok": True, "caminho": out})
                if path == "/api/pontuar":
                    return self._json(api.pontuar(bool(body.get("todos")), bool(body.get("fabrica"))))
                if path == "/api/pontuar-cancelar":
                    api._bench_cancel.set()
                    return self._json({"ok": True})
                if path == "/api/diagnostico":
                    return self._json(api.diagnosticar())
                if path == "/api/abrir-relatorios":
                    if not api.demo:
                        engine.open_reports_folder()
                    return self._json({"ok": True})
                if path == "/api/minimizado":
                    # Minimizar manda para a bandeja (some da barra de tarefas). Só se a
                    # janela foi MINIMIZADA de verdade: tela bloqueada, outra janela por
                    # cima ou outra área de trabalho também escondem a página, e aí a
                    # janela sumia "do nada" (v0.5.1).
                    if api.tray is not None:
                        from .tray import hide_minimized_windows
                        threading.Timer(0.3, hide_minimized_windows).start()
                    return self._json({"ok": True})
                if path == "/api/mostrar":
                    threading.Thread(target=api.open_window, daemon=True).start()
                    return self._json({"ok": True})
                if path == "/api/fechar":
                    # A janela foi fechada. Se houver otimização, ela é cancelada com
                    # segurança (GPU volta ao padrão) antes de o programa sair.
                    api.close_at = time.monotonic()
                    return self._json({"ok": True})
            except Exception as exc:
                return self._json({"erro": str(exc)}, 500)
            return self._json({"erro": "não encontrado"}, 404)

    return Handler


def start_server(demo: bool):
    api = Api(demo)
    token = secrets.token_urlsafe(24)
    port_ref = [0]
    server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(api, token, port_ref))
    port_ref[0] = server.server_address[1]
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = f"http://127.0.0.1:{port_ref[0]}/?t={token}"
    api.url = url
    return api, server, url


def _find_edge() -> str | None:
    for base in (os.environ.get("ProgramFiles(x86)"), os.environ.get("ProgramFiles")):
        if base:
            path = os.path.join(base, "Microsoft", "Edge", "Application", "msedge.exe")
            if os.path.exists(path):
                return path
    return shutil.which("msedge")


# Tempo sem notícias da janela para considerar que ela foi fechada (só é
# usado quando a bandeja não está disponível). Precisa ser maior que 60 s:
# com a janela minimizada o navegador pode segurar os pedidos por até um minuto.
HEARTBEAT_TIMEOUT = 90
FIRST_CONTACT_TIMEOUT = 60


def instance_file() -> str:
    return os.path.join(profiles.data_dir(), "instancia.json")


def open_window(url: str) -> None:
    """Mostra a janela do PerfilCerto: a escondida, se houver, ou uma nova."""
    from .tray import show_windows
    if show_windows():
        return
    edge = _find_edge() if sys.platform == "win32" else None
    if edge:
        profile_dir = os.path.join(profiles.data_dir(), "janela")
        # O Edge aberto por um programa com privilégio de administrador se reabre
        # sem privilégio; por isso não acompanhamos o processo dele.
        subprocess.Popen([edge, f"--app={url}", f"--user-data-dir={profile_dir}",
                          "--no-first-run", "--window-size=1280,820",
                          "--disable-features=Translate",
                          "--disable-background-timer-throttling",
                          "--disable-renderer-backgrounding",
                          "--disable-backgrounding-occluded-windows"])
    else:
        webbrowser.open(url)


def _demo_fan_limits() -> dict:
    """Curvas de fábrica inventadas para o modo demonstração."""
    temps = [30, 40, 50, 60, 70, 80, 90, 100]
    curves = {"0": [10, 20, 30, 40, 55, 70, 85, 100], "1": [20, 30, 40, 55, 70, 85, 100, 100],
              "2": [0, 10, 20, 30, 45, 60, 75, 90]}
    fab = {m: {"cpu": [[t, v] for t, v in zip(temps, c)], "gpu": [[t, v] for t, v in zip(temps, c)]}
           for m, c in curves.items()}
    return {"curvas_fabrica": fab, "piso": fab["2"], "asus": True}


def open_render_window(url: str) -> None:
    """Janela do teste 3D: perfil do Edge separado (para os parâmetros valerem)
    e pedido explícito da placa de vídeo dedicada."""
    edge = _find_edge()
    if not edge:
        webbrowser.open(url)
        return
    profile_dir = os.path.join(profiles.data_dir(), "janela-3d")
    subprocess.Popen([edge, f"--app={url}", f"--user-data-dir={profile_dir}",
                      "--no-first-run", "--window-size=1280,760",
                      "--force_high_performance_gpu", "--ignore-gpu-blocklist",
                      "--disable-features=Translate",
                      "--disable-background-timer-throttling",
                      "--disable-renderer-backgrounding",
                      "--disable-backgrounding-occluded-windows"])


def _ask_running_instance(show: bool) -> bool:
    """Se o PerfilCerto já está aberto, pede para ele mostrar a janela."""
    import urllib.request
    try:
        with open(instance_file(), encoding="utf-8") as fh:
            info = json.load(fh)
        if show:
            base = info["url"].split("?")[0]
            req = urllib.request.Request(base + "api/mostrar", data=b"{}", method="POST",
                                         headers={"X-Token": info["token"], "Content-Type": "application/json"})
            urllib.request.urlopen(req, timeout=5)
        return True
    except Exception:
        return False


def run_gui(demo: bool, show_window: bool = True) -> None:
    """Abre o PerfilCerto: servidor + ícone na bandeja + (opcional) a janela.

    Fechar ou minimizar a janela deixa o programa na bandeja; "Sair" no
    menu da bandeja encerra tudo. Com show_window=False (inicialização com o
    Windows), o programa começa só na bandeja.
    """
    from . import tray as traymod

    if demo:
        import tempfile
        os.environ.setdefault("PERFILCERTO_DATA", os.path.join(tempfile.gettempdir(), "PerfilCerto-demo"))
    elif not traymod.single_instance():
        if _ask_running_instance(show_window):
            print("O PerfilCerto já estava aberto: mostrando a janela dele.")
            return
    api, server, url = start_server(demo)
    token = url.split("t=")[1]
    with open(instance_file(), "w", encoding="utf-8") as fh:
        json.dump({"url": url, "token": token, "pid": os.getpid()}, fh)
    if not demo and engine.active_profile():
        # o driver zera os offsets ao reiniciar: reaplica o perfil (pela Api,
        # que guarda a conexão com a placa, por causa do modo Eco), em segundo
        # plano para a janela e o ícone aparecerem logo
        api.perfil_async(engine.active_profile())

    exit_event = threading.Event()
    api.open_window = lambda: open_window(url)
    tray = None if demo and sys.platform != "win32" else traymod.start_tray(
        on_profile=lambda name: api.perfil(name).get("avisos", []),
        on_open=api.open_window, on_exit=exit_event.set,
        on_source=lambda src: api.fonte(src))
    api.tray = tray
    if show_window:
        open_window(url)
    print("PerfilCerto aberto." + (" Ele fica no ícone perto do relógio ao fechar a janela." if tray else ""))
    print(f"Se a janela não aparecer, abra no navegador: {url}")
    try:
        start = time.monotonic()
        while not exit_event.wait(1):
            now = time.monotonic()
            if tray is not None:
                continue   # com bandeja, só "Sair" encerra
            # Sem bandeja: encerra quando a janela fecha (comportamento da v0.3)
            if api.close_at and now - api.close_at > 4 and (api.last_seen or 0) <= api.close_at + 0.5:
                break
            if api.last_seen is None:
                if now - start > FIRST_CONTACT_TIMEOUT:
                    print("A janela não se conectou. Abra o endereço acima no navegador.")
                    start = now
            elif now - api.last_seen > HEARTBEAT_TIMEOUT and not api.job.running:
                break
    except KeyboardInterrupt:
        pass
    finally:
        if not demo:
            from .logbook import log
            log.info("Encerrando: " + ("'Sair' no menu do ícone" if exit_event.is_set() else
                                       "a janela fechou (sem ícone na bandeja)"))
        traymod.close_windows()
        api.shutdown()
        if tray is not None:
            tray.stop()
        server.shutdown()
        try:
            os.remove(instance_file())
        except OSError:
            pass
