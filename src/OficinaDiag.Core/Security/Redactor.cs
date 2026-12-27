using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OficinaDiag.Security;

/// <summary>
/// Máscara de privacidade para tudo o que sai do computador do técnico ou
/// fica registado como auditoria. A regra é deliberadamente conservadora:
/// quando um identificador não é preciso para interpretar o diagnóstico,
/// ficam só os primeiros 2 e os últimos 4 caracteres.
/// </summary>
public static class Redactor
{
    private static readonly Regex Email = new(
        @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled);
    private static readonly Regex Mac = new(
        @"\b(?:(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}|[0-9A-Fa-f]{12})\b", RegexOptions.Compiled);
    private static readonly Regex Iccid = new(@"\b89\d{16,18}\b", RegexOptions.Compiled);
    private static readonly Regex ImeiCandidate = new(@"\b\d{14,16}\b", RegexOptions.Compiled);
    private static readonly Regex PhoneCandidate = new(
        @"(?<!\w)\+?\d[\d .-]{7,}\d(?!\w)", RegexOptions.Compiled);
    private static readonly Regex IosUdid = new(
        @"\b(?:[A-Fa-f0-9]{8}-[A-Fa-f0-9]{16}|[A-Fa-f0-9]{24}|[A-Fa-f0-9]{40})\b", RegexOptions.Compiled);
    // Uppercase continua conservador; mixed-case/minúsculas só entram quando a
    // densidade de dígitos é de serial, para não comer modelos como iPhone14.
    private static readonly Regex SerialCandidate = new(
        @"\b(?=[A-Za-z0-9]*[A-Za-z])(?=[A-Za-z0-9]*\d)[A-Za-z0-9]{8,20}\b", RegexOptions.Compiled);
    private static readonly Regex LabelledSerialCandidate = new(
        @"(?<prefix>\b(?:serial(?:\s+number)?|s/n|n[úu]mero\s+de\s+s[ée]rie)(?:[\s:#=-]+))(?<serial>[A-Za-z0-9]{8,20})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DateLike = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled);
    private static readonly Regex DateTimePrefix = new(
        @"^(?:\d{4}[-. ]\d{2}[-. ]\d{2}|\d{2}[-. ]\d{2}[-. ]\d{4})\b", RegexOptions.Compiled);
    private static readonly HashSet<string> SensitivePlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "unknown", "desconhecido", "desconhecida", "n/a", "na", "null", "none", "nulo",
    };

    /// <summary>Primeiros 2 + últimos 4; valores curtos demais ficam totalmente mascarados.</summary>
    public static string MaskValue(string value)
    {
        if (value.Length <= 6) return new string('•', value.Length);
        return value[..2] + new string('•', value.Length - 6) + value[^4..];
    }

    /// <summary>
    /// Mascara identificadores num texto livre. <paramref name="sensitiveValues"/>
    /// traz valores conhecidos pela estrutura (serial, DeviceName, MAC lido do
    /// aparelho) — regex nenhuma distingue um serial Android de texto comum.
    /// <paramref name="publicValues"/> são valores que o programa sabe que não
    /// identificam ninguém, como a versão do sistema, e que parecem um serial.
    /// </summary>
    public static string? RedactText(string? text, IEnumerable<string?>? sensitiveValues = null,
        IReadOnlySet<string>? publicValues = null) =>
        RedactText(text, sensitiveValues, maskSerialCandidates: true, publicValues);

