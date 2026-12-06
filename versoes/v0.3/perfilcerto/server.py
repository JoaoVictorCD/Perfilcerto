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

from . import __version__, diagnostics, engine, profiles, sysinfo
from .safety import LIMITS

UI_FILE = os.path.join(os.path.dirname(__file__), "ui", "index.html")

# Faixas da barra de progresso por fase (início, fim) em %
PHASES = {"baseline": (0, 4), "core": (4, 40), "mem": (40, 66), "confirm": (66, 75),
          "eficiencia": (75, 94), "cpu": (94, 100)}
PHASE_NAMES = {"baseline": "Teste de fábrica", "core": "Núcleo da GPU", "mem": "Memória da GPU",
               "confirm": "Confirmação", "eficiencia": "Eficiência", "cpu": "Validação da CPU"}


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
            "teste": None, "passos": [], "eficiencia": [], "log": [], "inicio": None, "fim": None,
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
                st["teste"] = {"core": e["core"], "mem": e["mem"], "segundos": e["segundos"],
                               "inicio": time.time(), "cap": e.get("cap")}
                lo, hi = PHASES.get(e["fase"], (0, 100))
                frac = 0.0
                if e["fase"] == "eficiencia":
                    frac = e["indice"] / e["total"]
                elif e["fase"] == "core":
                    frac = e["core"] / LIMITS.core_offset_cap_mhz
                elif e["fase"] == "mem":
                    frac = e["mem"] / LIMITS.mem_offset_cap_mhz
                st["progresso"] = max(st["progresso"], int(lo + (hi - lo) * min(frac, 1.0)))
            elif e["tipo"] == "passo":
                st["passos"].append({k: e[k] for k in ("fase", "core", "mem", "ok", "reason",
                                                       "bandwidth_gbps", "max_gpu_temp")})
                st["teste"] = None
            elif e["tipo"] == "ponto":
                st["eficiencia"].append({k: v for k, v in e.items() if k != "tipo"})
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
        self.nvml = None
        if demo:
            from .sensors import FakeMonitor
            self.monitor = FakeMonitor()
        else:
            from .sensors import Monitor
            self.nvml = engine.open_nvml(lambda m: None)
            self.monitor = Monitor(self.nvml)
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
        self.close_at: float | None = None     # quando a janela avisou que fechou

    # -- leitura -------------------------------------------------------
    def estado(self) -> dict:
        profs = profiles.load_profiles() or {}
        return {
            "versao": __version__, "demo": self.demo,
            "sensores": self.monitor.snapshot(),
            "cpu_temp_confiavel": getattr(self.monitor, "cpu_temp_reliable", True),
            "job": self.job.snapshot(),
            "perfil_ativo": engine.active_profile(),
            "perfis": {k: vars(v) for k, v in profs.items()},
            "diagnostico": json.loads(json.dumps(self.diag)),
            "capacidades": diagnostics.load_capabilities(),
        }

    def diagnosticar(self) -> dict:
        if self.job.running or (self._diag_thread and self._diag_thread.is_alive()):
            return {"erro": "Espere a tarefa em andamento terminar."}
        self.diag = {"estado": "rodando", "verificacoes": [], "mensagem": None, "relatorio": None}

        def work():
            try:
                rep = diagnostics.run(lambda m: None, self.diag["verificacoes"].append, demo=self.demo)
                self.diag.update(estado="concluido", mensagem=rep.get("mensagem"), relatorio=rep.get("id"))
            except Exception as exc:
                self.diag.update(estado="erro", mensagem=str(exc))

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
        if self._diag_thread and self._diag_thread.is_alive():
            return {"erro": "Espere o diagnóstico terminar."}
        self.job.reset()
        self.job.cancel.clear()
        self.job.state.update(estado="rodando", inicio=time.time(), fase_nome="Preparando")

        def work():
            factory = None
            if self.demo:
                from .demo import backend_factory
                factory = backend_factory(self.monitor)
            try:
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
        if nome not in profiles.PROFILE_NAMES:
            return {"erro": "Perfil desconhecido."}
        if self.job.running:
            return {"erro": "Espere a otimização terminar."}
        if self.demo:
            data = _read_config()
            data["perfil_ativo"] = nome
            _write_config(data)
            return {"ok": True, "avisos": ["Modo demonstração: nada foi alterado no PC."]}
        return {"ok": True, "avisos": engine.apply_named(nome, nvml=self.nvml)}

    def restaurar(self) -> dict:
        if self.job.running:
            return {"erro": "Espere a otimização terminar."}
        if not self.demo:
            engine.restore(self.nvml)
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

    def shutdown(self) -> None:
        if self.job.running:
            self.cancelar()
            self.job.thread.join(timeout=120)
        self.monitor.stop()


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
            if not self._authorized():
                return self._json({"erro": "não autorizado"}, 403)
            if url.path == "/api/estado":
                return self._json(api.estado())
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
                    return self._json(api.perfil(str(body.get("nome", ""))))
                if path == "/api/restaurar":
                    return self._json(api.restaurar())
                if path == "/api/inicializacao":
                    return self._json(api.inicializacao(bool(body.get("ativar"))))
                if path == "/api/exportar":
                    out = engine.export_report_txt(str(body.get("id", "")), api.nvml, demo=api.demo)
                    if not out:
                        return self._json({"erro": "Relatório não encontrado."}, 404)
                    if not api.demo:
                        engine.show_in_explorer(out)
                    return self._json({"ok": True, "caminho": out})
                if path == "/api/diagnostico":
                    return self._json(api.diagnosticar())
                if path == "/api/bandeja":
                    if not api.demo:
                        subprocess.Popen([engine.python_gui_exe(), engine.run_script(), "--bandeja"],
                                         cwd=os.path.dirname(engine.run_script()))
                    return self._json({"ok": True})
                if path == "/api/abrir-relatorios":
                    if not api.demo:
                        engine.open_reports_folder()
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
    return api, server, url


