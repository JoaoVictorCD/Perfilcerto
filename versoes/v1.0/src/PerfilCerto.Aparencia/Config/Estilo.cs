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
    static class Estilo
    {
        public static readonly FontFamily Fonte = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily FonteIcones = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    }
}
