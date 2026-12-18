using OficinaDiag.Recipes;

namespace OficinaDiag.Install;

public sealed record CorujaInstalledVersionResolution(
    string VersionToReport,
    string CatalogVersion,
    bool UsedCatalogFallback);

public static class CorujaCompletionBuilder
{
    public static IReadOnlyDictionary<string, string> AutomaticVerifications(
        IEnumerable<(string? LabelKey, RecipeStepRunStatus Status)> steps)
    {
        var list = steps.ToList();
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["home"] = Map(Find(list, "coruja.step.role.home")),
            ["dialer"] = Map(Find(list, "coruja.step.role.dialer")),
            ["sms"] = Map(Find(list, "coruja.step.verify-sms")),
            ["quiosque"] = Map(Find(list, "coruja.step.owner")),
            ["limpeza"] = Map(Find(list, "coruja.step.cleanup")),
        };
    }

    public static string InstalledVersion(IEnumerable<RecipeArtifactEntry> artifacts) =>
        artifacts.FirstOrDefault(a => a.Id == "coruja-apk")?.Version
        ?? artifacts.FirstOrDefault()?.Version
        ?? "0.0.0";

    /// <summary>O versionName real lido do <c>dumpsys package</c>, ou null em falta.</summary>
    public static string? ParseVersionName(string? dumpsysPackageOutput)
    {
        if (string.IsNullOrWhiteSpace(dumpsysPackageOutput)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(
            dumpsysPackageOutput, @"versionName=([^\s]+)");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// A versão a reportar no complete é a que corre no aparelho (ex. 3.4.2).
    /// A Cloud exige x.y.z e não aceita campos extra no corpo: quando a leitura
    /// falha ou o formato não serve, cai para a versão do catálogo — a versão
    /// real lida (ou a falta dela) fica registada localmente pelo chamador.
    /// </summary>
    public static CorujaInstalledVersionResolution ResolveInstalledVersion(
        string? deviceVersionName, IEnumerable<RecipeArtifactEntry> artifacts)
    {
        var catalog = InstalledVersion(artifacts);
        if (!string.IsNullOrWhiteSpace(deviceVersionName)
            && System.Text.RegularExpressions.Regex.IsMatch(deviceVersionName, @"^\d+\.\d+\.\d+$"))
            return new CorujaInstalledVersionResolution(deviceVersionName, catalog, UsedCatalogFallback: false);
        return new CorujaInstalledVersionResolution(catalog, catalog, UsedCatalogFallback: true);
    }

    private static RecipeStepRunStatus? Find(
        List<(string? LabelKey, RecipeStepRunStatus Status)> steps,
        string labelKey) =>
        steps.FirstOrDefault(s => s.LabelKey == labelKey).Status;

    private static string Map(RecipeStepRunStatus? status) => status switch
    {
        RecipeStepRunStatus.Ok => "ok",
        RecipeStepRunStatus.Warning or RecipeStepRunStatus.Failed => "falhou",
        _ => "nao_aplicavel",
    };
}
