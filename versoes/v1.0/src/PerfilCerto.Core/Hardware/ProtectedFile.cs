using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PerfilCerto.Hardware;

/// <summary>
/// O .exe que o agente abre como administrador só pode ser trocado por administradores. Até a
/// 1.0.0-alpha.74 a atualização baixava na pasta temporária do usuário, e o arquivo movido para
/// Arquivos de Programas trazia a permissão de lá: qualquer programa comum podia trocá-lo.
/// </summary>
public static class ProtectedFile
{
    /// <summary>Volta a valer só a permissão herdada da pasta. true = havia permissão própria e ela saiu.</summary>
    public static bool InheritFromFolder(string path)
    {
        var file = new FileInfo(path);
        var security = file.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var own = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
        // O dono sempre pode mudar a permissão: com administrador, o arquivo passa a ser do grupo Administradores
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        bool changeOwner = Elevation.IsAdmin && !SystemOwned((SecurityIdentifier?)security.GetOwner(typeof(SecurityIdentifier)));
        if (own.Count == 0 && !security.AreAccessRulesProtected && !changeOwner) return false;
        if (changeOwner) security.SetOwner(admins);
        // Numa pasta que não passa permissão adiante o arquivo ficaria sem nenhuma, e ninguém o abriria
        if (!file.Directory!.GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier))
                 .Cast<FileSystemAccessRule>().Any(r => r.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit)))
            throw new IOException($"A pasta de {path} não passa permissão aos arquivos.");
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in own) security.RemoveAccessRuleSpecific(rule);
        file.SetAccessControl(security);
        // Confere lendo de novo: "pedi" não é "mudou"
        security = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
        if (security.AreAccessRulesProtected || security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count > 0
            || security.GetAccessRules(false, true, typeof(SecurityIdentifier)).Count == 0)
            throw new IOException($"A permissão de {path} não mudou.");
        return true;
    }

    private static bool SystemOwned(SecurityIdentifier? owner) =>
        owner is not null && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid));
}
