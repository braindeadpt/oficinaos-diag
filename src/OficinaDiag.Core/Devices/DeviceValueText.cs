using System.Text.RegularExpressions;

namespace OficinaDiag.Devices;

/// <summary>
/// Converte tokens devolvidos pelo sistema operativo em texto que uma pessoa
/// de balcão percebe. É só apresentação simples: os valores crus continuam
/// no relatório e nas linhas técnicas, porque alguns são dados de máquina ou
/// compõem o histórico já gravado.
/// </summary>
public static class DeviceValueText
{
    private static readonly Regex CrashCounts = new(
        @"^(\d+) app crashes?, (\d+) ANRs?, (\d+) de sistema$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CrashCountsPartial = new(
        @"^(\d+) app crashes? — ANRs/sistema por recolher$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SystemCrashCount = new(@"falhas de sistema: (\d+)$", RegexOptions.Compiled);

    private static readonly Regex IosCrashCounts = new(
        @"^(\d+) apps?, (\d+) jetsam$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex IosIdentitySuffix = new(
        @"\s+\([A-Za-z0-9][A-Za-z0-9,.\-]*\)$", RegexOptions.Compiled);
    private static readonly Regex AuditPermissionNames = new(
        @"\b(?:android\.permission\.)?(SEND_SMS|RECEIVE_SMS|READ_SMS|READ_CONTACTS|WRITE_CONTACTS|GET_ACCOUNTS|READ_CALL_LOG|WRITE_CALL_LOG|PROCESS_OUTGOING_CALLS|ANSWER_PHONE_CALLS|READ_PHONE_STATE|READ_PHONE_NUMBERS)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AuditPackageNames = new(
        @"(?<![A-Za-z0-9_])([a-z][a-z0-9_]*(?:\.[A-Za-z0-9_]+)+)(?:/[^\s,;)]+)?",
        RegexOptions.Compiled);

    /// <summary>O número e a unidade ficam na mesma linha («62 °C» nunca parte a meio).</summary>
    public static string KeepUnits(string text) => text
        .Replace(" °C", "\u00A0°\u2060C").Replace(" %", "\u00A0%")
        .Replace(" GB", "\u00A0GB").Replace(" Go", "\u00A0Go");

    /// <summary>
    /// Frase com maiúscula inicial. Nomes como «iOS» ou «eSIM» e códigos como
    /// «arm64-v8a» ficam como são.
    /// </summary>
    public static string Sentence(string text)
    {
        if (text.Length < 2 || !char.IsLower(text[0]) || char.IsUpper(text[1])) return text;
        var word = text.Split(' ', ',', ':', ';')[0];
        return word.All(char.IsLetter) ? char.ToUpper(text[0], System.Globalization.CultureInfo.InvariantCulture) + text[1..] : text;
    }

    private static readonly Regex TightUnit = new(@"(?<=\d) ?(%|°C)", RegexOptions.Compiled);
    private static readonly Regex PointDecimal = new(@"(?<=\d)\.(?=\d+[ \u00A0]?(?:%|°|V\b|A\b|W\b|[KMGT]B\b))", RegexOptions.Compiled);

    /// <summary>
    /// Medição como se escreve na língua do ecrã: «81,2 GB», «94 %». O relatório
    /// guarda sempre o valor original.
    /// </summary>
    public static string? ForScreen(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var spaced = TightUnit.Replace(text, " $1");
        return KeepUnits(L10n.Current == "en" ? spaced : PointDecimal.Replace(spaced, ","));
    }

    /// <summary>
    /// Valor para as camadas simples. Só se traduzem enumerados estáveis do
    /// sistema; identificadores, endereços, contagens já formatadas e texto
    /// livre ficam intactos. Para os enumerados, um token fora da tabela é
    /// honestamente «desconhecido» — nunca inglês cru no perfil simples.
    /// </summary>
    public static string? Simple(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var v = value.Trim();
        return key switch
        {
            "battery.health" => BatteryHealth(v),
            "battery.status" => BatteryStatus(v),
            "battery.technology" => BatteryTechnology(v),
            "device.sim" => SimStates(v),
            "security.bootloader" => Bootloader(v),
            "security.build" => BuildTags(v),
            "security.selinux" => Selinux(v),
            "security.crypto" => Crypto(v),
            "device.activation" => Activation(v),
            "security.password" => Password(v),
            "device.telephony" => Telephony(v),
            "logs.crashes" => CrashLogCounts(v),
            "identity.model" => WithoutIdentityCode(v),
            "perf.thermal" => v.Replace("SoC pico", "processador até").Replace("célula pico", "bateria até")
                .Replace(" °C", "°C").Replace("°C", " °C"),
            _ => value,
        };
    }

    /// <summary>
    /// Detalhe para as camadas simples. Algumas notas antigas eram a própria
    /// explicação do enum Android em inglês; traduzir o valor sem limpar essa
    /// nota deixava o inglês visível na expansão do cartão.
    /// </summary>
    public static string? Detail(string key, string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return detail;
        var d = detail.Trim();
        if (key == "security.bootloader"
            && d.StartsWith("Bootloader verification state", StringComparison.OrdinalIgnoreCase))
            return "estado de verificação do arranque reportado pelo aparelho";
        if (key == "security.build"
            && d.StartsWith("Test-keys build", StringComparison.OrdinalIgnoreCase))
            return "compilação assinada com chaves de teste; software modificado";
        if (key == "battery.status")
        {
            if (d.Equals("fonte: AC", StringComparison.OrdinalIgnoreCase)) return "fonte: carregador de parede";
            if (d.Equals("fonte: wireless", StringComparison.OrdinalIgnoreCase)) return "fonte: carregamento sem fios";
        }
        if (key == "security.password" && d.StartsWith("true =", StringComparison.OrdinalIgnoreCase))
            return "código de desbloqueio definido";
        if (key.StartsWith("security.audit.", StringComparison.Ordinal))
            return AuditDetail(key, d);
        return detail;
    }

    /// <summary>
    /// Nas auditorias com inventário de apps, a identificação é parte da ação
    /// («qual app rever?»). O perfil simples não pode levar pacotes/permissões
    /// crus, mas também não pode reduzir tudo à recomendação genérica: usa um
    /// rótulo curto derivado do pacote e traduz as permissões sensíveis.
    /// </summary>
    private static string? AuditDetail(string key, string detail)
    {
        var separator = detail.LastIndexOf(" — ", StringComparison.Ordinal);
        var guidance = separator >= 0 && separator + 3 < detail.Length ? detail[(separator + 3)..] : null;
        var inventoryKey = key is "security.audit.sideload" or "security.audit.permissions"
            or "security.audit.installpackages" or "security.audit.accessibility"
            or "security.audit.disabled";
        if (!inventoryKey || separator < 0) return guidance;
        var subject = detail[..separator];
        if (!AuditPackageNames.IsMatch(subject)) return guidance;
        var readable = AuditPermissionNames.Replace(subject,
            m => AuditPermissionLabel(m.Groups[1].Value));
        readable = AuditPackageNames.Replace(readable,
            m => AuditPackageLabel(m.Groups[1].Value));
        readable = readable.Replace(" (via origem desconhecida)", " (origem desconhecida)", StringComparison.Ordinal);
        readable = readable.Replace(" (via ", " (origem: ", StringComparison.Ordinal);
        return guidance is null ? readable : $"{readable} — {guidance}";
    }

    private static string AuditPermissionLabel(string permission) => permission.ToUpperInvariant() switch
    {
        "SEND_SMS" => "enviar SMS",
        "RECEIVE_SMS" => "receber SMS",
        "READ_SMS" => "ler SMS",
        "READ_CONTACTS" => "ler contactos",
        "WRITE_CONTACTS" => "alterar contactos",
        "GET_ACCOUNTS" => "ver contas",
        "READ_CALL_LOG" => "ler o registo de chamadas",
        "WRITE_CALL_LOG" => "alterar o registo de chamadas",
        "PROCESS_OUTGOING_CALLS" => "gerir chamadas feitas",
        "ANSWER_PHONE_CALLS" => "atender chamadas",
        "READ_PHONE_STATE" => "ler o estado do telefone",
        "READ_PHONE_NUMBERS" => "ler números de telefone",
        _ => "permissão sensível",
    };

    private static string AuditPackageLabel(string package)
    {
        var store = package switch
        {
            "com.android.vending" => "Play Store",
            "com.sec.android.app.samsungapps" => "Galaxy Store",
            "com.xiaomi.mipicks" => "GetApps",
            "com.huawei.appmarket" => "AppGallery",
            "com.amazon.venezia" => "Amazon Appstore",
            _ => null,
        };
        if (store is not null) return store;
        var parts = package.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var skip = parts.Length > 1 && parts[0] is "com" or "org" or "net" or "io" or "br" or "pt" ? 1 : 0;
        var words = string.Join(' ', parts.Skip(skip));
        return $"app “{(words.Length == 0 ? package : words)}”";
    }

    private static string BatteryHealth(string value)
    {
        if (Regex.IsMatch(value, @"^\d{1,3}\s*%$")) return value; // iOS legacy: percentagem, não enum
        return value.ToLowerInvariant() switch
        {
            "good" or "bom" or "boa" or "warm" or "cool" => "Boa",
            "overheat" or "overheating" or "hot" => "Sobreaquecida",
            "dead" => "Avariada",
            "over voltage" or "over-voltage" or "overvoltage" => "Tensão excessiva",
            "cold" => "Fria",
            "calibration required" => "a precisar de calibração",
            "unspecified failure" or "failure" => "Falha",
            "unknown" or "desconhecido" or "desconhecida" => "Desconhecida",
            _ => "Desconhecida",
        };
    }

    private static string BatteryStatus(string value) => value.ToLowerInvariant() switch
    {
        "charging" or "a carregar" => "a carregar",
        "discharging" or "a descarregar" => "a descarregar",
        "not charging" or "sem carga" => "sem carga",
        "full" or "cheia" => "cheia",
        "unknown" or "desconhecido" => "desconhecido",
        _ => "desconhecido",
    };

    private static string BatteryTechnology(string value) => value.ToLowerInvariant() switch
    {
        "li-ion" or "liion" or "lithium-ion" or "lithium ion" => "iões de lítio",
        "li-poly" or "lipo" or "li-po" or "lithium-polymer" or "lithium polymer" => "polímero de lítio",
        "nimh" or "ni-mh" => "níquel-metal-hidreto",
        _ => "desconhecida",
    };

    private static readonly Dictionary<string, string> SimLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["READY"] = "cartão pronto",
        ["LOADED"] = "cartão pronto",
        ["ABSENT"] = "sem cartão",
        ["NO_SIM"] = "sem cartão",
        ["PIN_REQUIRED"] = "a pedir o PIN do cartão",
        ["PUK_REQUIRED"] = "a pedir o PUK do cartão",
        ["NETWORK_LOCKED"] = "bloqueado à operadora",
        ["PERM_DISABLED"] = "cartão bloqueado de vez",
        ["NOT_READY"] = "ainda não está pronto",
        ["CARD_IO_ERROR"] = "erro de leitura do cartão",
        ["CARD_RESTRICTED"] = "bloqueado à operadora",
        ["UNKNOWN"] = "desconhecido",
        ["NotReady"] = "ainda não está pronto",
        ["NoSIM"] = "sem cartão",
        ["PINLocked"] = "a pedir o PIN do cartão",
        ["PUKLocked"] = "a pedir o PUK do cartão",
        ["kCTSIMSupportSIMStatusReady"] = "cartão pronto",
        ["kCTSIMSupportSIMStatusNotReady"] = "ainda não está pronto",
        ["kCTSIMSupportSIMStatusNoSIM"] = "sem cartão",
        ["kCTSIMSupportSIMStatusPINLocked"] = "a pedir o PIN do cartão",
        ["kCTSIMSupportSIMStatusPUKLocked"] = "a pedir o PUK do cartão",
    };

