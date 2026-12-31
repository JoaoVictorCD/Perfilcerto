using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PerfilCerto.Core;

/// <summary>
/// Em que borda da tela está a barra de tarefas do Windows. Só lê: quem muda de lugar é a pessoa. Mesmo escondida
/// pelo estilo Mac, ela pode continuar guardando a faixa dela; no topo, a barra do estilo Mac ocupa essa faixa.
/// </summary>
public static class WindowsTaskbar
{
    /// <summary>Os valores são os do Windows (ABE_LEFT a ABE_BOTTOM).</summary>
    public enum Edge { Left, Top, Right, Bottom }

    public const string SettingsPage = "ms-settings:taskbar";

    private const uint GetPosition = 5;                 // ABM_GETTASKBARPOS

    /// <summary>A da tela principal; null = o Windows não respondeu (o Explorador pode estar reiniciando).
    /// Pergunta ao Explorador: fora da thread da janela.</summary>
    public static Edge? Read()
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
        return SHAppBarMessage(GetPosition, ref data) == 0 ? null : FromWindows(data.Edge);
    }

    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(3);

    /// <summary>Read em segundo plano e com limite: com o Explorador travado, vale "sem resposta".</summary>
    public static async Task<Edge?> ReadAsync(Func<Edge?>? read = null, TimeSpan? limit = null)
    {
        var reading = Task.Run(read ?? Read);
        return await Task.WhenAny(reading, Task.Delay(limit ?? ReadLimit)) == reading ? await reading : null;
    }

    public static Edge? FromWindows(uint edge) => edge <= (uint)Edge.Bottom ? (Edge)edge : null;

    /// <summary>A resposta a "Já mudei" quando ela não está no topo.</summary>
    public static string NotOnTop(Edge? edge) => edge switch
    {
        Edge.Bottom => "A barra de tarefas ainda está embaixo.",
        Edge.Left => "A barra de tarefas está na esquerda, e não na parte superior.",
        Edge.Right => "A barra de tarefas está na direita, e não na parte superior.",
        _ => "O Windows não informou onde a barra de tarefas está.",
    } + " Mude e tente de novo, ou ative mesmo assim.";

    /// <summary>O que dizer depois de voltar à aparência normal; vazio com a barra já embaixo ou sem resposta do Windows.</summary>
    public static string AfterLeavingMac(Edge? edge) => edge is null or Edge.Bottom ? "" :
        " A barra de tarefas do Windows já pode voltar para a parte de baixo: Configurações > Personalização > " +
        "Barra de Tarefas > Comportamentos da barra de tarefas > Posição da barra de tarefas.";

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Window;
        public uint Callback;
        public uint Edge;
        public int Left, Top, Right, Bottom;
        public IntPtr Param;
    }

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
}
