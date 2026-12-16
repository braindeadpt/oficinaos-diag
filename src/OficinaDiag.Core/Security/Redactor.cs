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
    // A heurística livre fica em serials uppercase; seriais conhecidos mixed-case são apanhados antes como valores exatos.
    private static readonly Regex SerialCandidate = new(
        @"\b(?=[A-Z0-9]*[A-Z])(?=[A-Z0-9]*\d)[A-Z0-9]{8,20}\b", RegexOptions.Compiled);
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
    /// </summary>
    public static string? RedactText(string? text, IEnumerable<string?>? sensitiveValues = null) =>
        RedactText(text, sensitiveValues, maskSerialCandidates: true);

    private static string? RedactText(
        string? text, IEnumerable<string?>? sensitiveValues, bool maskSerialCandidates)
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
        if (maskSerialCandidates)
            result = SerialCandidate.Replace(result, m => MaskValue(m.Value));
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
        if (IsPhoneCandidate(candidate)) return MaskValue(candidate);
        var pieces = SplitPhoneCompound(candidate);
        return pieces is null ? candidate : string.Join(' ', pieces.Select(MaskValue));
    }

    /// <summary>Reparte um match inválido como `912345678 923456789`; um telefone válido já saiu acima.</summary>
    private static List<string>? SplitPhoneCompound(string candidate)
    {
        var parts = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var chosen = new List<(int Start, int End)>();
        return TryPartitionPhones(parts, 0, chosen)
            ? chosen.Select(span => string.Join(' ', parts[span.Start..span.End])).ToList()
            : null;
    }

    private static bool TryPartitionPhones(string[] parts, int start, List<(int Start, int End)> chosen) =>
        TryPartitionPhones(parts, start, chosen, new Dictionary<int, bool>());

    private static bool TryPartitionPhones(
        string[] parts, int start, List<(int Start, int End)> chosen, Dictionary<int, bool> memo)
    {
        if (start == parts.Length) return chosen.Count > 0;
        if (memo.TryGetValue(start, out var impossible) && impossible) return false;

        var digits = 0;
        for (var end = start + 1; end <= parts.Length; end++)
        {
            digits += parts[end - 1].Count(char.IsDigit);
            if (digits > 15) break;
            var piece = string.Join(' ', parts[start..end]);
            if (!IsPhoneCandidate(piece)) continue;
            chosen.Add((start, end));
            if (TryPartitionPhones(parts, end, chosen, memo)) return true;
            chosen.RemoveAt(chosen.Count - 1);
        }
        memo[start] = false;
        return false;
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
