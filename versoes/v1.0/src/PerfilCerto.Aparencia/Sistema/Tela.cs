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
    class Tela
    {
        public IntPtr H;
        public Native.RECT Area, Trabalho;
        public bool Principal;

        // Todos os monitores, com o principal primeiro
        public static List<Tela> Listar()
        {
            var lista = new List<Tela>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                if (Native.GetMonitorInfo(m, ref mi))
                    lista.Add(new Tela { H = m, Area = mi.rcMonitor, Trabalho = mi.rcWork, Principal = (mi.dwFlags & 1) != 0 });
                return true;
            }, IntPtr.Zero);
            return lista.OrderByDescending(x => x.Principal).ThenBy(x => x.Area.left).ToList();
        }
    }
}
