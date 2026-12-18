using OficinaDiag.Recipes;

namespace OficinaDiag.Install;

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