    private static string SimStates(string value)
    {
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return value;
        var labels = parts.Select(p => SimLabels.TryGetValue(p, out var label) ? label : "desconhecido")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return string.Join("; ", labels);
    }

    private static string Bootloader(string value) => value.ToLowerInvariant() switch
    {
        "prop ausente" => value,
        "green" => "verificado e bloqueado",
        "orange" => "desbloqueado",
        "yellow" => "verificado com chaves personalizadas",
        "red" => "falha de verificação",
        "locked" => "bloqueado",
        "unlocked" => "desbloqueado",
        _ => "desconhecido",
    };

    private static string BuildTags(string value)
    {
        // O Android pode reportar tags combinadas («release-keys,test-keys»):
        // uma compilação de produção assinada também com chaves de teste é um
        // achado real e não pode cair no saco genérico do «desconhecida».
        var lower = value.ToLowerInvariant();
        if (lower.Contains(','))
        {
            if (lower.Contains("test-keys")) return "compilação com chaves de teste";
            if (lower.Contains("dev-keys")) return "compilação com chaves de desenvolvimento";
            if (lower.Contains("release-keys")) return "compilação de produção";
            return "desconhecida";
        }
        return lower switch
        {
            "release-keys" => "compilação de produção",
            "test-keys" => "compilação de teste",
            "dev-keys" => "compilação de desenvolvimento",
            _ => "desconhecida",
        };
    }

