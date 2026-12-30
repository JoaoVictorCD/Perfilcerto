using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

namespace MacShell
{
    // Reconhece um jogo aberto pelo programa da janela, mesmo minimizado ou fora da frente. Vale o que o
    // Windows já marcou como jogo e o que está nas pastas de jogos das lojas. Um jogo que escape dos dois
    // ainda pausa o papel animado quando fica em tela cheia (ShellMac.VerificarTelaCheia). Outros programas
    // instalados na pasta de uma loja (o Blender pela Steam, por exemplo) contam como jogo.
    class Jogos
    {
        // Onde a Barra de Jogo do Windows guarda os jogos que reconheceu. Não documentado pela Microsoft
        // (visto no Windows 11, 23/12/2026): se sumir, restam as pastas das lojas e a tela cheia.
        const string ListaDoWindows = @"System\GameConfigStore\Children";
        // O Windows só acrescenta um jogo à lista depois de aberto: relê de vez em quando
        static readonly TimeSpan ValidadeDaLista = TimeSpan.FromMinutes(1);

        static readonly string[] PastasDasLojas =
        {
            @"\steamapps\common\", @"\Epic Games\", @"\Ubisoft Game Launcher\games\",
        };

        // Ficam nas mesmas pastas, mas não são jogos
        static readonly HashSet<string> NaoSaoJogos = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "wallpaper_engine", "Steamworks Shared", "Launcher", "DirectXRedist", "GameInputRedist",
        };

        readonly Func<HashSet<string>> lerLista;
        readonly Func<JanelaAberta, bool> continuaAberta;
        JanelaAberta atual;
        HashSet<string> doWindows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime lidaEm = DateTime.MinValue;
        bool falhaRegistrada;

        public Jogos() : this(LerListaDoWindows, ContinuaAberta) { }

        internal Jogos(Func<HashSet<string>> lerLista, Func<JanelaAberta, bool> continuaAberta)
        {
            this.lerLista = lerLista;
            this.continuaAberta = continuaAberta;
        }

        // O programa do jogo aberto, ou null. O jogo já achado vale até a janela dele fechar: em outra área
        // de trabalho virtual ele sai da lista de janelas, mas continua aberto.
        public string Aberto(IEnumerable<JanelaAberta> janelas)
        {
            if (atual != null && continuaAberta(atual)) return atual.Caminho;
            AtualizarLista();
            atual = janelas.FirstOrDefault(j => EhJogo(j.Caminho, doWindows));
            return atual?.Caminho;
        }

        // Só este programa, sem a memória do Aberto: um jogo minimizado não esconde o que está na frente
        public bool Reconhece(string exe)
        {
            AtualizarLista();
            return EhJogo(exe, doWindows);
        }

        // O caminho confere que o Windows não deu o mesmo número de janela a outro programa
        static bool ContinuaAberta(JanelaAberta j) =>
            Native.IsWindowVisible(j.H) && string.Equals(Janelas.CaminhoDaJanela(j.H), j.Caminho, StringComparison.OrdinalIgnoreCase);

        void AtualizarLista()
        {
            if (DateTime.UtcNow - lidaEm < ValidadeDaLista && DateTime.UtcNow >= lidaEm) return;
            lidaEm = DateTime.UtcNow;
            try { doWindows = lerLista(); }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
            {
                // fica a lista anterior
                if (!falhaRegistrada) Programa.Log("Jogos: não li a lista do Windows: " + ex.Message);
                falhaRegistrada = true;
            }
        }

        internal static bool EhJogo(string exe, ISet<string> doWindows)
        {
            if (string.IsNullOrEmpty(exe)) return false;
            foreach (string loja in PastasDasLojas)
            {
                int i = exe.IndexOf(loja, StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                string[] partes = exe.Substring(i + loja.Length).Split('\\');
                return partes.Length > 1 && !NaoSaoJogos.Contains(partes[0]);
            }
            return doWindows.Contains(exe);
        }

        static HashSet<string> LerListaDoWindows()
        {
            var lista = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var raiz = Registry.CurrentUser.OpenSubKey(ListaDoWindows))
            {
                if (raiz == null) return lista;
                foreach (string nome in raiz.GetSubKeyNames())
                    using (var jogo = raiz.OpenSubKey(nome))
                        if (jogo != null && jogo.GetValue("MatchedExeFullPath") is string exe && exe.Length > 0) lista.Add(exe);
            }
            return lista;
        }
    }
}
