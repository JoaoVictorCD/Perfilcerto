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
    static class Teclas
    {
        public static void Combo(params byte[] teclas)
        {
            foreach (var t in teclas) Native.keybd_event(t, 0, t == 0x5B ? 1u : 0u, UIntPtr.Zero);
            for (int i = teclas.Length - 1; i >= 0; i--)
                Native.keybd_event(teclas[i], 0, (teclas[i] == 0x5B ? 1u : 0u) | 2u, UIntPtr.Zero);
        }
        public static void Iniciar() { Combo(0x5B); }
        public static void ConfigRapidas() { Combo(0x5B, 0x41); }   // Win+A
        public static void Notificacoes() { Combo(0x5B, 0x4E); }    // Win+N
        public static void TodasJanelas() { Combo(0x5B, 0x09); }    // Win+Tab
        public static void AreaDeTrabalho() { Combo(0x5B, 0x44); }  // Win+D
    }
}
