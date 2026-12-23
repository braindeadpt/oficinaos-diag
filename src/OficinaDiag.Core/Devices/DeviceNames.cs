namespace OficinaDiag.Devices;

/// <summary>
/// Nome comercial para pessoas, separado dos códigos de modelo usados pelas
/// ferramentas. As props Android vêm muitas vezes com a marca em minúsculas
/// (`samsung`, `xiaomi`); a marca é normalizada uma vez aqui em vez de cada
/// ecrã inventar a sua capitalização.
/// </summary>
public static class DeviceNames
{
    private static readonly Dictionary<string, string> KnownBrands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alcatel"] = "Alcatel",
        ["apple"] = "Apple",
        ["asus"] = "ASUS",
        ["blackview"] = "Blackview",
        ["cat"] = "Cat",
        ["doogee"] = "Doogee",
        ["essential"] = "Essential",
        ["fairphone"] = "Fairphone",
        ["google"] = "Google",
        ["hmd"] = "HMD",
        ["honor"] = "Honor",
        ["huawei"] = "Huawei",
        ["lenovo"] = "Lenovo",
        ["lg"] = "LG",
        ["lge"] = "LG",
        ["meizu"] = "Meizu",
        ["motorola"] = "Motorola",
        ["nokia"] = "Nokia",
        ["nothing"] = "Nothing",
        ["oneplus"] = "OnePlus",
        ["oppo"] = "OPPO",
        ["oukitel"] = "Oukitel",
        ["poco"] = "POCO",
        ["razer"] = "Razer",
        ["realme"] = "realme",
        ["redmi"] = "Redmi",
        ["samsung"] = "Samsung",
        ["sony"] = "Sony",
        ["tcl"] = "TCL",
        ["ulefone"] = "Ulefone",
        ["vivo"] = "vivo",
        ["xiaomi"] = "Xiaomi",
        ["zte"] = "ZTE",
    };

    /// <summary>Marca com capitalização de marca, nunca a forma crua da prop.</summary>
    public static string Brand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var value = raw.Trim();
        if (KnownBrands.TryGetValue(value, out var known)) return known;
        if (value.Any(char.IsUpper)) return char.ToUpperInvariant(value[0]) + value[1..];
        return char.ToUpperInvariant(value[0]) + value[1..];
    }

    /// <summary>
    /// Nome comercial completo. O nome de marketing já é a peça importante;
    /// a marca só se antepõe quando o nome não a inclui («Galaxy A10» →
    /// «Samsung Galaxy A10»). Sem nome resolvido usa o código como último
    /// recurso — a camada técnica continua a mostrá-lo sempre.
    /// </summary>
    public static string Full(DeviceIdentity device)
    {
        var brand = Brand(device.Brand);
        var marketing = device.MarketingName?.Trim() is { Length: > 0 } m
            ? m
            : ModelNameTable.Lookup(device.Model) ?? "";
        if (marketing.Length > 0)
        {
            if (brand.Length == 0
                || brand == "Apple"
                || marketing.StartsWith(brand + " ", StringComparison.OrdinalIgnoreCase))
                return marketing;
            return $"{brand} {marketing}";
        }
        return string.Join(' ', new[] { brand, device.Model?.Trim() }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    /// <summary>Nome comercial seguido do código — só para superfícies técnicas.</summary>
    public static string FullWithModelCode(DeviceIdentity device)
    {
        var full = Full(device);
        var model = device.Model?.Trim() ?? "";
        return full.Length == 0 || model.Length == 0
            || full.Contains(model, StringComparison.OrdinalIgnoreCase)
            ? full
            : $"{full} ({model})";
    }
}
