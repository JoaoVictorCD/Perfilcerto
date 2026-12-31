using System;

namespace PerfilCerto.Hardware;

public sealed class NvmlException : Exception
{
    public int Code { get; }
    public NvmlException(string function, int code) : base($"{function} falhou com código NVML {code}{Nvml.Explain(code)}") => Code = code;
    /// <summary>O mesmo erro, repassado pelo agente com a mensagem original.</summary>
    public NvmlException(int code, string message) : base(message) => Code = code;
    public bool NotSupported => Code == Nvml.ErrorNotSupported;
    /// <summary>Erros que costumam passar sozinhos logo depois de a placa acordar ou ser religada.</summary>
    public bool Transient => Code is Nvml.ErrorUnknown or Nvml.ErrorGpuIsLost;
}
