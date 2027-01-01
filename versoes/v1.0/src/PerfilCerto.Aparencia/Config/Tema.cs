using System.Windows.Media;

namespace MacShell
{
    class Tema
    {
        public Brush FundoBarra, FundoDock, Borda, Texto, TextoFraco, Destaque, FundoBusca, Selecao, Ponto, Divisor, FundoMenu, FundoWidget, FundoApps, VeuApps;

        // Cores dos widgets (titulos, graficos e avisos de carga)
        public Color Azul, Verde, Laranja, Roxo, Ciano, Rosa, Vermelho;

        const byte Opaco = 0xFF;

        static SolidColorBrush B(byte a, byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            x.Freeze();
            return x;
        }

        public static Tema Criar(bool escuro, bool barraSolida = false)
        {
            var t = new Tema();
            if (escuro)
            {
                t.FundoBarra = B(barraSolida ? Opaco : (byte)0xC0, 0x1C, 0x1C, 0x1E);
                t.Divisor = B(0x70, 0xFF, 0xFF, 0xFF);
                t.FundoMenu = B(0xF5, 0x2B, 0x2B, 0x2E);
                t.FundoWidget = B(0xB8, 0x1E, 0x1E, 0x21);
                t.FundoApps = B(0xD8, 0x10, 0x10, 0x14);
                t.VeuApps = B(0x8C, 0x08, 0x08, 0x0C);
                t.FundoDock = B(0xBF, 0x2A, 0x2A, 0x2E);
                t.Borda = B(0x40, 0xFF, 0xFF, 0xFF);
                t.Texto = B(0xFF, 0xF5, 0xF5, 0xF7);
                t.TextoFraco = B(0xFF, 0xA1, 0xA1, 0xA6);
                t.Destaque = B(0x38, 0xFF, 0xFF, 0xFF);
                t.FundoBusca = B(0xF2, 0x24, 0x24, 0x26);
                t.Ponto = B(0xE6, 0xFF, 0xFF, 0xFF);
                t.Azul = Color.FromRgb(0x0A, 0x84, 0xFF);
                t.Verde = Color.FromRgb(0x30, 0xD1, 0x58);
                t.Laranja = Color.FromRgb(0xFF, 0x9F, 0x0A);
                t.Roxo = Color.FromRgb(0xBF, 0x5A, 0xF2);
                t.Ciano = Color.FromRgb(0x64, 0xD2, 0xFF);
                t.Rosa = Color.FromRgb(0xFF, 0x6B, 0x8A);
                t.Vermelho = Color.FromRgb(0xFF, 0x45, 0x3A);
            }
            else
            {
                t.FundoBarra = B(barraSolida ? Opaco : (byte)0xD0, 0xF5, 0xF5, 0xF7);
                t.Divisor = B(0x55, 0x00, 0x00, 0x00);
                t.FundoMenu = B(0xF8, 0xF7, 0xF7, 0xF9);
                t.FundoWidget = B(0xC7, 0xFA, 0xFA, 0xFC);
                t.FundoApps = B(0xD8, 0xEE, 0xEE, 0xF2);
                t.VeuApps = B(0x80, 0xF5, 0xF5, 0xF7);
                t.FundoDock = B(0xCC, 0xF2, 0xF2, 0xF5);
                t.Borda = B(0x2A, 0x00, 0x00, 0x00);
                t.Texto = B(0xFF, 0x1D, 0x1D, 0x1F);
                t.TextoFraco = B(0xFF, 0x6E, 0x6E, 0x73);
                t.Destaque = B(0x22, 0x00, 0x00, 0x00);
                t.FundoBusca = B(0xF5, 0xF7, 0xF7, 0xF9);
                t.Ponto = B(0xCC, 0x00, 0x00, 0x00);
                // As mesmas cores, mais escuras: as do tema escuro somem no cartao claro
                t.Azul = Color.FromRgb(0x00, 0x4F, 0xC4);
                t.Verde = Color.FromRgb(0x14, 0x66, 0x2B);
                t.Laranja = Color.FromRgb(0x96, 0x45, 0x00);
                t.Roxo = Color.FromRgb(0x7A, 0x2F, 0xA0);
                t.Ciano = Color.FromRgb(0x00, 0x5F, 0x85);
                t.Rosa = Color.FromRgb(0xB0, 0x1F, 0x45);
                t.Vermelho = Color.FromRgb(0xB3, 0x1B, 0x12);
            }
            t.Selecao = B(0xFF, 0x0A, 0x84, 0xFF);
            return t;
        }
    }
}