    private static string Selinux(string value) => value.ToLowerInvariant() switch
    {
        "enforcing" => "ativo",
        "permissive" => "modo permissivo",
        "disabled" => "desativado",
        _ => "desconhecido",
    };

    private static string Crypto(string value) => value.ToLowerInvariant() switch
    {
        "encrypted" => "encriptada",
        "unencrypted" => "não encriptada",
        "unsupported" => "não suportada",
        _ => "desconhecida",
    };

    private static string Activation(string value) => value.ToLowerInvariant() switch
    {
        "activated" => "ativado",
        "unactivated" or "not activated" => "por ativar",
        _ => "desconhecido",
    };

    private static string Password(string value) => value.ToLowerInvariant() switch
    {
        "true" or "1" or "yes" => "com código de desbloqueio",
        "false" or "0" or "no" => "sem código de desbloqueio",
        _ => value,
    };

    private static string Telephony(string value) => value.ToLowerInvariant() switch
    {
        "wi-fi only (ipad)" or "wifi only (ipad)" or "wi-fi only" => "só Wi-Fi",
        _ => value,
    };

    public static string CrashCountsText(int apps, int anrs, int system) =>
        $"falhas de aplicações: {apps}; bloqueios de aplicações (ANR): {anrs}; falhas de sistema: {system}";

    public static string CrashCountsPartialText(int apps) =>
        $"falhas de aplicações: {apps}; bloqueios e falhas de sistema por recolher";

    public static string IosCrashCountsText(int apps, int jetsam) =>
        $"falhas de aplicações: {apps}; encerramentos por memória: {jetsam}";

    private static string CrashLogCounts(string value)
    {
        var m = CrashCounts.Match(value);
        if (m.Success)
            return CrashCountsText(Count(m.Groups[1].Value), Count(m.Groups[2].Value), Count(m.Groups[3].Value));
        m = CrashCountsPartial.Match(value);
        if (m.Success)
            return CrashCountsPartialText(Count(m.Groups[1].Value));
        m = IosCrashCounts.Match(value);
        if (m.Success)
            return IosCrashCountsText(Count(m.Groups[1].Value), Count(m.Groups[2].Value));
        return value;
    }

    public static int? SystemCrashes(string? value) =>
        SystemCrashCount.Match(CrashLogCounts(value ?? "")) is { Success: true } m ? Count(m.Groups[1].Value) : null;

    private static int Count(string digits) => int.TryParse(digits, out var count) ? count : 0;

    private static string WithoutIdentityCode(string value) =>
        IosIdentitySuffix.Replace(value, "").Trim();
}
