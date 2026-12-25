using System;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MacShell
{
    // Lugar do dock na tela: espaço reservado, dock menor, escondido e deslizando
    partial class DockJanela
    {
        int registrosReserva;

        // Em alguns monitores o Windows ignora o pedido de reserva do dock e os programas
        // ficam por baixo dele. Nesse caso ajustamos a area util do monitor diretamente.
        public void GarantirReserva()
        {
            if (Barra == null || !Janela.IsVisible) return;
            if (cfg.EsconderDockMaximizado)   // não reserva: só acompanha a barra do Windows
            {
                DevolverSobra();
                Barra.Posicionar();
                return;
            }
            if (escondido) return;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(Monitor, ref mi)) return;
            // Monitor trocado de tamanho ou de lugar: o MacShell recomeca em seguida, nao mexe agora
            if (mi.rcMonitor.left != area.left || mi.rcMonitor.top != area.top ||
                mi.rcMonitor.right != area.right || mi.rcMonitor.bottom != area.bottom) return;
            int alvo = area.bottom - Barra.EspessuraPx;
            bool sobrando = mi.rcWork.bottom > alvo + 2;                     // programas por baixo do dock
            bool apertado = reservaForcada && mi.rcWork.bottom < alvo - 2;   // dock encolheu
            if (!sobrando && !apertado) return;
            var r = mi.rcWork;
            r.bottom = alvo;
            bool ok = Native.SystemParametersInfo(0x002F, 0, ref r, 0x2); // SPI_SETWORKAREA
            if (ok) reservaForcada = true;
            if (registrosReserva++ < 5)
                Programa.Log(string.Format("Reserva: trabalho=({0},{1})-({2},{3}) alvo={4} ok={5} erro={6}",
                    mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom, alvo, ok, Marshal.GetLastWin32Error()));
        }

        bool sobraConferida;

        // Uma versão anterior que caiu pode ter deixado o espaço do dock reservado na área útil. Confere uma
        // vez, e só mexe com a barra do Windows escondida e num vão até a altura do dock (ele podia estar encolhido).
        void DevolverSobra()
        {
            if (sobraConferida) return;
            sobraConferida = true;
            if (Native.IsWindowVisible(Native.FindWindow("Shell_TrayWnd", null))) return;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(Monitor, ref mi) || mi.rcMonitor.bottom != area.bottom) return;
            int vao = area.bottom - mi.rcWork.bottom;
            if (vao <= 0 || vao > Barra.EspessuraPx + 2) return;
            reservaForcada = true;
            LiberarReserva();
            bool ok = Native.GetMonitorInfo(Monitor, ref mi) && mi.rcWork.bottom == area.bottom;
            Programa.Log("Reserva: sobraram " + vao + " px embaixo de antes; " + (ok ? "devolvidos" : "o Windows não devolveu"));
        }

        public void LiberarReserva()
        {
            if (!reservaForcada) return;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(Monitor, ref mi)) return;
            var r = mi.rcWork;
            r.bottom = area.bottom;
            Native.SystemParametersInfo(0x002F, 0, ref r, 0x2);
            reservaForcada = false;
        }

        // Dock menor quando a janela da frente esta maximizada: a janela ganha o espaco de baixo
        public void Compactar(bool sim)
        {
            if (cfg.EsconderDockMaximizado) { Esconder(sim); return; }
            if (!cfg.EncolherDockMaximizado) return;
            if (sim == compacto || Barra == null) return;
            compacto = sim;
            double fator = (sim ? Math.Min(1.0, cfg.TamanhoIconeMaximizado / tam) : 1.0) * fatorTela;
            var a = new DoubleAnimation(fator, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            encolher.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            encolher.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            Barra.DefinirEspessura(Math.Ceiling(alturaReservada * fator));
            GarantirReserva();
        }

        public void Visivel(bool v)
        {
            if (v) Janela.Show(); else Janela.Hide();
        }

        // Volta a reservar o espaco do dock (ou nao, se ele estiver escondido)
        public void Reservar()
        {
            if (Barra == null) return;
            if (escondido) Barra.Remover(); else Barra.Registrar();
        }

        // Uma janela encaixada (Win+seta) vai ate embaixo, onde o dock esta
        public bool CobertoPor(Native.RECT janela) { return Barra != null && AlcancaODock(janela.bottom, area.bottom, Barra.EspessuraPx); }

        internal static bool AlcancaODock(int baseDaJanela, int baseDoMonitor, int espessura) { return baseDaJanela > baseDoMonitor - espessura; }

        // Como no Mac: com janela maximizada o dock sai da tela, a janela ocupa o espaco de baixo
        // e o dock aparece por cima dela quando o mouse encosta na borda de baixo
        public void Esconder(bool sim)
        {
            if (sim == escondido || Barra == null) return;
            escondido = sim;
            espiando = false;
            if (sim)
            {
                LiberarReserva();
                Barra.Remover();
                Deslizar(false);
                if (vigiaMouse == null)
                {
                    vigiaMouse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    vigiaMouse.Tick += (s, e) => { try { VigiarMouse(); } catch { } };
                }
                vigiaMouse.Start();
            }
            else
            {
                if (vigiaMouse != null) vigiaMouse.Stop();
                Barra.Registrar();
                Deslizar(true);
            }
        }

        void Deslizar(bool mostrar)
        {
            double y = mostrar ? 0 : (alturaReservada + 12) * fatorTela;
            var a = new DoubleAnimation(y, TimeSpan.FromMilliseconds(mostrar ? 160 : 220))
            {
                EasingFunction = new QuadraticEase { EasingMode = mostrar ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            deslize.BeginAnimation(TranslateTransform.YProperty, a);
        }

        void VigiarMouse()
        {
            if (!escondido || !Janela.IsVisible) return;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            bool nesteMonitor = p.x >= area.left && p.x < area.right && p.y >= area.top && p.y < area.bottom;
            if (!espiando)
            {
                // Mouse encostado na borda de baixo deste monitor
                if (nesteMonitor && p.y >= area.bottom - (monitorAbaixo ? 8 : 2) && Mouse.LeftButton != MouseButtonState.Pressed)
                {
                    espiando = true;
                    saiuEm = DateTime.MinValue;
                    Deslizar(true);
                }
                return;
            }
            // Menu do dock aberto: continua visivel
            if (Mouse.Captured != null) { saiuEm = DateTime.MinValue; return; }
            int topoDock = area.bottom - Barra.EspessuraPx - (int)(folga * fatorTela * JanelaUtil.Escala(Janela)) / 2;
            bool perto = nesteMonitor && p.y >= topoDock;
            if (perto) { saiuEm = DateTime.MinValue; return; }
            if (saiuEm == DateTime.MinValue) { saiuEm = DateTime.Now; return; }
            if ((DateTime.Now - saiuEm).TotalMilliseconds < 450) return;
            espiando = false;
            Deslizar(false);
        }
    }
}
