using OficinaDiag.Devices;
using OficinaDiag.Install;

namespace OficinaDiag.Presentation;

public enum CorujaCompatibility { NoDevice, Compatible, NotAndroid, TooOld, TvBox, UnknownVersion }

/// <summary>Plano puro do ecrã Instalar — sem WPF, para ser testável.</summary>
public sealed record InstallPlan(
    CorujaCompatibility Compatibility,
    string DeviceName,
    string? AndroidVersion,
    TvBoxVerdict TvBox,
    string? Brand = null,
    string? Model = null,
    int? Sdk = null,
    bool Installed = false);

/// <summary>
/// Compatibilidade da Coruja e deteção da box TV Bela a partir do relatório.
/// Não inventa compatibilidade: sem scan pede para ligar o aparelho, e um
/// Android sem versão lida fica como indeterminado em vez de prometer.
/// </summary>
public static class InstallPlanner
{
    public static InstallPlan Build(DeviceReport? report)
    {
        if (report is null)
            return new InstallPlan(CorujaCompatibility.NoDevice, "", null, TvBoxVerdict.Unknown);

        var name = DeviceNames.Full(report.Device);

        var tvBox = TvBoxDetection.Evaluate(report);
        var compatibility = EvaluateCompatibility(report, tvBox);

        return new InstallPlan(compatibility, name, report.Device.OsVersion, tvBox,
            report.Device.Brand, report.Device.Model, SdkLevel(report),
            report.Results.TryGetValue("security.mdm", out var owner) && owner.Value == AndroidDecisions.CorujaOwner);
    }

    /// <summary>Ninguém leu quem manda no telemóvel: o passo foi saltado ou não respondeu.</summary>
    public static bool OwnerUnread(DeviceReport report) =>
        !report.Results.TryGetValue("security.mdm", out var owner) || owner.Status == "skipped";

    /// <summary>Android 9 = API 28 — o mínimo da Coruja (minSdkVersion 28).</summary>
    public const int SdkMinimoCoruja = 28;

    /// <summary>
    /// Compatibilidade pelo nível de API e não pelo texto da versão — um
    /// Android 7/8 de gaveta, o caso principal da Coruja, não pode aparecer
    /// como compatível. Sem nível lido, o número principal da versão em
    /// texto é o fallback (9 ou mais recente serve). Box Android TV não é
    /// para a Coruja de todo — é o cartão da TV Bela.
    /// </summary>
    private static CorujaCompatibility EvaluateCompatibility(DeviceReport report, TvBoxVerdict tvBox)
    {
        if (!report.Platform.Equals("android", StringComparison.OrdinalIgnoreCase))
            return CorujaCompatibility.NotAndroid;
        if (tvBox == TvBoxVerdict.Box)
            return CorujaCompatibility.TvBox;

        if (SdkLevel(report) is { } sdk)
            return sdk >= SdkMinimoCoruja ? CorujaCompatibility.Compatible : CorujaCompatibility.TooOld;

        if (MajorVersion(report.Device.OsVersion) is { } major)
            return major >= 9 ? CorujaCompatibility.Compatible : CorujaCompatibility.TooOld;

        return CorujaCompatibility.UnknownVersion;
    }

    /// <summary>
    /// O nível de API lido pelo coletor — fica no detalhe de «os.version»
    /// («SDK 34, patch …») e é daí que se extrai, fresco ou do histórico,
    /// sem tocar no coletor nem no contrato com a Cloud.
    /// </summary>
    private static int? SdkLevel(DeviceReport report)
    {
        if (!report.Results.TryGetValue("os.version", out var check) || check.Detail is null)
            return null;
        var match = System.Text.RegularExpressions.Regex.Match(check.Detail, @"SDK (\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var sdk) ? sdk : null;
    }

    /// <summary>Número principal de «8.1.0» → 8; lixo ou vazio → null.</summary>
    private static int? MajorVersion(string? osVersion)
    {
        if (string.IsNullOrWhiteSpace(osVersion)) return null;
        var digits = new string(osVersion.Trim().TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var major) ? major : null;
    }
}
