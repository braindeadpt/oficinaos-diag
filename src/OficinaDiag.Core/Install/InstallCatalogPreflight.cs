using System.Text.Json;
using OficinaDiag.Recipes;

namespace OficinaDiag.Install;

/// <summary>Resultado da validação do catálogo antes de abrir o plano.</summary>
internal sealed record InstallCatalogPreflight(
    bool Ok,
    string? MessageKey,
    string? TechnicalDetail)
{
    public static InstallCatalogPreflight Valid { get; } = new(true, null, null);
}

/// <summary>
/// Pré-verificação do catálogo pago: o plano só abre quando todos os artefactos
/// que a receita referencia foram entregues no claim e passam a mesma validação
/// estática que o ArtifactStore volta a aplicar antes do download. Nenhuma
/// exceção de validação é contornada aqui — http fora de loopback continua
/// proibido, porque um APK atravessaria a rede sem autenticação de transporte.
/// </summary>
internal static class InstallCatalogPreflightChecker
{
    public static InstallCatalogPreflight Validate(Recipe recipe, LicenseClaim claim)
    {
        if (claim.RecipeEnvelope is null)
            return new InstallCatalogPreflight(false, "install.catalog.recipe",
                "o claim não trouxe envelope de receita");

        var (required, templated) = CollectArtifactIds(recipe);

        if (templated.Count > 0)
            return new InstallCatalogPreflight(false, "install.catalog.recipe",
                "artifactId por resolver antes do plano: " + string.Join(", ", templated));

        foreach (var id in required.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (claim.Artifacts.All(a => a.Id != id))
                return new InstallCatalogPreflight(false, "install.catalog.artifactmissing",
                    "artifactId «" + id + "» referenciado pela receita não veio no claim");
        }

        foreach (var artifact in claim.Artifacts)
        {
            try
            {
                ArtifactStore.ValidateEntry(artifact);
            }
            catch (ArtifactStoreException ex)
            {
                // Um endereço errado é do servidor: nenhum ficheiro chegou a ser verificado.
                return new InstallCatalogPreflight(false,
                    ex.Reason.StartsWith("url-", StringComparison.Ordinal)
                        ? "install.catalog.server" : "install.catalog.artifactinvalid",
                    artifact.Id + ": " + ex.Message);
            }
        }

        return InstallCatalogPreflight.Valid;
    }

    /// <summary>Os artefactos literais que a receita referencia — usado pela
    /// pré-verificação e pelo pré-download antes de o plano abrir.</summary>
    public static IReadOnlyList<string> RequiredArtifactIds(Recipe recipe) =>
        CollectArtifactIds(recipe).Required.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private static (HashSet<string> Required, List<string> Templated) CollectArtifactIds(Recipe recipe)
    {
        var required = new HashSet<string>(StringComparer.Ordinal);
        var templated = new List<string>();
        foreach (var step in recipe.Steps)
        {
            Collect(step.Action, step.Params, required, templated);
            if (step.Verify is not null) Collect(step.Verify.Action, step.Verify.Params, required, templated);
            if (step.Undo is not null) Collect(step.Undo.Action, step.Undo.Params, required, templated);
        }
        return (required, templated);
    }

    private static void Collect(
        string actionId,
        IReadOnlyDictionary<string, JsonElement> values,
        HashSet<string> required,
        List<string> templated)
    {
        RecipeActionDefinition action;
        try
        {
            action = RecipeActionRegistry.Default.Require(actionId);
        }
        catch (RecipeValidationException)
        {
            return; // o loader já rejeita ação desconhecida; aqui não há nada novo a validar
        }

        foreach (var spec in action.Parameters.Where(p => p.Type == RecipeParamType.ArtifactId))
        {
            if (!values.TryGetValue(spec.Name, out var value) || value.ValueKind != JsonValueKind.String)
                continue;
            var id = value.GetString() ?? "";
            if (RecipeValueTemplates.ContainsTemplate(id)) templated.Add(id);
            else required.Add(id);
        }
    }
}
