using System;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Core.Agent;

namespace PerfilCerto.Hardware;

/// <summary>Deu para contar com um ponto de restauração? A mensagem vai para a tela e para o registro.</summary>
public sealed record RestorePointResult(bool Ok, string Message);

/// <summary>Um ponto que o Windows listou: o número dele e quando foi criado (hora local).</summary>
public sealed record RestorePointInfo(uint Number, DateTime Created);

/// <summary>
/// Ponto de restauração do Windows antes de mexer nos drivers. Criar e listar exigem administrador:
/// sem ele, vai pelo agente (Elevation.Windows).
/// </summary>
public static class RestorePoint
{
    private const int DeviceDriverInstall = 10, BeginSystemChange = 100;      // srrestoreptapi.h
    /// <summary>O Windows não cria outro se já houver um das últimas 24 h; 1 h de folga.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromHours(25);
    /// <summary>Quanto esperar o Windows. Depois disso ele pode ainda estar criando.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);
    private static readonly object Gate = new();

    public static RestorePointResult Create() => Create(Elevation.Windows);

    public static RestorePointResult Create(ISystemWriter? agent)
    {
        if (agent is null)
        {
            var here = Task.Run(CreateHere);
            return here.Wait(Limit) ? here.Result : TooSlow;
        }
        try { return agent.CreateRestorePoint(); }
        catch (OperationCanceledException) { return TooSlow; }
        catch (Exception ex) when (ex is AgentException or IOException)
        {
            return new(false, $"Não foi possível confirmar o ponto de restauração ({ex.Message.Trim()}).");
        }
    }

    private static RestorePointResult TooSlow => new(false,
        $"O Windows passou de {Limit.TotalMinutes:0} minutos e ainda pode estar criando o ponto de restauração. Espere alguns minutos e tente de novo.");

    public static RestorePointResult CreateHere()
    {
        // Sem fila: se o Windows travar num pedido, os próximos respondem na hora
        if (!Monitor.TryEnter(Gate))
            return new(false, "O Windows ainda está criando o ponto de restauração do pedido anterior. Espere alguns minutos e tente de novo.");
        try
        {
            try
            {
                using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
                var before = Newest(cls);
                uint code = Convert.ToUInt32(cls.InvokeMethod("CreateRestorePoint",
                    new object[] { "PerfilCerto: antes de atualizar drivers", DeviceDriverInstall, BeginSystemChange }));
                var after = Newest(cls);
                for (int wait = 1; code == 0 && after?.Number == before?.Number && wait <= 2; wait++)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(wait));       // a lista pode demorar a mostrar o novo
                    after = Newest(cls);
                }
                return Judge(code, before, after, DateTime.Now);
            }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            {
                return new(false, $"O Windows não criou o ponto de restauração ({ex.Message.Trim()}).");
            }
        }
        finally { Monitor.Exit(Gate); }
    }

    /// <summary>O código 0 não basta: o Windows também responde 0 quando pula a criação porque já existe um
    /// ponto das últimas 24 h. Quem decide é a lista de pontos.</summary>
    public static RestorePointResult Judge(uint code, RestorePointInfo? before, RestorePointInfo? after, DateTime now)
    {
        if (code != 0) return new(false, $"O Windows não criou o ponto de restauração (código {code}, 0x{code:X8}). Veja se a Proteção do Sistema está ligada no disco C:.");
        if (after is null)
            return new(false, "O Windows não criou o ponto de restauração. Veja se a Proteção do Sistema está ligada no disco C:.");
        if (after.Number != before?.Number) return new(true, "Ponto de restauração criado.");
        string when = after.Created.ToString("dd/MM 'às' HH:mm");
        return now - after.Created <= Recent
            ? new(true, $"O Windows já tinha um ponto de restauração recente ({when}) e não cria outro em menos de 24 horas.")
            : new(false, $"O Windows não criou um ponto de restauração novo; o último é de {when}.");
    }

    private static RestorePointInfo? Newest(ManagementClass cls)
    {
        RestorePointInfo? newest = null;
        using var points = cls.GetInstances();
        foreach (var item in points)
            using (item)
            {
                uint number = Convert.ToUInt32(item["SequenceNumber"]);
                if (newest is null || number > newest.Number) newest = new(number, ParseTime(item["CreationTime"] as string));
            }
        return newest;
    }

    /// <summary>Data ilegível vira a mais antiga possível: nunca passa por recente.</summary>
    public static DateTime ParseTime(string? dmtf)
    {
        try { return dmtf is null ? DateTime.MinValue : ManagementDateTimeConverter.ToDateTime(dmtf); }
        catch (ArgumentException) { return DateTime.MinValue; }
    }
}
