using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PerfilCerto.Hardware;

/// <summary>Stuck = o Windows não terminou de procurar: algum aparelho prendeu a busca.</summary>
public enum RescanResult { Done, Failed, Stuck }

/// <summary>"Procurar alterações de hardware", como no Gerenciador de Dispositivos.</summary>
public static class DeviceRescan
{
    /// <summary>Religar a placa inteira levou de 7 a 15 s (registros de 22 a 30/12/2026); a busca é só uma parte.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LimitSlack = TimeSpan.FromSeconds(5);
    private static readonly object Gate = new();
    private static Search? _current;

    private sealed record Search(Thread Thread, long Start)
    {
        public bool Ok { get; set; }
    }

    /// <summary>Exige administrador: sem ele, vai pelo agente (Elevation.Windows).</summary>
    public static RescanResult Run() => Elevation.Windows is { } agent ? agent.RescanDevices() : RunLimited();

    /// <summary>
    /// Uma busca por vez, com limite de espera; quem chega no meio espera a que já está em curso, até o limite dela. A
    /// chamada do Windows não pode ser cancelada: se prender, a thread fica com ela, e ninguém começa outra até ela
    /// terminar. Repetir só empilharia pedidos (visto em 30/12/2026).
    /// </summary>
    public static RescanResult RunLimited() => RunLimited(RunHere, Limit);

    public static RescanResult RunLimited(Func<bool> rescan, TimeSpan limit)
    {
        Search search;
        lock (Gate)
        {
            if (_current is { Thread.IsAlive: true } running) search = running;
            else
            {
                Search? mine = null;
                mine = new Search(new Thread(() => mine!.Ok = rescan()) { IsBackground = true, Name = "procurar-hardware" },
                                  Environment.TickCount64);
                mine.Thread.Start();
                _current = search = mine;
            }
        }
        long asked = Environment.TickCount64;
        var left = limit - TimeSpan.FromMilliseconds(asked - search.Start);
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        if (search.Thread.Join(left)) return search.Ok ? RescanResult.Done : RescanResult.Failed;
        return TimedOut(TimeSpan.FromMilliseconds(Environment.TickCount64 - asked), left);
    }

    /// <summary>O tempo acabou. Muito além do limite, o notebook dormiu no meio: não prova que a busca prendeu.</summary>
    public static RescanResult TimedOut(TimeSpan elapsed, TimeSpan limit) =>
        elapsed > limit + LimitSlack ? RescanResult.Failed : RescanResult.Stuck;

    private static bool RunHere()
    {
        try
        {
            return CM_Locate_DevNodeW(out uint root, null, 0) == 0 && CM_Reenumerate_DevNode(root, 0) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string? deviceId, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Reenumerate_DevNode(uint devInst, uint flags);
}
