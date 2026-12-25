using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using PerfilCerto.Core;

namespace PerfilCerto.Hardware;

/// <summary>
/// Serviços da ASUS de telemetria, propaganda e atualização de apps, que rodam o tempo todo e não
/// fazem falta para usar o notebook. Ficam de fora os que fazem algo no dia a dia: ASUS Optimization
/// (teclas Fn, teclado iluminado, tela), AsusAppService (recursos do MyASUS), Armoury Crate e os
/// drivers da BIOS (ATKACPI, que o próprio PerfilCerto usa).
/// Desativar = parar e mudar a inicialização para "desativado"; o tipo de antes fica guardado
/// para "reativar" voltar exatamente como estava.
/// </summary>
public static class AsusServices
{
    public sealed record Entry(string Name, string What);

    public static readonly Entry[] Safe =
    {
        new("ASUSSystemAnalysis", "Análise do sistema do MyASUS: coleta e envia dados de uso"),
        new("ASUSSystemDiagnosis", "Diagnóstico do MyASUS: coleta dados do hardware"),
        new("ASUSSoftwareManager", "Gerenciador de software do MyASUS: oferece e instala apps"),
        new("ASUSLiveUpdateAgent", "Atualização automática dos apps da ASUS"),
        new("AsusUpdateCheck", "Verificador de atualizações da ASUS"),
        new("ASUSLinkNear", "ASUS Link (GlideX): celular por perto"),
        new("ASUSLinkRemote", "ASUS Link (GlideX): celular à distância"),
        new("ASUSLinkNearExt", "ASUS Link (GlideX): extensão"),
        new("ASUSSwitch", "ASUS Switch: troca de arquivos com outro PC"),
    };

    public const int Automatic = 2, Manual = 3, Disabled = 4;

    public sealed record State(Entry Entry, bool Running, int StartType)
    {
        /// <summary>Falta desativar ou parar. Um serviço desativado ainda pode estar rodando.</summary>
        public bool Active => Running || StartType != Disabled;
    }

    public static bool IsSafe(string name) => Safe.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Os da lista que existem neste notebook (ler não precisa de administrador).</summary>
    public static List<State> Read()
    {
        var found = new List<State>();
        foreach (var e in Safe)
        {
            int? start = StartTypeOf(e.Name);
            if (start is null) continue;                          // não instalado aqui
            bool running = false;
            try
            {
                using var sc = new ServiceController(e.Name);
                running = sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;
            }
            catch (InvalidOperationException) { }
            found.Add(new State(e, running, start.Value));
        }
        return found;
    }

    // Mudar serviços exige administrador: sem ele, vai pelo agente (Elevation.Windows).
    public static Dictionary<string, int> Disable() =>
        Elevation.Windows is { } agent ? agent.AsusServicesDisable() : DisableHere();

    public static void Restore(IReadOnlyDictionary<string, int> before)
    {
        if (Elevation.Windows is { } agent) agent.AsusServicesRestore(before);
        else RestoreHere(before);
    }

    /// <summary>Para e desativa os da lista; devolve o tipo de inicialização de antes de cada um que mudou.</summary>
    public static Dictionary<string, int> DisableHere()
    {
        var before = new Dictionary<string, int>();
        try
        {
            foreach (var state in Read().Where(s => s.Active))
            {
                string name = state.Entry.Name;
                ServiceControl.SetStartType(name, Disabled);      // também nos já desativados: até a alpha.82 só o registro mudava
                if (state.StartType != Disabled) before[name] = state.StartType;
                ServiceControl.Stop(name, 10);
            }
        }
        catch (InvalidOperationException)
        {
            RestoreHere(before);              // sem devolver o "antes", os que já mudaram não teriam volta
            throw;
        }
        return before;
    }

    /// <summary>Volta cada um ao tipo de antes (só os da lista, só automático ou manual) e liga os automáticos.</summary>
    public static void RestoreHere(IReadOnlyDictionary<string, int> before)
    {
        foreach (var (name, start) in before)
        {
            if (!IsSafe(name) || start is not (Automatic or Manual) || StartTypeOf(name) is null) continue;
            ServiceControl.SetStartType(name, start);
            if (start == Automatic) ServiceControl.Start(name, 10);
        }
    }

    private static int? StartTypeOf(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        return key?.GetValue("Start") is int v ? v : null;
    }

    // -- o "antes", guardado em config.json para reativar depois (até de outra versão) --------
    private const string ConfigKey = "servicos_asus_antes";

    public static Dictionary<string, int> Remembered(Config? cfg = null)
    {
        var result = new Dictionary<string, int>();
        if ((cfg ?? Config.Load()).Root[ConfigKey] is JsonObject o)
            foreach (var (name, node) in o)
                if (node is not null && IsSafe(name)) result[name] = (int)node;
        return result;
    }

    /// <summary>Junta ao que já estava guardado sem trocar: o "antes" de verdade é o da primeira vez.</summary>
    public static void Remember(IReadOnlyDictionary<string, int> before)
    {
        var cfg = Config.Load();              // uma leitura só: se ela falhar, Save recusa em vez de perder o que já havia
        var all = Remembered(cfg);
        foreach (var (name, start) in before) all.TryAdd(name, start);
        var o = new JsonObject();
        foreach (var (name, start) in all) o[name] = start;
        cfg.Root[ConfigKey] = o;
        cfg.Save();
    }

    public static void Forget()
    {
        var cfg = Config.Load();
        cfg.Root.Remove(ConfigKey);
        cfg.Save();
    }
}
