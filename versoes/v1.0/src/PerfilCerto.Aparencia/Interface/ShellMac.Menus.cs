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
    // Menus da barra e ações chamadas pelas janelas
    partial class ShellMac
    {
        // ---- acoes usadas pelas janelas
        public void AbrirBusca() { busca.Alternar(); }

        public void AbrirApps() { if (apps != null) apps.Alternar(Native.MonitorDoMouse()); }

        public void MenuSistema(UIElement alvo)
        {
            var cm = new ContextMenu();
            cm.Items.Add(Mi("Sobre este PC", () => Abrir.Url("ms-settings:about")));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Aplicativos", AbrirApps, cfg.TeclaWindowsAbreApps ? "Win" : null));
            cm.Items.Add(Mi("Configurações do Windows", () => Abrir.Url("ms-settings:"), "Win+I"));
            cm.Items.Add(Mi("Menu Iniciar do Windows", Teclas.Iniciar, "Ctrl+Esc"));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Suspender", Energia.Suspender));
            cm.Items.Add(Mi("Reiniciar...", () => Confirmacao.Perguntar(tema,
                "Tem certeza de que deseja reiniciar o computador agora?", "Reiniciando", "Reiniciar", Energia.Reiniciar)));
            cm.Items.Add(Mi("Desligar...", () => Confirmacao.Perguntar(tema,
                "Tem certeza de que deseja desligar o computador agora?", "Desligando", "Desligar", Energia.Desligar)));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Bloquear tela", Energia.Bloquear, "Win+L"));
            cm.Items.Add(Mi("Encerrar sessão...", () => Confirmacao.Perguntar(tema,
                "Tem certeza de que deseja encerrar a sessão agora?", "Encerrando a sessão", "Encerrar sessão", Energia.Sair)));
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        }

        public static MenuItem Mi(string texto, Action acao, string atalho = null)
        {
            var m = new MenuItem { Header = texto };
            if (atalho != null) m.InputGestureText = atalho;
            m.Click += (s, e) =>
            {
                try { acao(); } catch (Exception ex) { Programa.Log("Menu: " + ex.Message); }
            };
            return m;
        }

        public void AdicionarMenuGeral(ContextMenu cm)
        {
            cm.Items.Add(Mi("Editar apps do Dock...", () => Abrir.Notepad(DockArquivo.Arquivo)));
            cm.Items.Add(Mi("Configurações do MacShell...", () => Abrir.Notepad(Config.Arquivo)));
            cm.Items.Add(Mi(barraWinEscondida ? "Mostrar barra de tarefas do Windows" : "Esconder barra de tarefas do Windows", AlternarBarraWindows));
            if (File.Exists(Janelas.ArquivoOcultos))
                cm.Items.Add(Mi("Mostrar ícones escondidos da barra", () => { Janelas.MostrarOcultos(); AtualizarBandejaAgora(); }));
            cm.Items.Add(Mi("Recarregar", Reiniciar));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Sair do MacShell", () => Application.Current.Shutdown()));
        }

        // As opcoes do MacShell num submenu, para o menu de cada app ficar curto
        public MenuItem SubmenuGeral()
        {
            var sub = new MenuItem { Header = "Opções do MacShell" };
            var temp = new ContextMenu();
            AdicionarMenuGeral(temp);
            var lista = temp.Items.Cast<object>().ToList();
            temp.Items.Clear();
            foreach (var i in lista) sub.Items.Add(i);
            return sub;
        }

        public void MenuGeral(UIElement alvo)
        {
            var cm = new ContextMenu();
            AdicionarMenuGeral(cm);
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        public void MenuApp(UIElement alvo)
        {
            IntPtr h = JanelaAtiva;
            var cm = new ContextMenu();
            if (h != IntPtr.Zero && Native.IsWindow(h))
            {
                bool max = Native.IsZoomed(h);
                cm.Items.Add(Mi("Minimizar", () => Native.PostMessage(h, 0x112, (IntPtr)0xF020, IntPtr.Zero)));
                cm.Items.Add(Mi(max ? "Restaurar tamanho" : "Maximizar",
                    () => Native.PostMessage(h, 0x112, (IntPtr)(max ? 0xF120 : 0xF030), IntPtr.Zero)));
                cm.Items.Add(Mi("Fechar janela", () => Native.PostMessage(h, 0x112, (IntPtr)0xF060, IntPtr.Zero)));
                cm.Items.Add(new Separator());
            }
            cm.Items.Add(Mi("Mostrar todas as janelas", Teclas.TodasJanelas));
            cm.Items.Add(Mi("Mostrar a área de trabalho", Teclas.AreaDeTrabalho));
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        }
    }
}
