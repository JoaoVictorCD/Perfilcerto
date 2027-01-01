using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Threading;

namespace MacShell
{
    /// <summary>
    /// Quanto cada etapa da abertura da barra demora e, depois dela, as paradas dos primeiros segundos. Vai para o
    /// macshell.log: em 31/12/2026 a barra ficou 3,7 s sem responder ao abrir, e uma cópia fora da tela levou só 1,3 s.
    /// </summary>
    sealed class EtapasDaAbertura
    {
        const int VigiarPorMs = 10000, IntervaloMs = 50;
        internal const int ParadaMinimaMs = 100;          // menos que isso não se percebe

        readonly Func<long> agoraMs;
        readonly List<string> etapas = new List<string>();
        readonly List<string> paradas = new List<string>();
        long ultima;

        public EtapasDaAbertura() : this(Cronometro()) { }

        /// <summary>Para o teste: um relógio de mentira.</summary>
        internal EtapasDaAbertura(Func<long> agoraMs) { this.agoraMs = agoraMs; }

        static Func<long> Cronometro()
        {
            var relogio = Stopwatch.StartNew();
            return () => relogio.ElapsedMilliseconds;
        }

        /// <summary>O tempo desde a etapa anterior foi gasto nesta.</summary>
        public void Marcar(string etapa)
        {
            long agora = agoraMs();
            etapas.Add(etapa + " " + (agora - ultima) + " ms");
            ultima = agora;
        }

        public string Texto { get { return "Abertura em " + ultima + " ms: " + string.Join(", ", etapas); } }

        /// <summary>Há quanto tempo o processo existe: os tempos daqui só contam depois do início do .NET.</summary>
        static long IdadeDoProcessoMs()
        {
            using (var p = Process.GetCurrentProcess()) return (long)(DateTime.Now - p.StartTime).TotalMilliseconds;
        }

        /// <summary>A thread da tela voltou a atender agora; devia ter voltado um intervalo depois da vez anterior.</summary>
        internal void Conferir(int intervaloMs)
        {
            long agora = agoraMs(), parada = agora - ultima - intervaloMs;
            if (parada >= ParadaMinimaMs) paradas.Add(parada + " ms aos " + agora + " ms");
            ultima = agora;
        }

        internal string TextoDasParadas
        {
            get { return "Depois de abrir: " + (paradas.Count == 0 ? "nenhuma parada" : paradas.Count + " parada(s): " + string.Join(", ", paradas)); }
        }

        /// <summary>Registra as etapas quando a tela ficar livre e acompanha as paradas por mais alguns segundos.</summary>
        public void Registrar()
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
            {
                Marcar("até ficar livre");
                Programa.Log(Texto + " (processo aberto há " + IdadeDoProcessoMs() + " ms)");
                Vigiar();
            }), DispatcherPriority.ApplicationIdle);
        }

        void Vigiar()
        {
            long fim = agoraMs() + VigiarPorMs;
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(IntervaloMs) };
            t.Tick += (s, e) =>
            {
                Conferir(IntervaloMs);
                if (agoraMs() < fim) return;
                t.Stop();
                Programa.Log(TextoDasParadas);
            };
            t.Start();
        }
    }
}
