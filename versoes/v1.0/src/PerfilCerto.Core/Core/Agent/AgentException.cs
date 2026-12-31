using System;

namespace PerfilCerto.Core.Agent;

/// <summary>O agente recusou ou não conseguiu fazer o pedido.</summary>
public sealed class AgentException : Exception
{
    public AgentException(string message) : base(message) { }
}
