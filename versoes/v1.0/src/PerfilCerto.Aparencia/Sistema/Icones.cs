using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    static class Icones
    {
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource Obter(string caminho, int px)
        {
            string chave = px + "|" + caminho;
            ImageSource img;
            if (cache.TryGetValue(chave, out img)) return img;
            img = Carregar(caminho, px);
            cache[chave] = img;
            return img;
        }

        /// <summary>Já se buscou este ícone? <paramref name="img"/> null = o Windows não tem um para ele.</summary>
        public static bool JaBuscado(string caminho, int px, out ImageSource img)
        {
            return cache.TryGetValue(px + "|" + caminho, out img);
        }

        /// <summary>
        /// Busca os ícones em outra thread e entrega um a um na thread de quem chamou, quando ela estiver ociosa.
        /// O Windows leva uns 30 ms em cada um: na thread da tela, a barra e o dock engasgavam (4 s para 135 apps, medido em 30/12/2026).
        /// </summary>
        /// <param name="pronto">Recebe a posição em <paramref name="caminhos"/> e o ícone (null = o Windows não deu).</param>
        /// <param name="fim">Roda sempre, depois do último.</param>
        public static void ObterEmSegundoPlano(IList<string> caminhos, int px, Action<int, ImageSource> pronto, Action fim)
        {
            var tela = Dispatcher.CurrentDispatcher;
            var t = new Thread(() =>
            {
                try
                {
                    for (int i = 0; i < caminhos.Count && !tela.HasShutdownStarted; i++)
                    {
                        int n = i;
                        var img = Carregar(caminhos[n], px);       // já vem congelada: pode mudar de thread
                        tela.BeginInvoke(new Action(() =>
                        {
                            cache[px + "|" + caminhos[n]] = img;   // o cache é só da thread da tela
                            pronto(n, img);
                        }), DispatcherPriority.ApplicationIdle);
                    }
                }
                finally { tela.BeginInvoke(fim, DispatcherPriority.ApplicationIdle); }
            });
            t.SetApartmentState(ApartmentState.STA);               // as extensões de ícone do Windows exigem
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        static ImageSource Carregar(string caminho, int px)
        {
            return Carregar(() => DoShell(caminho, px, px, 0x4));   // SIIGBF_ICONONLY
        }

        // Duas threads pedindo o mesmo ícone logo na primeira busca do processo: o Windows devolve vazio para uma delas
        // (29 de 30 vezes, em 31/12/2026). A segunda tentativa resolveu em todas; sem ela, o app ficaria só com a letra.
        internal static ImageSource Carregar(Func<ImageSource> buscar)
        {
            try { return buscar() ?? buscar(); }
            catch { return null; }   // o arquivo não existe ou não tem ícone: fica a letra
        }

        /// <summary>A miniatura que o Explorador mostra para o arquivo (serve para vídeos). Também usada pela
        /// galeria de papéis de parede do PerfilCerto. Lança exceção se o Windows não souber gerar.</summary>
        internal static BitmapSource Miniatura(string caminho, int largura, int altura)
        {
            return DoShell(caminho, largura, altura, 0);   // SIIGBF_RESIZETOFIT
        }

        static BitmapSource DoShell(string caminho, int largura, int altura, int flags)
        {
            IShellItemImageFactory fab;
            Native.SHCreateItemFromParsingName(caminho, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out fab);
            IntPtr hbm = IntPtr.Zero;
            try
            {
                var tam = new Native.SIZE();
                tam.cx = largura;
                tam.cy = altura;
                int hr = fab.GetImage(tam, flags, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                return ParaImagem(hbm);
            }
            finally
            {
                Marshal.ReleaseComObject(fab);
                if (hbm != IntPtr.Zero) Native.DeleteObject(hbm);
            }
        }

        static BitmapSource ParaImagem(IntPtr hbm)
        {
            var bm = new Native.BITMAP();
            Native.GetObject(hbm, Marshal.SizeOf(typeof(Native.BITMAP)), ref bm);
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0) return null;

            var bi = new Native.BITMAPINFOHEADER();
            bi.biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w;
            bi.biHeight = -h; // de cima para baixo
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            var px = new byte[w * h * 4];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try { Native.GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0); }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }

            bool temAlfa = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { temAlfa = true; break; }
            if (!temAlfa) for (int i = 3; i < px.Length; i += 4) px[i] = 255;

            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            src.Freeze();
            return src;
        }

        static readonly Dictionary<ImageSource, ImageSource> cinzas = new Dictionary<ImageSource, ImageSource>();

        // Versao em tons de cinza, mantendo a transparencia (estilo dos icones da barra do Mac)
        public static ImageSource Cinza(ImageSource origem)
        {
            var bmp = origem as BitmapSource;
            if (bmp == null) return origem;
            ImageSource pronto;
            if (cinzas.TryGetValue(origem, out pronto)) return pronto;
            try
            {
                var conv = bmp.Format == PixelFormats.Pbgra32 ? bmp : new FormatConvertedBitmap(bmp, PixelFormats.Pbgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                var px = new byte[w * h * 4];
                conv.CopyPixels(px, w * 4, 0);
                for (int i = 0; i < px.Length; i += 4)
                {
                    int a = px[i + 3];
                    int lum = (px[i] * 11 + px[i + 1] * 59 + px[i + 2] * 30) / 100;
                    int g = Math.Min(a, lum * 3 / 4 + a / 4);   // clareia um pouco para ler bem no fundo escuro
                    px[i] = px[i + 1] = px[i + 2] = (byte)g;
                }
                var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
                src.Freeze();
                pronto = src;
            }
            catch { pronto = origem; }
            cinzas[origem] = pronto;
            return pronto;
        }

        // Icone de reserva: quadrado arredondado com a primeira letra
        public static UIElement Letra(string nome, double tam)
        {
            string l = string.IsNullOrEmpty(nome) ? "?" : nome.Substring(0, 1).ToUpper();
            int hash = 0;
            foreach (char c in (nome ?? "")) hash = hash * 31 + c;
            Color[] cores =
            {
                Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0x30, 0xB0, 0x50), Color.FromRgb(0xF0, 0x8A, 0x00),
                Color.FromRgb(0xE5, 0x3E, 0x35), Color.FromRgb(0xA8, 0x4D, 0xE0), Color.FromRgb(0x1C, 0xA8, 0xC8)
            };
            Color c1 = cores[(hash & 0x7FFFFFFF) % cores.Length];
            Color c0 = Color.FromRgb((byte)Math.Min(255, c1.R + 50), (byte)Math.Min(255, c1.G + 50), (byte)Math.Min(255, c1.B + 50));
            var fundo = new LinearGradientBrush(c0, c1, 90);
            fundo.Freeze();
            return new Border
            {
                Width = tam,
                Height = tam,
                CornerRadius = new CornerRadius(tam * 0.23),
                Background = fundo,
                Child = new TextBlock
                {
                    Text = l,
                    Foreground = Brushes.White,
                    FontFamily = Estilo.Fonte,
                    FontSize = tam * 0.48,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }
    }
}
