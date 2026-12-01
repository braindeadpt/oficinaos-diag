using System.Security.Cryptography;
using System.Text;

namespace OficinaDiag.Security;

/// <summary>
/// Proteção de texto em repouso com DPAPI CurrentUser. A app é Windows-only;
/// nos testes Linux/macOS o texto fica em claro para manter o core testável,
/// mas o formato com prefixo e a migração são os mesmos em Windows.
/// </summary>
public static class LocalProtectedText
{
    public const string Prefix = "dpapi:";

    public static bool IsProtected(string? value) =>
        value?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public static string Protect(string plaintext)
    {
        if (!OperatingSystem.IsWindows()) return plaintext;
        var bytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plaintext), null, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(bytes);
    }

    /// <summary>
    /// Texto em claro, ou null quando o valor protegido não pode ser lido
    /// (outro utilizador Windows, ficheiro copiado de outra máquina, corrupção).
    /// Valores sem prefixo são legado em claro e passam sem conversão.
    /// </summary>
    public static string? Unprotect(string stored)
    {
        if (!IsProtected(stored)) return stored;
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(
                Convert.FromBase64String(stored[Prefix.Length..]), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch { return null; }
    }
}
