using System;

namespace PerfilCerto.Core;

public interface ICpuBackend
{
    bool HasModes { get; }
    bool CanMeasure { get; }
    void SetMode(int mode);
    int? CoolDown(double maxSeconds, Func<bool> stop);
    CpuCurvePoint Measure(double seconds);
}
