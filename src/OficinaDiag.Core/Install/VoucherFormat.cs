using System.Text.RegularExpressions;

namespace OficinaDiag.Install;

/// <summary>
/// Formato do vale OficinaOS — OD-XXXX-XXXX, alfanumérico. Aqui só se valida
/// o formato: a validação real é server-side, na fase da instalação (DG-6).
/// </summary>
public static class VoucherFormat
{
    private static readonly Regex Pattern = new(
        @"^OD-[A-Z0-9]{4}-[A-Z0-9]{4}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Um vale no meio de uma frase.</summary>
    public static readonly Regex InText = new(
        @"\bOD-[A-Z0-9]{4}-[A-Z0-9]{4}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Vazio = sem vale (válido — durante a promoção não é preciso).</summary>
    public static bool IsValidOrEmpty(string? voucher) =>
        string.IsNullOrWhiteSpace(voucher) || Pattern.IsMatch(voucher.Trim());
}
