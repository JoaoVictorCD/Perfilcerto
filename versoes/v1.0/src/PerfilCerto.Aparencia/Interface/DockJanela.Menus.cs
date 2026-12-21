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
    // Clique e menu de cada ícone do dock: ativar, abrir, ir para uma janela, fechar
    partial class DockJanela
    {
        List<IntPtr> JanelasDe(Func<JanelaAberta, bool> filtro)
        {
            return Janelas.Listar(meuPid).Where(filtro).Select(j => j.H).ToList();
        }

        void AtivarOuAbrir(ItemDock it, ItemVisual v, FrameworkElement ancora)
        {
            string caminho = it.Caminho;
            var hs = JanelasDe(j => Janelas.Corresponde(caminho, j.Caminho));
            if (hs.Count > 1)
            {
                // Varias janelas: mostra as miniaturas para escolher qual abrir
                string nome = File.Exists(caminho) ? Janelas.NomeDoExe(caminho) : it.Nome;
                SeletorJanelas.Alternar(ancora, Monitor, tema, nome, caminho, hs);
            }
            else if (hs.Count == 1) Janelas.Ciclar(hs);
            else
            {
                Abrir.Executar(caminho);
                if (!EhLixeira(caminho)) Pular(v, 3);
            }
        }

        // No topo do menu: as janelas abertas do app, para ir direto em uma delas
        void AdicionarJanelas(ContextMenu cm, List<IntPtr> hs, string nomeApp)
        {
            if (hs.Count == 0) return;
            IntPtr frente = Native.GetForegroundWindow();
            foreach (var h in hs)
            {
                var hh = h;
                string titulo = TituloCurto(Native.Titulo(hh), nomeApp);
                var mi = ShellMac.Mi(titulo, () =>
                {
                    if (Native.IsIconic(hh)) Native.ShowWindow(hh, 9);
                    Native.SetForegroundWindow(hh);
                });
                if (Native.IsIconic(hh)) mi.Opacity = 0.6;   // minimizada
                // Marca a janela que esta na frente, como no Mac
                mi.Icon = new TextBlock { Text = hh == frente ? "\u2713" : "", Width = 12, FontFamily = Estilo.Fonte };
                cm.Items.Add(mi);
            }
            cm.Items.Add(new Separator());
        }

        // "Documentos - Explorador de Arquivos" vira "Documentos"
        internal static string TituloCurto(string titulo, string nomeApp)
        {
            if (string.IsNullOrEmpty(titulo)) return nomeApp ?? "Janela";
            if (!string.IsNullOrEmpty(nomeApp))
            {
                foreach (var sep in new[] { " \u2013 ", " \u2014 ", " - " })
                {
                    string fim = sep + nomeApp;
                    if (titulo.EndsWith(fim, StringComparison.OrdinalIgnoreCase) && titulo.Length > fim.Length)
                    {
                        titulo = titulo.Substring(0, titulo.Length - fim.Length);
                        break;
                    }
                }
            }
            return titulo.Length > 60 ? titulo.Substring(0, 57) + "..." : titulo;
        }

        void FecharTodas(List<IntPtr> hs)
        {
            foreach (var h in hs) Native.PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }

        void MenuDoFixado(ItemDock it, UIElement alvo)
        {
            var cm = new ContextMenu();
            var hs = JanelasDe(j => Janelas.Corresponde(it.Caminho, j.Caminho));
            string nomeExe = File.Exists(it.Caminho) ? Janelas.NomeDoExe(it.Caminho) : it.Nome;
            AdicionarJanelas(cm, hs, nomeExe);
            cm.Items.Add(ShellMac.Mi(EhLixeira(it.Caminho) ? "Abrir Lixeira" : "Abrir nova janela", () => Abrir.Executar(it.Caminho)));
            if (hs.Count > 0)
                cm.Items.Add(ShellMac.Mi(hs.Count > 1 ? "Fechar as " + hs.Count + " janelas" : "Fechar janela", () => FecharTodas(hs)));
            if (File.Exists(it.Caminho))
                cm.Items.Add(ShellMac.Mi("Mostrar na pasta", () => Process.Start("explorer.exe", "/select,\"" + it.Caminho + "\"")));
            if (EhLixeira(it.Caminho))
                cm.Items.Add(ShellMac.Mi("Esvaziar Lixeira...", Lixeira.Esvaziar));
            cm.Items.Add(ShellMac.Mi("Remover do Dock", () => { DockArquivo.Remover(it.Caminho); shell.RecarregarDock(); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(shell.SubmenuGeral());
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Top;
            cm.IsOpen = true;
        }

        void MenuDoAberto(string nome, string caminho, string chave, UIElement alvo)
        {
            var cm = new ContextMenu();
            var hs = JanelasDe(j => j.Chave == chave);
            AdicionarJanelas(cm, hs, nome);
            if (caminho != null)
            {
                cm.Items.Add(ShellMac.Mi("Abrir nova janela", () => Abrir.Executar(caminho)));
                cm.Items.Add(ShellMac.Mi("Manter no Dock", () => { DockArquivo.Adicionar(nome, caminho); shell.RecarregarDock(); }));
            }
            cm.Items.Add(ShellMac.Mi(hs.Count > 1 ? "Fechar as " + hs.Count + " janelas" : "Fechar janela", () => FecharTodas(hs)));
            cm.Items.Add(new Separator());
            cm.Items.Add(shell.SubmenuGeral());
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Top;
            cm.IsOpen = true;
        }
    }
}
