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
    class Config
    {
        public bool Escuro = true;
        public bool Animacoes = true;
        public int TamanhoIcone = 48;
        public bool EsconderBarraWindows = true;
        public bool MostrarBateria = true;
        public bool IconesColoridos = false;
        public int MaxIconesBarra = 6;
        public bool Widgets = true;
        public bool TeclaWindowsAbreApps = true;
        public bool EncolherDockMaximizado = true;
        public bool EsconderDockMaximizado = true;
        public bool LogoMonocromatico = true;
        public int TamanhoIconeMaximizado = 32;
        public string PapelAnimado = "";            // vídeo em loop atrás dos ícones (vazio: desligado)
        public bool PapelAnimadoPausaNaBateria = true;

        public static string Arquivo { get { return Path.Combine(Programa.Pasta, "config.txt"); } }

        public static Config Carregar()
        {
            var c = new Config();
            try
            {
                if (!File.Exists(Arquivo))
                {
                    File.WriteAllText(Arquivo,
                        "# Configuracoes do MacShell\r\n" +
                        "# Depois de salvar, clique com o botao direito no dock > Recarregar\r\n\r\n" +
                        "# tema: escuro ou claro\r\ntema=escuro\r\n\r\n" +
                        "# animacoes: sim ou nao (icones crescem ao passar o mouse)\r\nanimacoes=sim\r\n\r\n" +
                        "# tamanho dos icones do dock, de 32 a 72\r\ntamanho_icone=48\r\n\r\n" +
                        "# esconder a barra de tarefas do Windows enquanto o MacShell estiver aberto\r\n" +
                        "esconder_barra_windows=sim\r\n\r\n" +
                        "# mostrar a porcentagem da bateria na barra superior\r\nbateria=sim\r\n\r\n" +
                        "# icones da barra superior coloridos (sim) ou em tons de cinza como no Mac (nao)\r\nicones_coloridos=nao\r\n\r\n" +
                        "# quantos icones de programas em segundo plano aparecem na barra (o resto vai para o botao +)\r\nmax_icones_barra=6\r\n\r\n" +
                        "# widgets de desempenho (CPU, memoria, GPU, disco e rede) na area de trabalho\r\nwidgets=sim\r\n\r\n" +
                        "# tecla Windows sozinha: sim abre o menu de apps do MacShell, nao abre o Iniciar do Windows\r\ntecla_windows_abre_apps=sim\r\n\r\n" +
                        "# encolher o dock quando a janela da frente estiver maximizada, e o tamanho dos icones nesse caso\r\n" +
                        "encolher_dock_maximizado=sim\r\ntamanho_icone_maximizado=32\r\n\r\n" +
                        "# esconder o dock quando a janela da frente estiver maximizada (aparece ao encostar o mouse embaixo)\r\n" +
                        "esconder_dock_maximizado=sim\r\n",
                        new UTF8Encoding(true));
                }
                foreach (var linha in File.ReadAllLines(Arquivo))
                {
                    var l = linha.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    int i = l.IndexOf('=');
                    if (i < 0) continue;
                    string k = l.Substring(0, i).Trim().ToLowerInvariant();
                    string bruto = l.Substring(i + 1).Trim();
                    string v = bruto.ToLowerInvariant();
                    bool sim = v == "sim" || v == "s" || v == "true" || v == "1";
                    if (k == "tema") c.Escuro = v != "claro";
                    else if (k == "animacoes") c.Animacoes = sim;
                    else if (k == "tamanho_icone")
                    {
                        int n;
                        if (int.TryParse(v, out n)) c.TamanhoIcone = Math.Max(32, Math.Min(72, n));
                    }
                    else if (k == "esconder_barra_windows") c.EsconderBarraWindows = sim;
                    else if (k == "bateria") c.MostrarBateria = sim;
                    else if (k == "icones_coloridos") c.IconesColoridos = sim;
                    else if (k == "widgets") c.Widgets = sim;
                    else if (k == "tecla_windows_abre_apps") c.TeclaWindowsAbreApps = sim;
                    else if (k == "encolher_dock_maximizado") c.EncolherDockMaximizado = sim;
                    else if (k == "esconder_dock_maximizado") c.EsconderDockMaximizado = sim;
                    else if (k == "logo_monocromatico") c.LogoMonocromatico = sim;
                    else if (k == "papel_animado") c.PapelAnimado = bruto;
                    else if (k == "papel_animado_bateria") c.PapelAnimadoPausaNaBateria = v != "tocar";
                    else if (k == "tamanho_icone_maximizado")
                    {
                        int n;
                        if (int.TryParse(v, out n)) c.TamanhoIconeMaximizado = Math.Max(24, Math.Min(72, n));
                    }
                    else if (k == "max_icones_barra")
                    {
                        int n;
                        if (int.TryParse(v, out n)) c.MaxIconesBarra = Math.Max(0, Math.Min(20, n));
                    }
                }
            }
            catch (Exception ex) { Programa.Log("Config: " + ex.Message); }
            return c;
        }
    }
}
