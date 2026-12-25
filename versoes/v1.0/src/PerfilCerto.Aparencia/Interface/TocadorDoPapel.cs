using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace MacShell
{
    /// <summary>
    /// O vídeo do papel animado: um tocador do Windows só (Windows.Media.Playback), desenhado em todas as telas
    /// pelo compositor do Windows. O MediaElement do WPF precisava de um por tela. Medido em 25/12/2026 com duas
    /// telas e um vídeo de 2560x1440: a memória tirada do PC caiu de 862 para 431 MB, e o uso 3D da placa
    /// integrada, de 32% para zero.
    /// </summary>
    sealed class TocadorDoPapel : IDisposable
    {
        [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICompositorDesktopInterop      // windows.ui.composition.interop.h
        {
            [PreserveSig] int CreateDesktopWindowTarget(IntPtr janela, [MarshalAs(UnmanagedType.Bool)] bool porCima, out IntPtr alvo);
        }

        [StructLayout(LayoutKind.Sequential)] struct DispatcherQueueOptions { public int Tamanho, Thread, Apartamento; }
        const int DQTYPE_THREAD_CURRENT = 2, DQTAT_COM_NONE = 0;
        [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(DispatcherQueueOptions opcoes, out IntPtr controlador);

        static IntPtr fila;      // o compositor exige uma fila de avisos na thread; vale até o processo fechar

        readonly Compositor compositor;
        readonly MediaPlayer tocador;
        readonly MediaSource fonte;
        readonly MediaPlayerSurface superficie;
        readonly List<IDisposable> desenhos = new List<IDisposable>();
        readonly Size[] telas;
        volatile bool fechado;

        /// <summary>O Windows não tocou o vídeo (motivo). Vem de outra thread.</summary>
        public event Action<string> Falhou;

        /// <param name="telas">O tamanho de cada tela, em pixels.</param>
        public TocadorDoPapel(string video, IEnumerable<Size> telas)
        {
            this.telas = telas.ToArray();
            if (fila == IntPtr.Zero)
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new DispatcherQueueOptions
                    { Tamanho = Marshal.SizeOf<DispatcherQueueOptions>(), Thread = DQTYPE_THREAD_CURRENT, Apartamento = DQTAT_COM_NONE }, out fila));
            compositor = new Compositor();
            tocador = new MediaPlayer { IsMuted = true, IsLoopingEnabled = true };
            tocador.CommandManager.IsEnabled = false;      // sem as teclas de mídia nem o quadro de "tocando agora" do Windows
            tocador.MediaFailed += (s, e) =>
            {
                if (!fechado) Falhou?.Invoke(e.Error + (e.ExtendedErrorCode != null ? ", " + e.ExtendedErrorCode.Message : ""));
            };
            tocador.MediaOpened += (s, e) => { if (!fechado) AjustarTamanho(); };
            superficie = tocador.GetSurface(compositor);
            fonte = MediaSource.CreateFromUri(new Uri(video));
            tocador.Source = fonte;
        }

        /// <summary>Desenha o vídeo nesta janela, preenchendo-a (o que sobra é cortado).</summary>
        public void DesenharEm(IntPtr janela)
        {
            IntPtr abi;
            Marshal.ThrowExceptionForHR(compositor.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(janela, false, out abi));
            var alvo = DesktopWindowTarget.FromAbi(abi);
            Marshal.Release(abi);                          // FromAbi guarda a referência dele
            var pincel = compositor.CreateSurfaceBrush(superficie.CompositionSurface);
            pincel.Stretch = CompositionStretch.UniformToFill;
            var quadro = compositor.CreateSpriteVisual();
            quadro.RelativeSizeAdjustment = Vector2.One;   // acompanha o tamanho da janela
            quadro.Brush = pincel;
            alvo.Root = quadro;
            desenhos.Add(alvo);
            desenhos.Add(quadro);
            desenhos.Add(pincel);
        }

        public string Tamanho => tocador.PlaybackSession.NaturalVideoWidth == 0 ? "não carregou"
            : tocador.PlaybackSession.NaturalVideoWidth + "x" + tocador.PlaybackSession.NaturalVideoHeight;

        public void Tocar() => tocador.Play();

        public void Pausar() => tocador.Pause();

        // Depois de um tempo parado, o decodificador do Windows pode ter jogado fora os quadros de referência, e
        // continuar dali mostra a imagem quadriculada até o próximo quadro-chave (visto com o tocador do WPF).
        // Buscar a posição atual faz ele decodificar de novo.
        public void Voltar()
        {
            tocador.PlaybackSession.Position = tocador.PlaybackSession.Position;
            tocador.Play();
        }

        void AjustarTamanho()
        {
            var s = tocador.PlaybackSession;
            Size? tamanho = TamanhoDoDesenho(new Size(s.NaturalVideoWidth, s.NaturalVideoHeight), telas);
            if (tamanho != null) tocador.SetSurfaceSize(tamanho.Value);
        }

        /// <summary>O menor tamanho, na proporção do vídeo, que preenche todas as telas; nunca maior que o próprio vídeo.</summary>
        internal static Size? TamanhoDoDesenho(Size video, IEnumerable<Size> telas)
        {
            if (video.Width <= 0 || video.Height <= 0) return null;
            double escala = Math.Min(1, telas.Select(t => Math.Max(t.Width / video.Width, t.Height / video.Height)).DefaultIfEmpty(1).Max());
            return new Size(Math.Round(video.Width * escala), Math.Round(video.Height * escala));
        }

        public void Dispose()
        {
            fechado = true;
            Fechar(tocador);           // primeiro: se o resto falhar, não fica um vídeo tocando escondido
            Fechar(fonte);
            foreach (var d in desenhos) Fechar(d);
            desenhos.Clear();
            Fechar(superficie);
            Fechar(compositor);
        }

        // Com a placa reiniciada, uma parte pode falhar ao fechar; as outras fecham assim mesmo
        static void Fechar(IDisposable parte)
        {
            try { parte.Dispose(); }
            catch (Exception ex) { Programa.Log("Papel animado, fechar " + parte.GetType().Name + ": " + ex.Message); }
        }
    }
}
