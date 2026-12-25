using System;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace PerfilCerto.Hardware;

/// <summary>
/// Duas coisas ao entrar no Windows e ao abrir o programa:
/// - "Iniciar com o Windows": a entrada PerfilCerto em HKCU\...\Run abre a janela na bandeja,
///   sem administrador (para o Claude conseguir clicar nela).
/// - O agente: a tarefa agendada "PerfilCerto agente", criada uma vez com administrador, abre
///   este .exe com --agente e privilégio de administrador, sem a tela de confirmação. A janela
///   a dispara quando precisa (schtasks /run). É criada por XML porque o padrão do schtasks não
///   serve para um notebook: não rodaria na bateria e encerraria o agente depois de 3 dias.
/// A tarefa antiga "PerfilCerto" (até a 1.0.0-alpha.30) abria o programa inteiro como
/// administrador; ao instalar o agente ela vira a entrada do Run.
/// </summary>
public static class Startup
{
    public const string TaskName = "PerfilCerto";
    public const string AgentTaskName = "PerfilCerto agente";
    public const string RunValue = "PerfilCerto";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // -- iniciar com o Windows (sem administrador) ---------------------------------
    /// <summary>O comando que abre o PerfilCerto ao entrar no Windows, ou null se desligado.</summary>
    public static string? Command()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) as string;
    }

    public static string RunCommand(string exe) => $"\"{exe}\" --bandeja";

    public static void Enable(string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(RunValue, RunCommand(exe));
    }

    public static void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    /// <summary>O comando abre este .exe?</summary>
    public static bool PointsTo(string? command, string exe) =>
        command is not null && command.Contains(exe, StringComparison.OrdinalIgnoreCase);

    // -- agente (tarefa agendada com administrador) --------------------------------
    public static string AgentXml(string exe, string user) =>
        $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>PerfilCerto: o agente que faz os ajustes de hardware pela janela (BIOS da ASUS, placa de vídeo e planos de energia).</Description>
          </RegistrationInfo>
          <Triggers />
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
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>4</Priority>
            <Enabled>true</Enabled>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(exe)}</Command>
              <Arguments>--agente</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    /// <summary>
    /// Cria (ou troca) a tarefa do agente para este .exe e aposenta a tarefa antiga. Precisa de
    /// administrador. Devolve o erro, ou null.
    /// </summary>
    public static string? InstallAgent(string exe)
    {
        // Ao lado do .exe, não em %TEMP%: lá outro programa poderia trocar o arquivo antes de o Agendador ler,
        // e a tarefa abriria com administrador o que ele quisesse
        string file = exe + ".agente.xml";
        using (var id = WindowsIdentity.GetCurrent())
            File.WriteAllText(file, AgentXml(exe, id.Name), Encoding.Unicode);
        try
        {
            var (code, output) = ProcessRunner.Run("schtasks", $"/create /tn \"{AgentTaskName}\" /xml \"{file}\" /f");
            if (code != 0) return $"O Agendador de Tarefas recusou: {output.Trim()}";
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
        var (oldCode, _) = ProcessRunner.Run("schtasks", $"/query /tn {TaskName}");
        if (oldCode == 0)
        {
            Enable(exe);                                  // quem usava "iniciar com o Windows" continua usando
            ProcessRunner.Run("schtasks", $"/delete /tn {TaskName} /f");
        }
        return null;
    }

    /// <summary>Abre o agente pela tarefa (sem a tela de confirmação). false = a tarefa não existe.</summary>
    public static bool RunAgent() => ProcessRunner.Run("schtasks", $"/run /tn \"{AgentTaskName}\"").Code == 0;
}
