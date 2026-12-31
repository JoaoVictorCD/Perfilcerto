using System;

namespace PerfilCerto.Core;

public sealed class TuneCancelled : Exception
{
    public TuneCancelled() : base("Otimização cancelada.") { }
}
