using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>O manifesto embutido da manutenção tem de carregar sempre — um JSON inválido aqui é um erro de build lógico, não de runtime.</summary>
public sealed class EmbeddedRecipesTests
{
    [Fact]
    public void ManutencaoEmbutida_CarregaEValida()
    {
        var recipe = EmbeddedRecipes.LoadMaintenance();

        Assert.Equal("maintenance.android", recipe.Id);
        Assert.Null(recipe.Product);
        Assert.False(recipe.IsPaid);
        Assert.NotEmpty(recipe.Steps);
        // a regra DG-1: as escritas de animações exigem input E captura
        var animStep = recipe.Steps.First(s =>
            s.Action == "android.settings.put" &&
            s.Params["key"].GetString() == "window_animation_scale");
        Assert.Equal(2, animStep.When.Count);
        Assert.NotNull(animStep.Undo);
    }

    [Fact]
    public void ManutencaoEmbutida_NaoTemPassosDestrutivos()
    {
        var recipe = EmbeddedRecipes.LoadMaintenance();
        foreach (var step in recipe.Steps)
            Assert.NotEqual(Devices.Exec.DeviceRisk.Destrutivo,
                RecipeActionRegistry.Default.Require(step.Action).Risk);
    }
}
