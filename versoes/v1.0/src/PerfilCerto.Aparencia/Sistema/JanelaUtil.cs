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
    static class JanelaUtil
    {
        public static IntPtr Handle(Window w) { return new WindowInteropHelper(w).EnsureHandle(); }

        // Nao rouba o foco ao clicar e nao aparece no Alt+Tab
        public static void SemAtivacao(Window w)
        {
            IntPtr h = Handle(w);
            int ex = Native.GetWindowLong(h, -20);
            Native.SetWindowLong(h, -20, ex | 0x08000000 | 0x00000080);
        }

        // Cantos arredondados e borda clara ou escura, desenhados pelo próprio Windows 11
        public static void BordaDoWindows11(IntPtr h, bool escuro)
        {
            try { int canto = 2; Native.DwmSetWindowAttribute(h, 33, ref canto, 4); } catch { }   // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
            try { int sim = escuro ? 1 : 0; Native.DwmSetWindowAttribute(h, 20, ref sim, 4); } catch { }   // DWMWA_USE_IMMERSIVE_DARK_MODE
        }

        public static double Escala(Window w)
        {
            try
            {
                var src = HwndSource.FromHwnd(Handle(w));
                if (src != null && src.CompositionTarget != null) return src.CompositionTarget.TransformToDevice.M11;
            }
            catch { }
            return 1.0;
        }

        public static Window Nova(string titulo, Brush fundo)
        {
            var w = new Window();
            w.Title = titulo;
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = fundo;
            w.Topmost = true;
            w.ShowInTaskbar = false;
            w.ResizeMode = ResizeMode.NoResize;
            w.ShowActivated = false;
            w.UseLayoutRounding = true;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            return w;
        }
    }
}
