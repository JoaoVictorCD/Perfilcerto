using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MacShell
{
    // O papel animado roda num processo próprio (o mesmo .exe com "--aparencia --papel"), que fecha
    // enquanto um jogo estiver aberto ou quando ninguém vê a área de trabalho há alguns minutos. Fechar o vídeo dentro da barra não devolve a memória: o Windows
    // prendia de 500 a 1.100 MB, mais a cada reabertura (medido em 23/12/2026). O fim do processo devolve tudo.
    // A barra manda uma linha com o canto do monitor em tela cheia ("0,0", vazia se nenhum). O fim da
    // entrada fecha o processo: vale também se a barra cair, então ele nunca fica sozinho.
    sealed class ProcessoDoPapel
    {
        public const string Modo = "--papel";
        const string PausarNaBateria = "pausar-na-bateria", TocarNaBateria = "tocar-na-bateria",
                     AbaixoDaBarra = "abaixo-da-barra", TelaInteira = "tela-inteira";
        const string FecharAgora = "fechar";      // sem regravar o papel de parede do Windows

        // Depois do jogo: tempo de a abertura dele dar lugar à janela do jogo, sem abrir o vídeo no meio
        internal static readonly TimeSpan EsperaDepoisDoJogo = TimeSpan.FromSeconds(3);
        // Todas as telas cobertas por este tempo: fecha. Curto demais, o papel comum apareceria toda hora na volta
        internal static readonly TimeSpan TempoCobertoParaFechar = TimeSpan.FromMinutes(3);
        internal static readonly TimeSpan PrimeiraEsperaDeFalha = TimeSpan.FromSeconds(5);
        internal const int MaximoDeFalhas = 5;
        // Aberto há mais que isto, uma queda não se soma às anteriores
        internal static readonly TimeSpan TempoQueZeraAsFalhas = TimeSpan.FromMinutes(10);
        internal const int EsperaParaFecharMs = 3000;
        const int EsperaDoFimForcadoMs = 2000, PrazoParaSairMs = 5000;
        const int NaoIniciou = 1, NaoSaiuSozinho = 2;      // códigos de saída do processo do vídeo

        readonly Func<Process> abrir;
        readonly Func<DateTime> agora;
        Process filho;
        string jogo;                 // o programa do jogo aberto, ou null
        string ultimaLinha;
        DateTime? cobertoDesde;      // todas as telas cobertas desde então, ou null
        DateTime podeAbrirEm, abertoEm = DateTime.MinValue;
        int falhas;
        bool parado;

        public ProcessoDoPapel(string video, bool pausarNaBateria, bool abaixoDaBarra) : this(() => Abrir(video, pausarNaBateria, abaixoDaBarra), () => DateTime.UtcNow)
        {
            if (!File.Exists(video))
            {
                Programa.Log("Papel animado: o vídeo não existe: " + video);
                parado = true;
            }
        }

        // Para o teste: outro programa no lugar do vídeo e um relógio de mentira
        internal ProcessoDoPapel(Func<Process> abrir, Func<DateTime> agora)
        {
            this.abrir = abrir;
            this.agora = agora;
            podeAbrirEm = agora() + EsperaDepoisDoJogo;     // a barra pode ter aberto com um jogo aberto: ela confere antes disso
        }

        internal Process Filho => filho;

        /// <summary>O número do processo do vídeo, ou 0.</summary>
        public uint Pid => filho != null ? (uint)filho.Id : 0;

        static Process Abrir(string video, bool pausarNaBateria, bool abaixoDaBarra)
        {
            var info = new ProcessStartInfo(Programa.Exe) { UseShellExecute = false, RedirectStandardInput = true };
            foreach (string a in new[] { Programa.Modo, Modo, video, pausarNaBateria ? PausarNaBateria : TocarNaBateria, abaixoDaBarra ? AbaixoDaBarra : TelaInteira }) info.ArgumentList.Add(a);
            return Process.Start(info);
        }

        /// <summary>
        /// A cada segundo, pela barra: abre o processo quando pode, avisa qual monitor está em tela cheia
        /// e fecha se todas as telas estão cobertas há alguns minutos.
        /// </summary>
        public void Atualizar(IntPtr monitorTelaCheia, bool tudoCoberto)
        {
            if (parado || jogo != null) return;
            if (!tudoCoberto) cobertoDesde = null;
            else if (cobertoDesde == null) cobertoDesde = agora();
            if (filho != null && filho.HasExited) AoCair("código " + filho.ExitCode);
            if (filho == null)
            {
                if (parado || tudoCoberto || agora() < podeAbrirEm) return;
                try { filho = abrir(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { AoCair(ex.Message); return; }
                abertoEm = agora();
                ultimaLinha = null;
            }
            if (tudoCoberto && agora() - cobertoDesde >= TempoCobertoParaFechar)
            {
                Programa.Log("Papel animado: todas as telas cobertas há " + TempoCobertoParaFechar.TotalMinutes + " min, vídeo fechado");
                Fechar();
                return;
            }
            Mandar(CantoDoMonitor(monitorTelaCheia));
        }

        /// <summary>Um jogo abriu (fecha o vídeo e libera a memória) ou fechou (Atualizar abre de novo).</summary>
        public void DefinirJogo(string programa)
        {
            if (programa == jogo) return;
            jogo = programa;
            Programa.Log("Papel animado: " + (jogo != null ? "jogo aberto, vídeo fechado: " + Path.GetFileName(jogo) : "jogo fechado"));
            if (jogo == null) { podeAbrirEm = agora() + EsperaDepoisDoJogo; return; }
            falhas = 0;
            Fechar();
        }

        void Fechar()
        {
            if (filho == null) return;
            EsquecerFalhasAntigas();
            Mandar(FecharAgora);
            Process saindo = filho;
            filho = null;
            Task.Run(() => Encerrar(saindo));     // sem segurar a barra
        }

        /// <summary>A barra está fechando: espera o vídeo fechar, para o arquivo dele e o .exe ficarem livres.</summary>
        public void Parar()
        {
            parado = true;
            if (filho == null) return;
            Encerrar(filho);
            filho = null;
        }

        void AoCair(string motivo)
        {
            if (filho != null)
            {
                EsquecerFalhasAntigas();
                filho.Dispose();
            }
            filho = null;
            falhas++;
            parado = falhas >= MaximoDeFalhas;
            podeAbrirEm = agora() + PrimeiraEsperaDeFalha * (1 << (falhas - 1));
            Programa.Log("Papel animado: o processo do vídeo fechou sozinho (" + motivo + ")" +
                         (parado ? "; desisti depois de " + falhas + " vezes. Recarregue a barra para tentar de novo" : ""));
        }

        void EsquecerFalhasAntigas()
        {
            if (agora() - abertoEm > TempoQueZeraAsFalhas) falhas = 0;
        }

        void Mandar(string linha)
        {
            if (linha == ultimaLinha) return;
            try
            {
                filho.StandardInput.WriteLine(linha);
                filho.StandardInput.Flush();
                ultimaLinha = linha;
            }
            catch (IOException ex) { Programa.Log("Papel animado, aviso ao processo do vídeo: " + ex.Message); }   // caiu agora: a próxima verificação reabre
        }

        static void Encerrar(Process p)
        {
            using (p)
            {
                try { p.StandardInput.Close(); }
                catch (IOException) { }           // já fechou do outro lado
                try
                {
                    if (p.WaitForExit(EsperaParaFecharMs)) return;
                    p.Kill();
                    bool saiu = p.WaitForExit(EsperaDoFimForcadoMs);
                    Programa.Log("Papel animado: o processo do vídeo não fechou ao pedido; " + (saiu ? "encerrado" : "e também não encerrou à força"));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Programa.Log("Papel animado, encerrar o processo do vídeo: " + ex.Message);
                }
            }
        }

        static string CantoDoMonitor(IntPtr monitor)
        {
            var t = monitor == IntPtr.Zero ? null : Tela.Listar().FirstOrDefault(x => x.H == monitor);
            return t == null ? "" : t.Area.left + "," + t.Area.top;
        }

        static IntPtr MonitorDoCanto(string canto)
        {
            var t = canto.Length == 0 ? null : Tela.Listar().FirstOrDefault(x => x.Area.left + "," + x.Area.top == canto);
            return t == null ? IntPtr.Zero : t.H;
        }

        /// <summary>O processo do vídeo: "--aparencia --papel (vídeo) (na bateria) (lugar na tela)". Quem chama precisa ser [STAThread].</summary>
        public static int Rodar(string video, string naBateria, string lugar)
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (System.ComponentModel.Win32Exception) { }      // só deixa de ceder a vez aos outros programas
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) => { Programa.Log("Papel animado: " + e.Exception); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Programa.Log("Papel animado: " + e.ExceptionObject);
            var papel = new PapelAnimado(video, naBateria == PausarNaBateria, lugar == AbaixoDaBarra);
            // Vídeo que não abre ou placa que reiniciou: sai com erro, e a barra tenta de novo, com espera e limite
            papel.Falhou += () =>
            {
                new Thread(() => SairNoPrazo(NaoIniciou)) { IsBackground = true, Name = "papel-saida" }.Start();
                app.Dispatcher.BeginInvoke(new Action(() => { try { papel.Parar(false); } finally { app.Shutdown(NaoIniciou); } }));
            };
            string canto = "";
            app.Startup += (s, e) =>
            {
                // Antes de tudo: se o resto falhar, o processo ainda fecha junto com a barra
                new Thread(() => Ouvir(app.Dispatcher, linha => canto = linha, fim => { try { papel.Parar(fim); } finally { app.Shutdown(); } }))
                    { IsBackground = true, Name = "papel-avisos" }.Start();
                CanalPerfilCerto.Iniciar();       // perfil Economia e testes também pausam
                try { papel.Iniciar(); }
                catch (Exception ex)              // sai com erro, para a barra contar a falha
                {
                    Programa.Log("Papel animado: " + ex);
                    app.Shutdown(NaoIniciou);
                    return;
                }
                var relogio = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                relogio.Tick += (s2, e2) => papel.Atualizar(MonitorDoCanto(canto));
                relogio.Start();                  // para com o processo
            };
            return app.Run();
        }

        // Até a barra fechar a entrada (ou cair). O papel do Windows só é regravado quando a barra fecha.
        static void Ouvir(Dispatcher tela, Action<string> aoReceber, Action<bool> aoTerminar)
        {
            bool semRegravar = false;
            try
            {
                using (var entrada = new StreamReader(Console.OpenStandardInput()))
                {
                    string linha;
                    while ((linha = entrada.ReadLine()) != null)
                    {
                        if (linha == FecharAgora) { semRegravar = true; break; }
                        string recebida = linha;
                        tela.BeginInvoke(() => aoReceber(recebida));
                    }
                }
            }
            catch (IOException ex) { Programa.Log("Papel animado, avisos da barra: " + ex.Message); }
            tela.BeginInvoke(() => aoTerminar(!semRegravar));
            SairNoPrazo(NaoSaiuSozinho);
        }

        // A thread da tela travou: sai assim mesmo, porque a barra pode já não existir para encerrar
        static void SairNoPrazo(int codigo)
        {
            Thread.Sleep(PrazoParaSairMs);
            Programa.Log("Papel animado: o processo do vídeo não terminou em " + PrazoParaSairMs / 1000 + " s; encerrando");
            Environment.Exit(codigo);
        }
    }
}