    private static string? RedactText(
        string? text, IEnumerable<string?>? sensitiveValues, bool maskSerialCandidates,
        IReadOnlySet<string>? publicValues = null)
    {
        if (text is null) return null;
        var result = text;

        if (sensitiveValues is not null)
        {
            foreach (var value in sensitiveValues.Where(v => !string.IsNullOrWhiteSpace(v))
                         .Select(v => v!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                         .Where(IsUsefulSensitiveValue).OrderByDescending(v => v.Length))
            {
                var tokenPattern = $"(?<!\\w){Regex.Escape(value)}(?!\\w)";
                result = Regex.Replace(result, tokenPattern,
                    m => MaskKnownValue(m.Value), RegexOptions.IgnoreCase);
            }
        }

        result = Email.Replace(result, m => MaskValue(m.Value));
        result = Mac.Replace(result, m => MaskMac(m.Value));
        result = Iccid.Replace(result, m => MaskValue(m.Value));
        result = ImeiCandidate.Replace(result, m => IsValidImei(m.Value) ? MaskValue(m.Value) : m.Value);
        result = PhoneCandidate.Replace(result, m => MaskPhone(m.Value));
        result = IosUdid.Replace(result, m => MaskValue(m.Value));
        result = LabelledSerialCandidate.Replace(result,
            m => m.Groups["prefix"].Value + MaskValue(m.Groups["serial"].Value));
        if (maskSerialCandidates)
            result = SerialCandidate.Replace(result,
                m => IsLikelyFreeSerial(m.Value) && publicValues?.Contains(m.Value) != true ? MaskValue(m.Value) : m.Value);
        return result;
    }

    /// <summary>
    /// Mascara só valores de texto dentro de um JSON, preservando chaves,
    /// números e a estrutura do documento. Em JSON inválido cai para máscara
    /// de texto — nunca devolve o original por uma falha de parsing.
    /// </summary>
    public static string RedactJson(
        string json, IEnumerable<string?>? sensitiveValues = null, JsonSerializerOptions? options = null)
    {
        try
        {
            var node = JsonNode.Parse(json);
            if (node is null) return RedactText(json, sensitiveValues) ?? "";
            var redacted = RedactNode(node, sensitiveValues, path: "");
            return redacted?.ToJsonString(options) ?? "{}";
        }
        catch (JsonException)
        {
            return RedactText(json, sensitiveValues) ?? "";
        }
    }

    private static JsonNode? RedactNode(JsonNode? node, IEnumerable<string?>? sensitiveValues, string path)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
            {
                var copy = new JsonObject();
                foreach (var prop in obj)
                {
                    var childPath = path.Length == 0 ? prop.Key : path + "." + prop.Key;
                    copy[prop.Key] = RedactNode(prop.Value, sensitiveValues, childPath);
                }
                return copy;
            }
            case JsonArray array:
            {
                var copy = new JsonArray();
                foreach (var item in array)
                    copy.Add(RedactNode(item, sensitiveValues, path));
                return copy;
            }
            case JsonValue value when value.TryGetValue<string>(out var text):
                return JsonValue.Create(RedactText(
                    text, sensitiveValues, maskSerialCandidates: !IsTechnicalModelPath(path)));
            default:
                return node.DeepClone();
        }
    }

    // Estes campos identificam modelo/build, não um exemplar único; fora deles
    // a heurística continua ativa mesmo em JSON estruturado.
    private static readonly string[] TechnicalModelPrefixes =
    [
        "results.identity.model.",
        "results.identity.regmodel.",
        "results.identity.partno.",
        "results.identity.fingerprint.",
        "results.device.baseband.",
        "results.os.version.",
        "results.security.build.",
    ];

    private static bool IsTechnicalModelPath(string path) =>
        path.Equals("device.model", StringComparison.OrdinalIgnoreCase)
        || TechnicalModelPrefixes.Any(prefix =>
            path.Equals(prefix[..^1], StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Um valor conhecido pela estrutura usa a máscara própria do tipo — o MAC sem separadores.</summary>
    private static string MaskKnownValue(string value) =>
        Mac.IsMatch(value) && value.Length is 12 or 17 ? MaskMac(value) : MaskValue(value);

    /// <summary>MAC sem os separadores, para cumprir 2+•+4 sem expor octetos.</summary>
    private static string MaskMac(string mac)
    {
        var compact = mac.Replace(":", "").Replace("-", "");
        return MaskValue(compact);
    }

    private static bool IsUsefulSensitiveValue(string value) =>
        value.Length >= 3 && !SensitivePlaceholders.Contains(value);

    private static string MaskPhone(string candidate)
    {
        var parts = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var dateParts = DateParts(parts);
        if (IsPhoneCandidate(candidate) && !dateParts.Any(isDate => isDate)) return MaskValue(candidate);
        return MaskPhonePieces(candidate, parts, dateParts);
    }

    /// <summary>
    /// Num match composto, mascara os segmentos que são telefones e devolve o
    /// resto intacto — uma data no fim não pode desproteger os contactos antes dela.
    /// </summary>
    private static string MaskPhonePieces(string candidate, string[] parts, bool[] dateParts)
    {
        if (parts.Length < 2) return candidate;
        var spans = ChoosePhoneSpans(parts, dateParts);
        if (spans.Count == 0) return candidate;

        var output = new List<string>();
        var index = 0;
        foreach (var (start, end) in spans)
        {
            while (index < start) output.Add(parts[index++]);
            output.Add(MaskValue(string.Join(' ', parts[start..end])));
            index = end;
        }
        while (index < parts.Length) output.Add(parts[index++]);
        return string.Join(' ', output);
    }

    /// <summary>Escolhe segmentos disjuntos maximizando os dígitos protegidos; cada peça continua limitada a 15 dígitos.</summary>
    private static List<(int Start, int End)> ChoosePhoneSpans(string[] parts, bool[] dateParts)
    {
        const int maxConsecutiveSeparatorParts = 2;
        var digitCounts = parts.Select(part => part.Count(char.IsDigit)).ToArray();
        var bestScore = new int[parts.Length + 1];
        var bestEnd = new int[parts.Length + 1];
        for (var start = parts.Length - 1; start >= 0; start--)
        {
            bestScore[start] = bestScore[start + 1];
            if (dateParts[start] || digitCounts[start] == 0) continue;

            var digits = 0;
            var separatorParts = 0;
            var piece = new StringBuilder();
            for (var end = start + 1; end <= parts.Length; end++)
            {
                if (dateParts[end - 1]) break;
                var partDigits = digitCounts[end - 1];
                if (partDigits == 0)
                {
                    separatorParts++;
                    if (separatorParts > maxConsecutiveSeparatorParts) break;
                }
                else separatorParts = 0;

                if (piece.Length > 0) piece.Append(' ');
                piece.Append(parts[end - 1]);
                digits += partDigits;
                if (digits > 15) break;
                if (partDigits == 0 || !IsPhoneCandidate(piece.ToString())) continue;
                var score = digits + bestScore[end];
                if (score > bestScore[start])
                {
                    bestScore[start] = score;
                    bestEnd[start] = end;
                }
            }
        }

        var spans = new List<(int Start, int End)>();
        for (var start = 0; start < parts.Length;)
        {
            if (bestEnd[start] == 0)
            {
                start++;
                continue;
            }
            spans.Add((start, bestEnd[start]));
            start = bestEnd[start];
        }
        return spans;
    }

    private static bool IsDatePart(string part) =>
        DateLike.IsMatch(part) || DateTimePrefix.IsMatch(part);

    /// <summary>Marca tokens de datas ISO/PT mesmo quando a data usa espaços em vez de hífenes.</summary>
    private static bool[] DateParts(string[] parts)
    {
        var flags = parts.Select(IsDatePart).ToArray();
        for (var i = 0; i + 2 < parts.Length; i++)
        {
            if (!IsSpacedDateTriple(parts[i], parts[i + 1], parts[i + 2])) continue;
            flags[i] = flags[i + 1] = flags[i + 2] = true;
        }
        return flags;
    }

    private static bool IsSpacedDateTriple(string a, string b, string c)
    {
        if (!a.All(char.IsDigit) || !b.All(char.IsDigit) || !c.All(char.IsDigit)) return false;
        int year, month, day;
        if (a.Length == 4 && b.Length == 2 && c.Length == 2)
        {
            if (!int.TryParse(a, out year) || !int.TryParse(b, out month) || !int.TryParse(c, out day))
                return false;
        }
        else if (a.Length == 2 && b.Length == 2 && c.Length == 4)
        {
            if (!int.TryParse(a, out day) || !int.TryParse(b, out month) || !int.TryParse(c, out year))
                return false;
        }
        else return false;
        return year is >= 1900 and <= 2100
            && month is >= 1 and <= 12
            && day >= 1
            && day <= DateTime.DaysInMonth(year, month);
    }

    /// <summary>Mixed-case/minúsculas com metade ou mais dígitos parecem serial; modelos com dígitos só no fim ficam técnicos.</summary>
    private static bool IsLikelyFreeSerial(string candidate)
    {
        if (!candidate.Any(char.IsLower)) return true;
        var digits = candidate.Count(char.IsDigit);
        return digits * 2 >= candidate.Length;
    }

    private static bool IsPhoneCandidate(string candidate)
    {
        if (DateLike.IsMatch(candidate) || DateTimePrefix.IsMatch(candidate)) return false;
        var digits = candidate.Count(char.IsDigit);
        var startsPlus = candidate.StartsWith('+');
        var separated = candidate.Any(c => c is ' ' or '-');
        if (digits is 9 or 10)
        {
            if (startsPlus || separated) return true;
            if (!candidate.Contains('.')) return true;
            return IsDotGroupedPhone(candidate, digits);
        }
        return (startsPlus || separated) && digits is >= 11 and <= 15;
    }

    /// <summary>Pontos também separam versões (`231005.007`); telefones com pontos têm grupos de dígitos plausíveis.</summary>
    private static bool IsDotGroupedPhone(string candidate, int digits)
    {
        var groups = candidate.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (groups.Any(g => !g.All(char.IsDigit))) return false;
        if (digits == 9)
            return groups.Length == 3 && groups.All(g => g.Length == 3);
        return groups.Length == 3
            && groups[0].Length == 3 && groups[1].Length == 3 && groups[2].Length == 4;
    }

    internal static bool IsValidImei(string digits)
    {
        if (digits.Length is < 14 or > 16 || digits.Any(c => !char.IsDigit(c))) return false;
        var sum = 0;
        var doubleDigit = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleDigit)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
            doubleDigit = !doubleDigit;
        }
        return sum % 10 == 0;
    }
}
