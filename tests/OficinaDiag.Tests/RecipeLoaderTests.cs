using System.Text.Json;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O manifesto é a fronteira de segurança das receitas: cada regra de
/// carregamento tem um teste que falhava se a regra desaparecesse.
/// </summary>
public sealed class RecipeLoaderTests
{
    private const string ValidManifest = """
    {
      "schemaVersion": 1,
      "id": "test.basic",
      "version": "1.0.1",
      "product": null,
      "platforms": ["android"],
      "minSdk": 23,
      "profiles": ["tecnico"],
      "inputs": [
        {
          "id": "pacotes",
          "type": "choice",
          "multiple": true,
          "choices": [],
          "label": "maint.apps"
        }
      ],
      "prechecks": [
        {
          "action": "android.getprop",
          "params": { "property": "ro.build.version.sdk" },
          "label": "maint.snap.storage",
          "expect": { "op": "numberAtLeast", "value": 23 }
        }
      ],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "low_power", "value": "1" },
          "label": "maint.act.saver",
          "verify": {
            "action": "android.settings.get",
            "params": { "namespace": "global", "key": "low_power" },
            "expect": { "op": "equals", "value": "1" }
          },
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "low_power", "value": "0" }
          },
          "onFail": "retry(2)",
          "timeoutMs": 9000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    [Fact]
    public void ManifestoValido_CarregaComModeloTipado()
    {
        var recipe = RecipeLoader.Load(ValidManifest);

        Assert.Equal("test.basic", recipe.Id);
        Assert.Equal("1.0.1", recipe.Version);
        Assert.Null(recipe.Product);
        Assert.Equal(RecipePlatform.Android, Assert.Single(recipe.Platforms));
        Assert.Equal(23, recipe.MinSdk);
        var input = Assert.Single(recipe.Inputs);
        Assert.Equal("pacotes", input.Id);
        Assert.True(input.Multiple);
        var precheck = Assert.Single(recipe.Prechecks);
        Assert.Equal("android.getprop", precheck.Action);
        Assert.Equal(RecipeExpectationKind.NumberAtLeast, precheck.Expect!.Kind);
        var step = Assert.Single(recipe.Steps);
        Assert.Equal("android.settings.put", step.Action);
        Assert.Equal(RecipeOnFailKind.Retry, step.OnFail.Kind);
        Assert.Equal(2, step.OnFail.Retries);
        Assert.Equal("android.settings.put", step.Undo!.Action);
    }

    [Fact]
    public void ExemploDaCoruja_CabeNoEsquemaSemShellLivre()
    {
        var json = Repo.Read("tests", "OficinaDiag.Tests", "Fixtures", "recipes", "coruja-exemplo.json");

        var recipe = RecipeLoader.Load(json);

        Assert.Equal("coruja", recipe.Product);
        Assert.Equal(1, recipe.PointOfNoReturn);
        Assert.Equal("android.install", recipe.Steps[0].Action);
        Assert.Equal("coruja-apk", recipe.Steps[0].Params["artifactId"].GetString());
        Assert.Equal("android.set-device-owner", recipe.Steps[1].Action);
        Assert.Equal("maint.confirm", recipe.Steps[1].ConfirmKey);
        Assert.Contains(recipe.Steps, s => s.Action == "android.role.add-holder"
            && s.Params["role"].GetString() == "DIALER");
        Assert.DoesNotContain(recipe.Steps.SelectMany(s => s.Params.Keys), name => name is "path" or "apkPath" or "shell");
    }

    [Fact]
    public void NumeroNaoFinito_RecusaAManifesto()
    {
        foreach (var swap in new[]
        {
            ("\"default\": \"2\"", "\"default\": \"NaN\""),
            ("\"min\": 0", "\"min\": 1e999"),
            ("\"max\": 10", "\"max\": 1e999"),
            ("\"default\": \"2\"", "\"default\": \"1e999\""),
        })
        {
            var json = NumberInputManifest.Replace(swap.Item1, swap.Item2);
            Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        }
    }

    private const string NumberInputManifest = """
    {
      "schemaVersion": 1,
      "id": "test.loader.number",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [
        {
          "id": "nivel",
          "type": "number",
          "required": false,
          "label": "maint.apps",
          "default": "2",
          "min": 0,
          "max": 10
        }
      ],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "low_power", "value": "1" },
          "label": "maint.act.saver",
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

