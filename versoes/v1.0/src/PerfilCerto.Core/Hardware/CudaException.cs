using System;

namespace PerfilCerto.Hardware;

public sealed class CudaException : Exception
{
    public int Code { get; }
    public CudaException(string function, int code) : base($"{function} falhou com código CUDA {code}") => Code = code;
}
