namespace PerfilCerto.Hardware;

/// <summary>Os ajustes de clock da placa NVIDIA (a NVML só aceita com administrador).</summary>
public interface IGpuClockWriter
{
    void SetOffset(int clockType, int mhz);
    void LockMaxClock(int maxMhz);
    void ResetLockedClock();
}
