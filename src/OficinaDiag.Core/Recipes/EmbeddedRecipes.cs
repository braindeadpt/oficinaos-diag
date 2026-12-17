using System.Reflection;

namespace OficinaDiag.Recipes;

/// <summary>
/// Receitas grátis embutidas no assembly do Core. Por serem parte do binário
/// não precisam de assinatura — a confiança é a mesma do próprio executável.
/// </summary>
public static class EmbeddedRecipes
{
    private const string MaintenanceResource = "OficinaDiag.Recipes.Embedded.maintenance.android.json";

    /// <summary>A manutenção/limpeza Android — a primeira receita grátis.</summary>
    public static Recipe LoadMaintenance() => Load(MaintenanceResource);

    private static Recipe Load(string resourceName)
    {
        var assembly = typeof(EmbeddedRecipes).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("recurso embutido em falta: " + resourceName);
        using var reader = new StreamReader(stream);
        return RecipeLoader.Load(reader.ReadToEnd());
    }
}
