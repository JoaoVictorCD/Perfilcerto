using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace MacShell
{
    partial class ShellMac
    {
        Config cfg;
        Tema tema;
        readonly List<BarraTopo> barras = new List<BarraTopo>();
        readonly List<DockJanela> docks = new List<DockJanela>();
        public readonly IconesPendentes IconesDaDock = new IconesPendentes(128);
        readonly EtapasDaAbertura etapas = new EtapasDaAbertura();
        IntPtr monitorCheio = IntPtr.Zero;
        DispatcherTimer reiniciarTelas;
        WidgetsJanela widgets;
        MenuApps apps;
        Busca busca;
        bool emTelaCheia, limpo, barraWinEscondida, modoSobreposto;
        ProcessoDoPapel papelAnimado;
        readonly Jogos jogos = new Jogos();
        int estadoBarraOriginal = -1;
        Native.WinEventProc procEvento;
        IntPtr ganchoEvento;
        uint meuPid;
        public uint MsgTaskbarCreated;
        public IntPtr JanelaAtiva;

        string ArquivoEstado { get { return Path.Combine(Programa.Pasta, "estado_barra.txt"); } }

        public void Iniciar()
        {
            meuPid = (uint)Process.GetCurrentProcess().Id;
            cfg = Config.Carregar();
            if (!cfg.TemOQueMostrar)
            {
                Programa.Log("Nenhuma função instalada: nada a abrir");
                Application.Current.Shutdown();
                return;
            }
            tema = Tema.Criar(cfg.Escuro, cfg.BarraSolida);
            AplicarEstilos();
            MsgTaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            etapas.Marcar("início do WPF, configuração e estilos");

            if (cfg.Barra) MontarBarras();
            CanalPerfilCerto.Iniciar(); // usa o que o PerfilCerto ja mede, quando ele estiver aberto
            if (!string.IsNullOrWhiteSpace(cfg.PapelAnimado))
                papelAnimado = new ProcessoDoPapel(cfg.PapelAnimado, cfg.PapelAnimadoPausaNaBateria, cfg.Barra && cfg.BarraSolida);   // o relógio de 1 s abre
            if (cfg.Widgets)
            {
                try
                {
                    widgets = new WidgetsJanela(this, tema);
                    widgets.Mostrar();
                }
                catch (Exception ex) { Programa.Log("Widgets: " + ex); widgets = null; }
            }
            etapas.Marcar("canal do PerfilCerto e widgets");
            if (cfg.Barra) PrepararBuscaEApps();
            etapas.Marcar("busca e apps");

            procEvento = new Native.WinEventProc(AoMudarJanela);
            ganchoEvento = Native.SetWinEventHook(3, 3, IntPtr.Zero, procEvento, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
            if (cfg.Barra && (cfg.EncolherDockMaximizado || cfg.EsconderDockMaximizado))
            {
                procPosicao = new Native.WinEventProc(AoMudarPosicao);
                SeguirJanelaDaFrente(Native.GetForegroundWindow());
            }

            CriarTimer(1000, () =>
            {
                VerificarTelas();
                VerificarTelaCheia();
                if (esperaPosicao == null || !esperaPosicao.IsEnabled) VerificarMaximizado();   // não no meio de uma animação
                foreach (var d in docks) if (d.Monitor != monitorCheio) d.GarantirReserva();
                if (barraWinEscondida) ReesconderBarraWindows();
                if (papelAnimado != null)
                {
                    IntPtr cheia = emTelaCheia ? monitorCheio : IntPtr.Zero;
                    papelAnimado.Atualizar(cheia, Janelas.TudoCoberto(cheia));
                }
            });
            if (cfg.Barra) CriarTimer(2000, () => { foreach (var b in barras) if (b.Monitor != monitorCheio) b.AtualizarRelogio(); });
            if (cfg.Barra || papelAnimado != null) CriarTimer(1500, AtualizarDocks);
            if (widgets != null) CriarTimer(2000, () => widgets.AoRelogio(emTelaCheia));
            if (cfg.Barra) CriarTimer(5000, () => { if (!emTelaCheia) AtualizarBandejaAgora(); });

            AtualizarAppAtivo(Native.GetForegroundWindow());
            foreach (var b in barras) b.AtualizarRelogio();
            AtualizarBandejaAgora();
            assinaturaTelas = AssinaturaTelas();
            etapas.Marcar("avisos do Windows, relógios e bandeja");
            if (cfg.Barra)
            {
                Vigia.Iniciar(JanelaUtil.Handle(barras[0].Janela));
                etapas.Marcar("vigia");
            }
            etapas.Registrar();
        }

        // Barra e dock instalados: escondem a barra do Windows e tomam o lugar dela
        void MontarBarras()
        {
            if (cfg.EsconderBarraWindows) EsconderBarraWindows();
            etapas.Marcar("barra do Windows");

            // Uma barra e um dock em cada monitor. Se a barra do Windows (escondida) ainda reserva
            // um espaco no topo de um monitor, a nossa barra ocupa exatamente esse espaco.
            foreach (var tela in Tela.Listar())
            {
                int alturaTopo = barraWinEscondida ? tela.Trabalho.top - tela.Area.top : 0;
                if (alturaTopo < 0 || alturaTopo > 80) alturaTopo = 0;
                var b = new BarraTopo(this, cfg, tema, tela);
                b.Mostrar(alturaTopo);
                barras.Add(b);
                etapas.Marcar("barra " + barras.Count + Reserva(b.Barra));
                var d = new DockJanela(this, cfg, tema, tela);
                d.Mostrar();
                docks.Add(d);
                etapas.Marcar("dock " + docks.Count + Reserva(d.Barra));
            }
            modoSobreposto = barras.Any(x => x.Sobreposta);
        }

        static string Reserva(AppBar b)
        {
            return b != null && b.ReservaMs.HasValue ? " (reservar o espaço: " + b.ReservaMs + " ms)" : " (não reserva espaço)";
        }

        void PrepararBuscaEApps()
        {
            busca = new Busca(this, tema);
            busca.Preparar();
            apps = new MenuApps(this, tema);
            var aquecer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(6) };
            aquecer.Tick += (s, e) => { aquecer.Stop(); try { apps.Preaquecer(); } catch (Exception ex) { Programa.Log("Apps: " + ex.Message); } };
            aquecer.Start();
            if (cfg.TeclaWindowsAbreApps)
            {
                teclaWindows = new TeclaWindows(AbrirApps);
                teclaWindows.Iniciar();
            }
        }

        static void CriarTimer(int ms, Action acao)
        {
            var t = new DispatcherTimer(DispatcherPriority.Background);
            t.Interval = TimeSpan.FromMilliseconds(ms);
            t.Tick += (s, e) =>
            {
                try { acao(); } catch (Exception ex) { Programa.Log("Timer: " + ex.Message); }
            };
            t.Start();   // um timer ligado fica preso ao Dispatcher: não precisa de campo
        }

        public void Limpar()
        {
            if (limpo) return;
            limpo = true;
            // Quanto cada passo demora: a janela do PerfilCerto trava enquanto a barra fecha, e ainda nao se sabe em qual deles
            var inicio = DateTime.Now;
            var relogio = System.Diagnostics.Stopwatch.StartNew();
            try { if (ganchoEvento != IntPtr.Zero) Native.UnhookWinEvent(ganchoEvento); } catch { }
            try { if (ganchoPosicao != IntPtr.Zero) Native.UnhookWinEvent(ganchoPosicao); } catch { }
            foreach (var b in barras) { try { if (b.Barra != null) b.Barra.Remover(); } catch { } }
            foreach (var d in docks)
            {
                try { if (d.Barra != null) d.Barra.Remover(); } catch { }
                try { d.Encerrar(); } catch { }
                try { d.LiberarReserva(); } catch { }
            }
            try { if (busca != null) busca.Desregistrar(); } catch { }
            try { if (widgets != null) widgets.Fechar(); } catch { }
            try { if (teclaWindows != null) teclaWindows.Parar(); } catch { }
            long msBarras = relogio.ElapsedMilliseconds;
            try { if (barraWinEscondida || estadoBarraOriginal >= 0) RestaurarBarraWindows(true); } catch { }
            Vigia.MarcarSaidaLimpa();
            long msBarraWindows = relogio.ElapsedMilliseconds;
            try { if (papelAnimado != null) papelAnimado.Parar(); } catch { }   // por último: pode esperar o vídeo fechar
            Programa.Log(string.Format("Fechamento às {0:HH:mm:ss.fff}: barra e dock {1} ms, barra do Windows {2} ms, papel animado {3} ms",
                inicio, msBarras, msBarraWindows - msBarras, relogio.ElapsedMilliseconds - msBarraWindows));
        }

        // ---- tecla Windows sozinha abre o menu de apps (atalhos como Win+E continuam normais)
        TeclaWindows teclaWindows;

        public void AtualizarBandejaAgora()
        {
            if (barras.Count == 0) return;
            var lista = Janelas.SegundoPlano(meuPid, papelAnimado != null ? papelAnimado.Pid : 0);
            foreach (var b in barras) b.AtualizarBandeja(lista);
        }

        // Posicao, tamanho e escala de cada monitor. Se mudar (inclusive so a escala, que o Windows
        // nao avisa como troca de monitor), o MacShell recomeca com a disposicao nova.
        string assinaturaTelas;

        static string AssinaturaTelas()
        {
            var partes = new List<string>();
            foreach (var t in Tela.Listar())
            {
                uint dx = 0, dy;
                try { Native.GetDpiForMonitor(t.H, 0, out dx, out dy); } catch { }
                partes.Add(string.Format("{0},{1},{2},{3}@{4}{5}", t.Area.left, t.Area.top, t.Area.right, t.Area.bottom, dx, t.Principal ? "*" : ""));
            }
            return string.Join(";", partes);
        }

        void VerificarTelas()
        {
            if (assinaturaTelas == null) return;
            string agora = AssinaturaTelas();
            if (agora == assinaturaTelas) return;
            assinaturaTelas = agora;
            Programa.Log("Monitores mudaram: " + agora);
            AoMudarTelas();
        }

        // Monitor ligado ou desligado: espera assentar e recomeca com a nova disposicao
        public void AoMudarTelas()
        {
            if (reiniciarTelas == null)
            {
                reiniciarTelas = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                reiniciarTelas.Tick += (s, e) => { reiniciarTelas.Stop(); Reiniciar(); };
            }
            reiniciarTelas.Stop();
            reiniciarTelas.Start();
        }

        public void RecarregarDock()
        {
            foreach (var d in docks) d.Construir();
            AtualizarDocks();
        }

        public void Reiniciar()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Programa.Exe, Programa.Modo + " --esperar") { UseShellExecute = false });
            }
            catch (Exception ex) { Programa.Log("Reiniciar: " + ex.Message); }
            Application.Current.Shutdown();
        }
    }
}
