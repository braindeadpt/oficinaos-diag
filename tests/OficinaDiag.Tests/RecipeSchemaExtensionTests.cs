using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Extensões mínimas do esquema para a manutenção declarativa (DG-2b):
/// input booleano, input escondido, opções dinâmicas, captura por conteúdo
/// e condição de existência de captura. Cada regra tem um teste que falhava
/// se a validação desaparecesse.
/// </summary>
public sealed class RecipeSchemaExtensionTests
{
    [Fact]
    public void InputBooleano_CarregaComDefault()
    {
        var recipe = RecipeLoader.Load(ManifestWithInput("""
            { "id": "trim", "type": "boolean", "required": false, "default": "true", "label": "maint.act.trim" }
            """, """
            "when": { "input": "trim", "equals": "true" },
            """));

        var input = Assert.Single(recipe.Inputs);
        Assert.Equal(RecipeInputType.Boolean, input.Type);
        Assert.Equal("true", input.DefaultValue);
        Assert.Equal("true", recipe.Steps[0].When[0].EqualsValue);
    }

    [Fact]
    public void InputBooleanoComDefaultInvalido_Recusa()
    {
        Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(ManifestWithInput(
            """{ "id": "trim", "type": "boolean", "required": false, "default": "sim", "label": "maint.act.trim" }""", "")));
    }

    [Fact]
    public void InputEscondidoNaoExigeLabelMasAceita()
    {
        var recipe = RecipeLoader.Load(ManifestWithInput(
            """{ "id": "restore_window", "type": "text", "required": false, "hidden": true }""", ""));

        Assert.True(recipe.Inputs[0].Hidden);
    }

    [Fact]
    public void OptionsFromEscolhaMultipla_CarregaComAcaoDeLeitura()
    {
        var recipe = RecipeLoader.Load(ManifestWithInput("""
            {
              "id": "pacotes",
              "type": "choice",
              "multiple": true,
              "required": false,
              "label": "maint.apps",
              "optionsFrom": {
                "action": "android.list-packages",
                "params": { "userOnly": true, "userZero": false },
                "stripPrefix": "package:"
              }
            }
            """, ""));

        var source = recipe.Inputs[0].OptionsFrom;
        Assert.NotNull(source);
        Assert.Equal("android.list-packages", source!.Action);
        Assert.Equal("package:", source.StripPrefix);
    }

    [Fact]
    public void OptionsFromComAcaoDeEscrita_Recusa()
    {
        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(ManifestWithInput("""
            {
              "id": "pacotes",
              "type": "choice",
              "multiple": true,
              "required": false,
              "label": "maint.apps",
              "optionsFrom": { "action": "android.trim-caches", "params": {} }
            }
            """, "")));
        Assert.Contains("não é de leitura", ex.Message);
    }

    [Fact]
    public void OptionsFromEmInputDeTexto_Recusa()
    {
        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(ManifestWithInput("""
            {
              "id": "texto",
              "type": "text",
              "required": false,
              "optionsFrom": { "action": "android.list-packages", "params": {} }
            }
            """, "")));
        Assert.Contains("só existe em choice", ex.Message);
    }

    [Fact]
    public void CapturaPorConteudo_Carrega()
    {
        var recipe = RecipeLoader.Load(ManifestWithCaptures("""
            "before_mem": { "contains": "MemAvailable:" },
            "before_df": 1
            """));

        var captures = recipe.Steps[0].Captures;
        Assert.Null(captures["before_mem"].Line);
        Assert.Equal("MemAvailable:", captures["before_mem"].Contains);
        Assert.Equal(1, captures["before_df"].Line);
    }

    [Fact]
    public void CapturaComObjetoDesconhecido_Recusa()
    {
        Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(ManifestWithCaptures(
            "\"bad\": { \"regex\": \".*\" }")));
    }

    [Fact]
    public void WhenComExistsEmCaptura_Carrega()
    {
        var recipe = RecipeLoader.Load(ManifestWithInput("", """
            "captures": { "before_window": 0 },
            "when": { "capture": "before_window", "exists": true },
            """));

        var when = recipe.Steps[0].When[0];
        Assert.True(when.Exists);
        Assert.True(when.IsCapture);
    }

    [Fact]
    public void WhenComExistsEmInput_Recusa()
    {
        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(ManifestWithInput(
            """{ "id": "trim", "type": "boolean", "required": false, "label": "maint.act.trim" }""",
            """
            "when": { "input": "trim", "exists": true },
            """)));
        Assert.Contains("só existe para capturas", ex.Message);
    }

    [Fact]
    public void WhenComEqualsEExists_Recusa()
    {
        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(ManifestWithInput("", """
            "when": { "capture": "x", "exists": true, "equals": "1" },
            """)));
        Assert.Contains("exatamente de equals ou exists", ex.Message);
    }

    private static string ManifestWithInput(string inputJson, string stepExtra) => $$"""
    {
      "schemaVersion": 1,
      "id": "test.schemaext",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [{{inputJson}}],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "low_power", "value": "1" },
          "label": "maint.act.saver",
          {{stepExtra}}
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private static string ManifestWithCaptures(string capturesJson) => $$"""
    {
      "schemaVersion": 1,
      "id": "test.schemaext",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.read-meminfo",
          "params": {},
          "label": "maint.snap.ram",
          "captures": { {{capturesJson}} },
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;
}
