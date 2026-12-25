using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PerfilCerto.Core;

namespace PerfilCerto.Hardware;

/// <summary>
/// O arquivo com os valores de antes dos ajustes do Windows (backup.json) e a cópia igual ao lado dele
/// (backup.json.bak). Um arquivo vazio ou cortado (queda de energia) não é o mesmo que não ter arquivo:
/// ausente é normal, porque o DESFAZER.bat o renomeia quando termina.
/// </summary>
public sealed class TweakBackup
{
    private readonly string _file;
    private readonly object _gate = new();
    private string? _logged;

    public TweakBackup(string file) => _file = file;

    private string Copy => _file + ".bak";

    /// <summary>O arquivo está estragado e a cópia também não serve: os valores de antes se perderam.</summary>
    public bool Lost { get; private set; }

    public Dictionary<string, WindowsTweaks.Saved> Load()
    {
        lock (_gate)
        {
            Lost = false;
            if (!File.Exists(_file)) return WindowsTweaks.ParseBackup(null);
            if (TryRead(_file, out string problem) is { } good)
            {
                _logged = null;
                return good;
            }
            var copy = File.Exists(Copy) ? TryRead(Copy, out _) : null;
            Lost = copy is null;
            LogOnce($"backup.json estragado ({problem}); " +
                    (Lost ? "sem cópia boa: os valores de antes dos ajustes do Windows se perderam" : "usando a cópia backup.json.bak"));
            return copy ?? WindowsTweaks.ParseBackup(null);
        }
    }

    /// <summary>Grava o arquivo e a cópia, um de cada vez: a energia pode cair em qualquer ponto e um deles fica inteiro.</summary>
    public void Save(IReadOnlyDictionary<string, WindowsTweaks.Saved> backup)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            if (File.Exists(_file) && TryRead(_file, out _) is null) KeepBroken();
            string text = "\uFEFF" + WindowsTweaks.FormatBackup(backup);       // com BOM, como o PowerShell do DESFAZER.bat espera
            Files.WriteAtomic(_file, text, flush: true);
            Lost = false;
            try { Files.WriteAtomic(Copy, text, flush: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("backup.json gravado, mas a cópia backup.json.bak não", ex);
            }
        }
    }

    /// <summary>Lê, muda e grava sem que outra mudança entre no meio. change devolve false se não havia o que gravar.</summary>
    public void Update(Func<Dictionary<string, WindowsTweaks.Saved>, bool> change)
    {
        lock (_gate)
        {
            var backup = Load();
            if (change(backup)) Save(backup);
        }
    }

    /// <summary>O arquivo ruim nunca é jogado fora: pode dar para recuperar algo dele à mão.</summary>
    private void KeepBroken()
    {
        string kept = Path.Combine(Path.GetDirectoryName(_file)!, $"backup-estragado-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
        File.Copy(_file, kept);
        Log.Info($"backup.json estragado guardado em {Path.GetFileName(kept)}");
    }

    /// <summary>null = o conteúdo não serve. Arquivo preso ou sem acesso continua sendo exceção: não é estrago.</summary>
    private static Dictionary<string, WindowsTweaks.Saved>? TryRead(string file, out string problem)
    {
        problem = "vazio";
        string text = File.ReadAllText(file);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return WindowsTweaks.ParseBackup(text); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            problem = ex.Message;
            return null;
        }
    }

    // A tela lê este arquivo uma vez por ajuste: sem isto, a mesma linha se repetiria dezenas de vezes
    private void LogOnce(string text)
    {
        if (_logged == text) return;
        _logged = text;
        Log.Info(text);
    }
}
