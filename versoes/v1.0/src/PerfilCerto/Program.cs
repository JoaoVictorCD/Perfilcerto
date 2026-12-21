using System;
using System.Linq;
using PerfilCerto.Core;

namespace PerfilCerto.App;

/// <summary>
/// Entrada do .exe. Com --aparencia o processo é só a barra no estilo do Mac (MacShell), sem a janela,
/// a bandeja, o agente e os recursos do PerfilCerto; o resto segue para o aplicativo de sempre.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == MacShellHost.Arg)
            return global::MacShell.Programa.Rodar(args.Skip(1).ToArray());
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