    [Fact]
    public void AcaoDesconhecida_RecusaAManifesto()
    {
        var json = ValidManifest.Replace("android.settings.put", "android.shell.livre");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("ação desconhecida", ex.Message);
    }

    [Fact]
    public void ParametroDesconhecido_RecusaAManifesto()
    {
        var json = ValidManifest.Replace(
            "\"key\": \"low_power\", \"value\": \"1\"",
            "\"key\": \"low_power\", \"value\": \"1\", \"shell\": \"rm -rf /\"");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("parâmetro desconhecido", ex.Message);
    }

    [Fact]
    public void ParametroEmFalta_RecusaAManifesto()
    {
        var json = ValidManifest.Replace(
            "\"namespace\": \"global\", \"key\": \"low_power\", \"value\": \"1\"",
            "\"namespace\": \"global\", \"key\": \"low_power\"");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("falta o parâmetro", ex.Message);
    }

    [Fact]
    public void ParametroInvalido_RecusaAManifesto()
    {
        var json = ValidManifest.Replace("\"value\": \"1\"", "\"value\": \"1;rm -rf /\"");

        Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
    }

    [Fact]
    public void PrecheckDeEscrita_RecusaAManifesto()
    {
        var json = ValidManifest.Replace("android.getprop", "android.settings.put")
            .Replace("\"property\": \"ro.build.version.sdk\"", "\"namespace\": \"global\", \"key\": \"low_power\", \"value\": \"1\"");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("não é de leitura", ex.Message);
    }

    [Fact]
    public void PassoDestrutivoSemConfirmacao_RecusaAManifesto()
    {
        var json = DestructiveManifest().Replace("\"confirmKey\": \"maint.confirm\",", "");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("exige confirmKey", ex.Message);
    }

    [Fact]
    public void UndoDestrutivo_RecusaAManifesto()
    {
        var json = System.Text.RegularExpressions.Regex.Replace(
            ValidManifest,
            "\"action\": \"android.settings.put\",\\s+\"params\": \\{ \"namespace\": \"global\", \"key\": \"low_power\", \"value\": \"0\" \\}",
            "\"action\": \"android.uninstall\",\n            \"params\": { \"package\": \"com.exemplo.app\", \"keepData\": true }",
            System.Text.RegularExpressions.RegexOptions.None,
            TimeSpan.FromSeconds(1));

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("ação destrutiva", ex.Message);
    }

    [Fact]
    public void PontoSemRetornoDepoisDoDestrutivo_RecusaAManifesto()
    {
        var json = DestructiveManifest().Replace("\"pointOfNoReturn\": 1", "\"pointOfNoReturn\": 2");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("antes de qualquer passo Destrutivo", ex.Message);
    }

    [Fact]
    public void ChaveL10nEmFalta_RecusaAManifesto()
    {
        var json = ValidManifest.Replace("\"title\": \"maint.title\"", "\"title\": \"recipe.chave.inexistente\"");

        var ex = Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
        Assert.Contains("chave L10n", ex.Message);
    }

    [Fact]
    public void AndroidInstall_NaoAceitaCaminhoSoltoNoManifesto()
    {
        var definition = RecipeActionRegistry.Default.Require("android.install");

        var ex = Assert.Throws<RecipeValidationException>(() => definition.ValidateParams(
            new Dictionary<string, JsonElement>
            {
                ["apkPath"] = JsonDocument.Parse("\"artifacts/app.apk\"").RootElement.Clone(),
            }, allowTemplates: true));
        Assert.Contains("parâmetro desconhecido", ex.Message);
    }

    [Fact]
    public void RiscosDoCatalogo_EstavamCertosParaAsAcoesDaCoruja()
    {
        Assert.Equal(DeviceRisk.Reversivel, RecipeActionRegistry.Default.Require("android.install").Risk);
        Assert.Equal(DeviceRisk.Destrutivo, RecipeActionRegistry.Default.Require("android.set-device-owner").Risk);
        Assert.Equal(DeviceRisk.Reversivel, RecipeActionRegistry.Default.Require("android.role.add-holder").Risk);
        Assert.Equal(DeviceRisk.Leitura, RecipeActionRegistry.Default.Require("android.dumpsys.role").Risk);
    }

