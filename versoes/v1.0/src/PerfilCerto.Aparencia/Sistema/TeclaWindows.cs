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
    // Fica numa thread so dela: se a tela do MacShell estiver ocupada, o Windows nao desliga o atalho.
    // Soltar a tecla Windows sozinha abre o menu de apps; com outra tecla ou um clique no meio, nao.
    class TeclaWindows
    {
        readonly Action aoTocar;
        readonly Dispatcher tela;
        Native.LowLevelProc procTeclado, procMouse;
        IntPtr ganchoTeclado, ganchoMouse;
        uint idThread;
        bool winPressionado, outraAcao;
        uint ultimoWin;

        public TeclaWindows(Action aoTocar)
        {
            this.aoTocar = aoTocar;
            tela = Dispatcher.CurrentDispatcher;
        }

        public void Iniciar()
        {
            var t = new Thread(Laco) { IsBackground = true, Name = "Tecla Windows", Priority = ThreadPriority.AboveNormal };
            t.Start();
        }

        public void Parar()
        {
            if (idThread != 0) Native.PostThreadMessage(idThread, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        }

        void Laco()
        {
            idThread = Native.GetCurrentThreadId();
            procTeclado = AoTeclar;
            procMouse = AoMouse;
            ganchoTeclado = Native.SetWindowsHookEx(13, procTeclado, Native.GetModuleHandle(null), 0); // WH_KEYBOARD_LL
            if (ganchoTeclado == IntPtr.Zero) { Programa.Log("Nao deu para capturar a tecla Windows"); return; }
            Native.MSG m;
            while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
            SoltarMouse();
            Native.UnhookWindowsHookEx(ganchoTeclado);
        }

        // O mouse so e observado enquanto a tecla Windows esta apertada
        void OuvirMouse()
        {
            if (ganchoMouse == IntPtr.Zero)
                ganchoMouse = Native.SetWindowsHookEx(14, procMouse, Native.GetModuleHandle(null), 0); // WH_MOUSE_LL
        }

        void SoltarMouse()
        {
            if (ganchoMouse == IntPtr.Zero) return;
            Native.UnhookWindowsHookEx(ganchoMouse);
            ganchoMouse = IntPtr.Zero;
        }

        IntPtr AoMouse(int codigo, IntPtr w, IntPtr l)
        {
            if (codigo >= 0)
            {
                int msg = w.ToInt32();
                // botoes esquerdo, direito, do meio, laterais e rodinha
                if (msg == 0x201 || msg == 0x204 || msg == 0x207 || msg == 0x20B || msg == 0x20A || msg == 0x20E) outraAcao = true;
            }
            return Native.CallNextHookEx(ganchoMouse, codigo, w, l);
        }

        IntPtr AoTeclar(int codigo, IntPtr w, IntPtr l)
        {
            try
            {
                if (codigo >= 0)
                {
                    var k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(Native.KBDLLHOOKSTRUCT));
                    if ((k.flags & 0x10) == 0) // ignora teclas simuladas (inclusive as do proprio MacShell)
                    {
                        int msg = w.ToInt32();
                        bool desce = msg == 0x100 || msg == 0x104;
                        bool sobe = msg == 0x101 || msg == 0x105;
                        bool ehWin = k.vkCode == 0x5B || k.vkCode == 0x5C;
                        if (ehWin)
                        {
                            // Segurar a tecla repete o "desce"; um intervalo grande indica que o "sobe"
                            // se perdeu (por exemplo no Win+L) e que esta e uma nova pressao
                            bool nova = !winPressionado || k.time - ultimoWin > 1000;
                            if (desce)
                            {
                                if (nova) { winPressionado = true; outraAcao = false; OuvirMouse(); }
                                ultimoWin = k.time;
                            }
                            else if (sobe && winPressionado)
                            {
                                winPressionado = false;
                                SoltarMouse();
                                if (!outraAcao)
                                {
                                    // Uma tecla "neutra" antes de soltar impede o Iniciar de abrir
                                    Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                                    Native.keybd_event(0xE8, 0, 2, UIntPtr.Zero);
                                    tela.BeginInvoke(aoTocar);
                                }
                            }
                        }
                        else if (desce && winPressionado) outraAcao = true;
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(ganchoTeclado, codigo, w, l);
        }
    }
}
