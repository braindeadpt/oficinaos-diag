using OficinaDiag.Devices;
using OficinaDiag.Install;

namespace OficinaDiag.Presentation;

public enum CorujaCompatibility { NoDevice, Compatible, NotAndroid, UnknownVersion }

/// <summary>Plano puro do ecrã Instalar — sem WPF, para ser testável.</summary>
public sealed record InstallPlan(
    CorujaCompatibility Compatibility,
    string DeviceName,
    string? AndroidVersion,
    TvBoxVerdict TvBox);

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

        var name = !string.IsNullOrWhiteSpace(report.Device.MarketingName)
            ? report.Device.MarketingName!
            : string.Join(' ', new[] { report.Device.Brand, report.Device.Model }
                .Where(p => !string.IsNullOrWhiteSpace(p)));

        var compatibility = !report.Platform.Equals("android", StringComparison.OrdinalIgnoreCase)
            ? CorujaCompatibility.NotAndroid
            : string.IsNullOrWhiteSpace(report.Device.OsVersion)
                ? CorujaCompatibility.UnknownVersion
                : CorujaCompatibility.Compatible;

        return new InstallPlan(compatibility, name, report.Device.OsVersion,
            TvBoxDetection.Evaluate(report));
    }
}
