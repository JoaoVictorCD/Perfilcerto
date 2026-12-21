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
    class Tema
    {
        public Brush FundoBarra, FundoDock, Borda, Texto, TextoFraco, Destaque, FundoBusca, Selecao, Ponto, Divisor, FundoMenu, FundoWidget, FundoApps, VeuApps;

        static SolidColorBrush B(byte a, byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            x.Freeze();
            return x;
        }

        public static Tema Criar(bool escuro)
        {
            var t = new Tema();
            if (escuro)
            {
                t.FundoBarra = B(0xC0, 0x1C, 0x1C, 0x1E);
                t.Divisor = B(0x70, 0xFF, 0xFF, 0xFF);
                t.FundoMenu = B(0xF5, 0x2B, 0x2B, 0x2E);
                t.FundoWidget = B(0xB8, 0x1E, 0x1E, 0x21);
                t.FundoApps = B(0xD8, 0x10, 0x10, 0x14);
                t.VeuApps = B(0x8C, 0x08, 0x08, 0x0C);
                t.FundoDock = B(0xBF, 0x2A, 0x2A, 0x2E);
                t.Borda = B(0x40, 0xFF, 0xFF, 0xFF);
                t.Texto = B(0xFF, 0xF5, 0xF5, 0xF7);
                t.TextoFraco = B(0xFF, 0xA1, 0xA1, 0xA6);
                t.Destaque = B(0x38, 0xFF, 0xFF, 0xFF);
                t.FundoBusca = B(0xF2, 0x24, 0x24, 0x26);
                t.Ponto = B(0xE6, 0xFF, 0xFF, 0xFF);
            }
            else
            {
                t.FundoBarra = B(0xD0, 0xF5, 0xF5, 0xF7);
                t.Divisor = B(0x55, 0x00, 0x00, 0x00);
                t.FundoMenu = B(0xF8, 0xF7, 0xF7, 0xF9);
                t.FundoWidget = B(0xC7, 0xFA, 0xFA, 0xFC);
                t.FundoApps = B(0xD8, 0xEE, 0xEE, 0xF2);
                t.VeuApps = B(0x80, 0xF5, 0xF5, 0xF7);
                t.FundoDock = B(0xCC, 0xF2, 0xF2, 0xF5);
                t.Borda = B(0x2A, 0x00, 0x00, 0x00);
                t.Texto = B(0xFF, 0x1D, 0x1D, 0x1F);
                t.TextoFraco = B(0xFF, 0x6E, 0x6E, 0x73);
                t.Destaque = B(0x22, 0x00, 0x00, 0x00);
                t.FundoBusca = B(0xF5, 0xF7, 0xF7, 0xF9);
                t.Ponto = B(0xCC, 0x00, 0x00, 0x00);
            }
            t.Selecao = B(0xFF, 0x0A, 0x84, 0xFF);
            return t;
        }
    }
}
