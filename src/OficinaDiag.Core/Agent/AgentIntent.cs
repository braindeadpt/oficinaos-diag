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
    private static readonly Regex Update = new(
        @"\b(atualiz\w*|actualiz\w*|updat\w*|upgrad\w*|a jour|nova versao|versao nova|new version|nueva version|nouvelle version)\b",
        RegexOptions.Compiled);
    // Só o que começa por mandar é uma ordem; «há versão nova da Coruja?» é uma pergunta.
    private static readonly Regex Order = new(
        @"\A\W*((por favor|please|sil vous plait|agora|podes|puedes|can you|could you|pouvez[- ]vous|peux[- ]tu|ola|hola|hello|hi|bonjour)\W+)*"
        + @"(atualiza|atualize|atualizar|actualiza|actualice|actualizar|update|upgrade|mets|mettez|mettre|instala|instale|instalar|install|installe|installez|poe|mete|pon)\b",
        RegexOptions.Compiled);
    private static readonly Regex Coruja = new(@"\bcoruja\b", RegexOptions.Compiled);
    // «Põe a morada na Coruja» mexe no que está dentro dela: é conversa, e não instalar outra vez.
    private static readonly Regex Inside = new(@"\b(na|en|in|into|on|to|dans|sur|da|de|del|of)( (la|a|minha|mi|my|the))? coruja\b", RegexOptions.Compiled);
    private static readonly Regex SaysInstall = new(@"\binstal\w*", RegexOptions.Compiled);
    private static readonly Regex Refusal = new(@"\b(nao|nunca|not|dont|ne|pas|no (la |lo |me |quier\w* )*(instal|pon|configur|prepar|actualiz)\w*|desinstal\w*|uninstall\w*|remov\w*|tira\w*)\b", RegexOptions.Compiled);

    public static bool IsCorujaInstall(string text)
    {
        var words = Plain(text);
        return Asks(text, Install) && (SaysInstall.IsMatch(words) || !Inside.IsMatch(words));
    }

    /// <summary>«Atualiza a Coruja»: o programa faz sozinho, sem código nem IA.</summary>
    public static bool IsCorujaUpdate(string text) => Asks(text, Update);

    /// <summary>Falso numa pergunta ou num comentário: aí pergunta-se antes de instalar.</summary>
    public static bool IsOrder(string text) => Order.IsMatch(Plain(text));

    private static bool Asks(string text, Regex verb)
    {
        var words = Plain(text);
        return Coruja.IsMatch(words) && verb.IsMatch(words) && !Refusal.IsMatch(words);
    }

    private static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace("'", "", StringComparison.Ordinal).Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        return plain.ToString();
    }
}
