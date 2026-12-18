using System;
using System.Collections.Generic;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Curvas de ventoinha do perfil Manual: 8 pontos (temperatura °C, velocidade %).
/// Regra de segurança: nunca abaixo da curva de FÁBRICA do modo Silencioso
/// (a mais quieta que a ASUS permite neste notebook).
/// </summary>
public static class Fans
{
    public static readonly string[] Names = { "cpu", "gpu" };
    private static bool _loggedRaw;
    public const int MinTemp = 20, MaxTemp = 110;

    public static double Interpolate(IReadOnlyList<int[]> curve, double temp)
    {
        if (temp <= curve[0][0]) return curve[0][1];
        for (int i = 1; i < curve.Count; i++)
        {
            if (temp <= curve[i][0])
            {
                var (t0, v0, t1, v1) = (curve[i - 1][0], curve[i - 1][1], curve[i][0], curve[i][1]);
                return v0 + (v1 - v0) * (temp - t0) / (t1 - t0);
            }
        }
        return curve[^1][1];
    }

    /// <summary>Confere e corrige uma curva. Levanta ArgumentException se não der para usar.</summary>
    public static (List<int[]> Curve, List<string> Notes) Validate(IReadOnlyList<int[]> points, IReadOnlyList<int[]>? floor)
    {
        if (points.Count != 8) throw new ArgumentException("A curva precisa de 8 pontos.");
        var notes = new List<string>();
        var outPts = new List<int[]>();
        int prev = MinTemp - 1;
        foreach (var p in points)
        {
            int t = p[0], v = Math.Clamp(p[1], 0, 100);
            if (t < MinTemp || t > MaxTemp)
                throw new ArgumentException($"Temperatura {t} °C fora da faixa ({MinTemp} a {MaxTemp} °C).");
            if (t < prev) throw new ArgumentException("As temperaturas não podem diminuir de um ponto para o outro.");
            prev = t;
            if (floor is not null)
            {
                int min = (int)Math.Ceiling(Interpolate(floor, t));
                if (v < min)
                {
                    notes.Add($"{t} °C: {v}% subiu para {min}% (mínimo do Silencioso de fábrica)");
                    v = min;
                }
            }
            outPts.Add(new[] { t, v });
        }
        if (outPts[7][0] <= outPts[0][0])
            throw new ArgumentException("A última temperatura precisa ser maior que a primeira.");
        for (int i = 1; i < 8; i++)
        {
            if (outPts[i][1] < outPts[i - 1][1])
            {
                notes.Add($"{outPts[i][0]} °C: subiu para {outPts[i - 1][1]}% (a curva não pode descer)");
                outPts[i][1] = outPts[i - 1][1];
            }
        }
        return (outPts, notes);
    }

    /// <summary>Curvas de fábrica dos três modos: as guardadas, ou lidas da BIOS agora
    /// (só se nenhuma curva nossa estiver gravada, senão leríamos a nossa).</summary>
    public static Dictionary<int, Dictionary<string, List<int[]>>>? FactoryCurves(AsusAcpi? asus, Config cfg)
    {
        var saved = cfg.FactoryCurves;
        if (saved is not null) return saved;
        if (asus is null || cfg.GetBool("curva_ventoinha_aplicada")) return null;
        var result = new Dictionary<int, Dictionary<string, List<int[]>>>();
        try
        {
            foreach (int mode in new[] { AsusModes.Balanced, AsusModes.Turbo, AsusModes.Silent })
            {
                result[mode] = new Dictionary<string, List<int[]>>();
                foreach (var fan in Names)
                {
                    byte[] raw = asus.FanCurveRaw(fan, mode);
                    var curve = AsusAcpi.DecodeFanCurve(raw);
                    if (curve is null)
                    {
                        // Para descobrir o formato neste modelo (a leitura falhou no TUF F16).
                        if (!_loggedRaw)
                        {
                            _loggedRaw = true;
                            Log.Info($"Curva de ventoinha ilegível: {fan}, modo {mode}, bytes {Convert.ToHexString(raw)}");
                        }
                        return null;
                    }
                    result[mode][fan] = curve;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Erro ao ler as curvas de ventoinha de fábrica", ex);
            return null;
        }
        return result;
    }

    /// <summary>
    /// Curvas do Equilibrado, feitas para este notebook a partir do teste de estresse de 18/12: no
    /// Silencioso de fábrica a placa chegou a 87 °C em uns 4 minutos de jogo, e nesse ponto o limite
    /// de consumo dela caiu de 55 para 42 W (14% menos desempenho, sem voltar). Até ~70 °C (uso
    /// normal) estas curvas ficam no nível do Silencioso; de 73 a 85 °C sobem mais forte, para a
    /// placa se estabilizar por volta de 80 °C, longe dos 87. Ficam sempre acima da curva de fábrica
    /// do Silencioso (Validate confere) e abaixo da do Turbo.
    /// </summary>
    public static List<int[]> BalancedGpu() => new()
    {
        new[] { 55, 5 }, new[] { 62, 15 }, new[] { 68, 36 }, new[] { 73, 52 },
        new[] { 77, 68 }, new[] { 81, 82 }, new[] { 85, 95 }, new[] { 90, 100 },
    };

    public static List<int[]> BalancedCpu() => new()
    {
        new[] { 58, 5 }, new[] { 65, 27 }, new[] { 72, 45 }, new[] { 78, 62 },
        new[] { 83, 76 }, new[] { 88, 90 }, new[] { 93, 98 }, new[] { 97, 100 },
    };

    /// <summary>
    /// Põe as curvas do Equilibrado nos perfis já gravados (uma vez; a otimização também põe).
    /// Retorna true se mudou algo.
    /// </summary>
    public static bool AddBalancedCurves(Config cfg)
    {
        if (cfg.GetBool("curva_equilibrado_v1") || !cfg.HasProfiles) return false;
        var profiles = cfg.Profiles;
        if (profiles.TryGetValue(ProfileNames.Equilibrado, out var p) && p.FanCpu is null && p.FanGpu is null)
        {
            p.FanCpu = BalancedCpu();
            p.FanGpu = BalancedGpu();
            cfg.SetProfiles(profiles);
        }
        cfg.SetBool("curva_equilibrado_v1", true);
        cfg.Save();
        return true;
    }

    public static List<int[]>? FloorFor(Dictionary<int, Dictionary<string, List<int[]>>>? factory, string fan) =>
        factory is not null && factory.TryGetValue(AsusModes.Silent, out var m) && m.TryGetValue(fan, out var c) ? c : null;
}
