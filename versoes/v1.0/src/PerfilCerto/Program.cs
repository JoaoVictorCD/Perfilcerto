using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>
/// Entrada do .exe. O agente e a instalação dele não abrem janela nenhuma. Com --aparencia o processo é só a
/// barra no estilo do Mac (MacShell), sem a janela, a bandeja, o agente e os recursos do PerfilCerto; o resto
/// segue para o aplicativo de sempre.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--agente")) return AgentMode.Run();
        if (args.Contains("--instalar-agente")) return AgentMode.Install();
        try
        {
            WpfNative.Load(typeof(Program).Assembly, WpfNative.Folder(Elevation.IsAdmin));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or BadImageFormatException)
        {
            Log.Error("Não deu para preparar os arquivos da janela", ex);
            Log.Flush();
            System.Windows.Forms.MessageBox.Show(
                $"O PerfilCerto não conseguiu preparar os arquivos da janela: {Files.Reason(ex)}.\n\n" +
                "Confira se há espaço no disco, reinicie o Windows e abra o programa de novo.", "PerfilCerto");
            return 1;
        }
        return args.Length > 0 && args[0] == MacShellHost.Arg ? RunBar(args) : RunWindow();
    }

    // Separados do Main: o .NET carrega o WPF ao preparar o método que o usa, e as DLLs precisam vir antes.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunBar(string[] args) => global::MacShell.Programa.Rodar(args.Skip(1).ToArray());

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWindow()
    {
        var app = new App();
        app.InitializeComponent();
        int code = app.Run();
        // Só aqui: com o aviso na tela, este processo já não segura a placa, os sensores nem a instância única
        if (app.ExitMessage is string message)
            System.Windows.Forms.MessageBox.Show(message, "PerfilCerto", System.Windows.Forms.MessageBoxButtons.OK,
                                                 System.Windows.Forms.MessageBoxIcon.Warning);
        return code;
    }
}
