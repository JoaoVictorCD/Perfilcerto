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

        public AppBar(Window w, uint borda, double espessuraDip, double folgaDip, string nome, Native.RECT monitor)
        {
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
            var d = Novo(hwnd);
            d.uCallbackMessage = MsgCallback;
            Native.SHAppBarMessage(0, ref d); // ABM_NEW
            registrado = true;
            temUltimo = false;
            Posicionar();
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
                var r = ultimo;
                int folgaPx = (int)Math.Round(folgaDip * esc);
                int topo = r.top, alt = r.bottom - r.top;
                if (borda == BASE) { topo -= folgaPx; alt += folgaPx; }
                // Posiciona direto em pixels do Windows: funciona igual em monitores com escalas diferentes
                Native.SetWindowPos(hwnd, IntPtr.Zero, r.left, topo, r.right - r.left, alt, 0x0004 | 0x0010); // NOZORDER | NOACTIVATE
            }
            catch (Exception ex) { Programa.Log("AppBar: " + ex.Message); }
            finally { posicionando = false; }
        }
    }
}
