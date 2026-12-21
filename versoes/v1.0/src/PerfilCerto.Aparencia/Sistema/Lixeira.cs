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
    // Enviar arquivos para a Lixeira (com opcao de desfazer) e esvaziar
    static class Lixeira
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string raiz, uint flags);

        public static void Enviar(string[] arquivos)
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = 3,                                   // FO_DELETE
                    pFrom = string.Join("\0", arquivos) + "\0\0",
                    fFlags = 0x40 | 0x10                         // FOF_ALLOWUNDO | FOF_NOCONFIRMATION
                };
                SHFileOperation(ref op);
            }
            catch (Exception ex) { Programa.Log("Lixeira: " + ex.Message); }
        }

        public static void Esvaziar()
        {
            try { SHEmptyRecycleBin(IntPtr.Zero, null, 0); }   // o Windows pede confirmacao
            catch (Exception ex) { Programa.Log("Esvaziar: " + ex.Message); }
        }
    }
}
