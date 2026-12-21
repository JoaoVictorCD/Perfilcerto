using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    partial class ShellMac
    {
        Config cfg;
        Tema tema;
        readonly List<BarraTopo> barras = new List<BarraTopo>();
        readonly List<DockJanela> docks = new List<DockJanela>();
        IntPtr monitorCheio = IntPtr.Zero;
        DispatcherTimer reiniciarTelas;
        WidgetsJanela widgets;
        MenuApps apps;
        Busca busca;
        bool emTelaCheia, limpo, barraWinEscondida, modoSobreposto;
        PapelAnimado papelAnimado;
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
            tema = Tema.Criar(cfg.Escuro);
            AplicarEstilos();
            MsgTaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

            if (cfg.EsconderBarraWindows) EsconderBarraWindows();

            // Uma barra e um dock em cada monitor. Se a barra do Windows (escondida) ainda reserva
            // um espaco no topo de um monitor, a nossa barra ocupa exatamente esse espaco.
            foreach (var tela in Tela.Listar())
            {
                int alturaTopo = barraWinEscondida ? tela.Trabalho.top - tela.Area.top : 0;
                if (alturaTopo < 0 || alturaTopo > 80) alturaTopo = 0;
                var b = new BarraTopo(this, cfg, tema, tela);
                b.Mostrar(alturaTopo);
                barras.Add(b);
                var d = new DockJanela(this, cfg, tema, tela);
                d.Mostrar();
                docks.Add(d);
            }
            modoSobreposto = barras.Any(x => x.Sobreposta);
            CanalPerfilCerto.Iniciar(); // usa o que o PerfilCerto ja mede, quando ele estiver aberto
            if (!string.IsNullOrWhiteSpace(cfg.PapelAnimado))
            {
                try
                {
                    papelAnimado = new PapelAnimado(cfg.PapelAnimado, cfg.PapelAnimadoPausaNaBateria);
                    papelAnimado.Iniciar();
                }
                catch (Exception ex) { Programa.Log("Papel animado: " + ex); papelAnimado = null; }
            }
            if (cfg.Widgets)
            {
                try
                {
                    widgets = new WidgetsJanela(tema);
                    widgets.Mostrar();
                }
                catch (Exception ex) { Programa.Log("Widgets: " + ex); widgets = null; }
            }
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

            procEvento = new Native.WinEventProc(AoMudarJanela);
            ganchoEvento = Native.SetWinEventHook(3, 3, IntPtr.Zero, procEvento, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
            if (cfg.EncolherDockMaximizado || cfg.EsconderDockMaximizado)
            {
                procPosicao = new Native.WinEventProc(AoMudarPosicao);
                SeguirJanelaDaFrente(Native.GetForegroundWindow());
            }

            CriarTimer(1000, () =>
            {
                VerificarTelas();
                VerificarTelaCheia();
                VerificarMaximizado();
                foreach (var d in docks) if (d.Monitor != monitorCheio) d.GarantirReserva();
                if (barraWinEscondida) ReesconderBarraWindows();
                if (papelAnimado != null) papelAnimado.Atualizar(emTelaCheia ? monitorCheio : IntPtr.Zero);
            });
            CriarTimer(2000, () => { foreach (var b in barras) if (b.Monitor != monitorCheio) b.AtualizarRelogio(); });
            CriarTimer(1500, AtualizarDocks);
            if (widgets != null) CriarTimer(2000, () => { if (!emTelaCheia) widgets.Atualizar(); });
            CriarTimer(5000, () => { if (!emTelaCheia) AtualizarBandejaAgora(); });

            AtualizarAppAtivo(Native.GetForegroundWindow());
            foreach (var b in barras) b.AtualizarRelogio();
            AtualizarBandejaAgora();
            assinaturaTelas = AssinaturaTelas();
            Vigia.Iniciar(JanelaUtil.Handle(barras[0].Janela));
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
            try { if (papelAnimado != null) papelAnimado.Parar(); } catch { }
            try { if (teclaWindows != null) teclaWindows.Parar(); } catch { }
            try { if (barraWinEscondida || estadoBarraOriginal >= 0) RestaurarBarraWindows(true); } catch { }
            Vigia.MarcarSaidaLimpa();
        }

        // ---- tecla Windows sozinha abre o menu de apps (atalhos como Win+E continuam normais)
        TeclaWindows teclaWindows;

        public void AtualizarBandejaAgora()
        {
            var lista = Janelas.SegundoPlano(meuPid);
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
