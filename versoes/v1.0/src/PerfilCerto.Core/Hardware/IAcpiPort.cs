namespace PerfilCerto.Hardware;

/// <summary>Chamadas à BIOS da ASUS (ATKACPI): um pedido de bytes, uma resposta de 16 bytes.</summary>
public interface IAcpiPort
{
    byte[] Call(byte[] request);
}
