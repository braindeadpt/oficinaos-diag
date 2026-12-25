using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OficinaDiag.Agent;

/// <summary>Reconhece o pedido que abre um trabalho do agente; o resto da conversa é com a IA.</summary>
public static class AgentIntent
{
    private static readonly Regex Install = new(
        @"\b(instal\w*|mete|meter|poe|por (a |me )?(?=coruja)|coloca\w*|configur\w*|prepar\w*|install\w*|set ?up|put|pon|poner|mets|mettre)\b",
        RegexOptions.Compiled);
    private static readonly Regex Coruja = new(@"\bcoruja\b", RegexOptions.Compiled);
    private static readonly Regex Refusal = new(@"\b(nao|nunca|not|dont|ne|pas|no (la |lo |me |quier\w* )*(instal|pon|configur|prepar)\w*|desinstal\w*|uninstall\w*|remov\w*|tira\w*)\b", RegexOptions.Compiled);

    public static bool IsCorujaInstall(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace("'", "", StringComparison.Ordinal).Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        var words = plain.ToString();
        return Coruja.IsMatch(words) && Install.IsMatch(words) && !Refusal.IsMatch(words);
    }
}