def _find_edge() -> str | None:
    for base in (os.environ.get("ProgramFiles(x86)"), os.environ.get("ProgramFiles")):
        if base:
            path = os.path.join(base, "Microsoft", "Edge", "Application", "msedge.exe")
            if os.path.exists(path):
                return path
    return shutil.which("msedge")


# Tempo sem notícias da janela para considerar que ela foi fechada.
# Precisa ser maior que 60 s: com a janela minimizada o navegador pode
# segurar os pedidos por até um minuto.
HEARTBEAT_TIMEOUT = 90
FIRST_CONTACT_TIMEOUT = 60


def run_gui(demo: bool) -> None:
    if demo:
        import tempfile
        os.environ.setdefault("PERFILCERTO_DATA", os.path.join(tempfile.gettempdir(), "PerfilCerto-demo"))
    api, server, url = start_server(demo)
    edge = _find_edge() if sys.platform == "win32" else None
    try:
        if edge:
            profile_dir = os.path.join(profiles.data_dir(), "janela")
            # Não dá para esperar o processo do Edge terminar: aberto por um programa
            # que roda como administrador, o Edge se reabre SEM privilégio e o
            # processo original fecha na hora. Por isso o fim da janela é detectado
            # pelo aviso de fechamento da página ou pela falta de pedidos.
            subprocess.Popen([edge, f"--app={url}", f"--user-data-dir={profile_dir}",
                              "--no-first-run", "--window-size=1280,820",
                              "--disable-features=Translate",
                              "--disable-background-timer-throttling",
                              "--disable-renderer-backgrounding"])
        else:
            webbrowser.open(url)
        print("PerfilCerto aberto. Se a janela não aparecer, abra este endereço no navegador:")
        print(url)
        print("Feche a janela do PerfilCerto para encerrar.")
        start = time.monotonic()
        while True:
            time.sleep(1)
            now = time.monotonic()
            # Fechou de verdade (e não só recarregou): nenhum pedido depois do aviso.
            if api.close_at and now - api.close_at > 4 and (api.last_seen or 0) <= api.close_at + 0.5:
                break
            if api.last_seen is None:
                if time.monotonic() - start > FIRST_CONTACT_TIMEOUT:
                    print("A janela não se conectou. Abra o endereço acima no navegador.")
                    start = time.monotonic()  # continua esperando
            elif time.monotonic() - api.last_seen > HEARTBEAT_TIMEOUT and not api.job.running:
                break
    except KeyboardInterrupt:
        pass
    finally:
        api.shutdown()
        server.shutdown()
