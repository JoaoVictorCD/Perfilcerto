using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace MacShell
{
    class AppBar
    {
        public const uint TOPO = 1, BASE = 3;
        readonly Window janela;
        readonly IntPtr hwnd;
        readonly uint borda;
        double espessuraDip;
        readonly double folgaDip;
        public readonly uint MsgCallback;
        bool registrado, posicionando, temUltimo;
        Native.RECT ultimo;

        readonly Native.RECT monitor;
        readonly bool reserva;
        /// <summary>Quanto o Windows levou para reservar o espaço (null = esta barra não reserva).</summary>
        public long? ReservaMs { get; private set; }

        public AppBar(Window w, uint borda, double espessuraDip, double folgaDip, string nome, Native.RECT monitor, bool reserva = true)
        {
            // reserva = false: só fica no lugar, sem tirar espaço das outras janelas. Cada mudança no espaço
            // reservado faz o Windows parar todas as janelas por uns 0,65 s (medido em 24/12/2026).
            this.reserva = reserva;
            this.monitor = monitor;
            janela = w;
            hwnd = JanelaUtil.Handle(w);
            this.borda = borda;
            this.espessuraDip = espessuraDip;
            this.folgaDip = folgaDip;
            MsgCallback = Native.RegisterWindowMessage("MacShell_AppBar_" + nome);
        }

        public static Native.APPBARDATA Novo(IntPtr h)
        {
            var d = new Native.APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            d.hWnd = h;
            return d;
        }

        public void Registrar()
        {
            var relogio = Stopwatch.StartNew();
            if (reserva)
            {
                var d = Novo(hwnd);
                d.uCallbackMessage = MsgCallback;
                Native.SHAppBarMessage(0, ref d); // ABM_NEW
            }
            registrado = true;
            temUltimo = false;
            Posicionar();
            if (reserva) ReservaMs = relogio.ElapsedMilliseconds;
        }

        public int EspessuraPx { get { return (int)Math.Round(espessuraDip * JanelaUtil.Escala(janela)); } }

        public void DefinirEspessura(double dip)
        {
            espessuraDip = dip;
            Posicionar();
        }

        public void Remover()
        {
            if (!registrado) return;
            if (!reserva) return;   // nada a devolver, e continua acompanhando a barra do Windows
            var d = Novo(hwnd);
            Native.SHAppBarMessage(1, ref d); // ABM_REMOVE
            registrado = false;
        }

        public void Posicionar()
        {
            if (!registrado || posicionando) return;
            posicionando = true;
            try
            {
                double esc = JanelaUtil.Escala(janela);
                int esp = (int)Math.Round(espessuraDip * esc);
                var d = Novo(hwnd);
                d.uEdge = borda;
                d.rc.left = monitor.left;
                d.rc.right = monitor.right;
                if (borda == TOPO) { d.rc.top = monitor.top; d.rc.bottom = monitor.top + esp; }
                else { d.rc.top = monitor.bottom - esp; d.rc.bottom = monitor.bottom; }
                if (!reserva)
                {
                    int fim = FimDaAreaLivre();
                    d.rc.top = fim - esp;
                    d.rc.bottom = fim;
                    if (temUltimo && d.rc.top == ultimo.top && d.rc.bottom == ultimo.bottom) return;   // chamado a cada segundo
                    ultimo = d.rc;
                    temUltimo = true;
                    Colocar(esc);
                    return;
                }
                var desejado = d.rc;
                Native.SHAppBarMessage(2, ref d); // ABM_QUERYPOS
                if (borda == TOPO) d.rc.bottom = d.rc.top + esp;
                else d.rc.top = d.rc.bottom - esp;
                // Em outros monitores o Windows as vezes devolve uma posicao fora do lugar:
                // se ele empurrou mais que um pouco, fica a posicao que pedimos
                if (Math.Abs(d.rc.top - desejado.top) > 100 || d.rc.left != desejado.left || d.rc.right != desejado.right)
                    d.rc = desejado;

                if (!temUltimo || d.rc.left != ultimo.left || d.rc.top != ultimo.top ||
                    d.rc.right != ultimo.right || d.rc.bottom != ultimo.bottom)
                {
                    var pedido = d.rc;
                    Native.SHAppBarMessage(3, ref d); // ABM_SETPOS
                    // Se o Windows devolver um retangulo invalido ou muito diferente, vale o que pedimos
                    bool estranho = d.rc.bottom - d.rc.top != pedido.bottom - pedido.top || Math.Abs(d.rc.top - pedido.top) > 100;
                    ultimo = estranho ? pedido : d.rc;
                    temUltimo = true;
                }
                Colocar(esc);
            }
            catch (Exception ex) { Programa.Log("AppBar: " + ex.Message); }
            finally { posicionando = false; }
        }

        // Acima da barra de tarefas do Windows, se ela estiver à vista neste monitor
        int FimDaAreaLivre()
        {
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            var meio = new Native.POINT { x = (monitor.left + monitor.right) / 2, y = (monitor.top + monitor.bottom) / 2 };
            return Native.GetMonitorInfo(Native.MonitorFromPoint(meio, 2), ref mi) && mi.rcMonitor.bottom == monitor.bottom
                ? mi.rcWork.bottom : monitor.bottom;
        }

        void Colocar(double esc)
        {
            var r = ultimo;
            int folgaPx = (int)Math.Round(folgaDip * esc);
            int topo = r.top, alt = r.bottom - r.top;
            if (borda == BASE) { topo -= folgaPx; alt += folgaPx; }
            // Posiciona direto em pixels do Windows: funciona igual em monitores com escalas diferentes
            Native.SetWindowPos(hwnd, IntPtr.Zero, r.left, topo, r.right - r.left, alt, 0x0004 | 0x0010); // NOZORDER | NOACTIVATE
        }
    }
}