    [Fact]
    public void KeyEventForaDaListaTipada_RecusaNoCarregamento()
    {
        var definition = RecipeActionRegistry.Default.Require("android.keyevent");
        static JsonElement Text(string value) => JsonDocument.Parse("\"" + value + "\"").RootElement.Clone();

        var invalid = Assert.Throws<RecipeValidationException>(() => definition.ValidateParams(
            new Dictionary<string, JsonElement> { ["keyEvent"] = Text("KEYCODE_HOME") }, allowTemplates: true));
        Assert.Contains("valor inválido", invalid.Message);
        definition.ValidateParams(new Dictionary<string, JsonElement> { ["keyEvent"] = Text("KEYCODE_WAKEUP") }, allowTemplates: true);
        definition.ValidateParams(new Dictionary<string, JsonElement> { ["keyEvent"] = Text("KEYCODE_SLEEP") }, allowTemplates: true);
    }

    [Fact]
    public void ListPackagesComUserOnlyESystemOnly_RecusaNoCarregamento()
    {
        var definition = RecipeActionRegistry.Default.Require("android.list-packages");
        static JsonElement Bool(bool value) => JsonDocument.Parse(value ? "true" : "false").RootElement.Clone();

        var invalid = Assert.Throws<RecipeValidationException>(() => definition.ValidateParams(
            new Dictionary<string, JsonElement> { ["userOnly"] = Bool(true), ["systemOnly"] = Bool(true) },
            allowTemplates: true));
        Assert.Contains("incompatíveis", invalid.Message);
        definition.ValidateParams(new Dictionary<string, JsonElement> { ["userOnly"] = Bool(true) }, allowTemplates: true);
        definition.ValidateParams(new Dictionary<string, JsonElement> { ["systemOnly"] = Bool(true) }, allowTemplates: true);
    }

    [Fact]
    public void MinOuMaxNaoNumerico_RecusaComExcecaoDeValidacao()
    {
        var json = NumberManifest(", \"min\": \"0\"");

        Assert.Throws<RecipeValidationException>(() => RecipeLoader.Load(json));
    }

    [Fact]
    public void DefaultNumericoInvalidoOuForaDosLimites_RecusaNoCarregamento()
    {
        Assert.Throws<RecipeValidationException>(() =>
            RecipeLoader.Load(NumberManifest(", \"default\": \"abc\", \"min\": 0, \"max\": 10")));
        Assert.Throws<RecipeValidationException>(() =>
            RecipeLoader.Load(NumberManifest(", \"default\": \"20\", \"min\": 0, \"max\": 10")));

        var valid = RecipeLoader.Load(NumberManifest(", \"default\": \"5\", \"min\": 0, \"max\": 10"));
        Assert.Equal("5", valid.Inputs[0].DefaultValue);
    }

    private static string NumberManifest(string inputExtra) => """
    {
      "schemaVersion": 1,
      "id": "test.number",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [
        {
          "id": "numero",
          "type": "number",
          "required": false,
          "label": "maint.apps"INPUT_EXTRA
        }
      ],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "low_power", "value": "1" },
          "label": "maint.act.saver",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """.Replace("INPUT_EXTRA", inputExtra, StringComparison.Ordinal);

    private static string DestructiveManifest() => """
    {
      "schemaVersion": 1,
      "id": "test.destructive",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.trim-caches",
          "params": {},
          "label": "maint.act.trim",
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.uninstall",
          "params": { "package": "com.exemplo.app", "keepData": true },
          "label": "maint.act.clearcache",
          "confirmKey": "maint.confirm",
          "onFail": "stop",
          "timeoutMs": 8000
        },
        {
          "action": "android.trim-caches",
          "params": {},
          "label": "maint.act.trim",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": ["maint.confirm"],
      "pointOfNoReturn": 1,
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;
}
