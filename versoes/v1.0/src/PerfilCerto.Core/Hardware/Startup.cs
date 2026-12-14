using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace PerfilCerto.Hardware;

/// <summary>
/// "Iniciar com o Windows": uma tarefa agendada (nome PerfilCerto, a mesma da versão
/// Python) que abre o programa na bandeja ao entrar no Windows, com privilégio de
/// administrador e sem a tela de confirmação. A tarefa é criada por XML porque o
/// padrão do schtasks não serve para um notebook: não iniciaria na bateria e
/// encerraria o programa depois de 3 dias ligado.
/// </summary>
public static class Startup
{
    public const string TaskName = "PerfilCerto";

    /// <summary>O comando que a tarefa abre, ou null se ela não existe.</summary>
    public static string? Command()
    {
        var (code, xml) = Run($"/query /tn {TaskName} /xml");
        if (code != 0) return null;
        string cmd = Between(xml, "<Command>", "</Command>") ?? "";
        string args = Between(xml, "<Arguments>", "</Arguments>") ?? "";
        return System.Net.WebUtility.HtmlDecode($"{cmd} {args}".Trim());
    }

    /// <summary>A tarefa abre este .exe?</summary>
    public static bool PointsTo(string? command, string exe) =>
        command is not null && command.Contains(exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>A tarefa ainda tem os padrões ruins do schtasks (versões antigas)?</summary>
    public static bool HasBatteryOrTimeLimit()
    {
        var (code, xml) = Run($"/query /tn {TaskName} /xml");
        if (code != 0) return false;
        return Between(xml, "<DisallowStartIfOnBatteries>", "</DisallowStartIfOnBatteries>") != "false"
               || Between(xml, "<ExecutionTimeLimit>", "</ExecutionTimeLimit>") is string t && t != "PT0S";
    }

    public static string Xml(string exe, string user) =>
        $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>PerfilCerto: aplica o último perfil e mostra o ícone perto do relógio ao entrar no Windows.</Description>
          </RegistrationInfo>
          <Triggers>
            <LogonTrigger>
              <Enabled>true</Enabled>
              <UserId>{SecurityElement.Escape(user)}</UserId>
            </LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{SecurityElement.Escape(user)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>4</Priority>
            <StartWhenAvailable>false</StartWhenAvailable>
            <Enabled>true</Enabled>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(exe)}</Command>
              <Arguments>--bandeja</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    /// <summary>Cria (ou troca) a tarefa para abrir este .exe. Devolve o erro, ou null.</summary>
    public static string? Enable(string exe)
    {
        string file = Path.Combine(Path.GetTempPath(), "PerfilCerto-tarefa.xml");
        using (var id = WindowsIdentity.GetCurrent())
            File.WriteAllText(file, Xml(exe, id.Name), Encoding.Unicode);
        try
        {
            var (code, output) = Run($"/create /tn {TaskName} /xml \"{file}\" /f");
            return code == 0 ? null : $"O Agendador de Tarefas recusou: {output.Trim()}";
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    public static void Disable() => Run($"/delete /tn {TaskName} /f");

    private static string? Between(string text, string start, string end)
    {
        int a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return null;
        a += start.Length;
        int b = text.IndexOf(end, a, StringComparison.Ordinal);
        return b < 0 ? null : text[a..b].Trim();
    }

    private static (int Code, string Output) Run(string args)
    {
        var psi = new ProcessStartInfo("schtasks", args)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(15000)) { try { p.Kill(); } catch (Exception) { } return (-1, ""); }
        return (p.ExitCode, output + err.Result);
    }
}
