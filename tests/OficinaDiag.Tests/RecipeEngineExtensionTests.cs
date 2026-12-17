using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Comportamento runtime das extensões do esquema (DG-2b): a regra do DG-1
/// «sem snapshot restaurável, o passo não escreve» em forma declarativa,
/// capturas por conteúdo, inputs booleanos e opções dinâmicas.
/// </summary>
public sealed class RecipeEngineExtensionTests
{
    private const string CaptureExistsManifest = """
    {
      "schemaVersion": 1,
      "id": "test.ext.exists",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.read-maintenance-settings",
          "params": {},
          "label": "maint.snap.anim",
          "captures": {
            "before_window": 0,
            "before_transition": 1,
            "before_animator": 2,
            "before_lowpower": 3
          },
          "onFail": "warn",
          "timeoutMs": 8000
        },
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "window_animation_scale", "value": "0" },
          "label": "maint.act.animoff",
          "when": { "capture": "before_window", "exists": true },
          "undo": {
            "action": "android.settings.restore",
            "params": { "namespace": "global", "key": "window_animation_scale", "value": "{capture:before_window}" }
          },
          "onFail": "warn",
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
    public async Task SemSnapshotRestauravel_PassoNaoEscreve()
    {
        using var h = new Harness();
        h.SettingsDump = ""; // leitura falhou — não há valores para repor
        var recipe = RecipeLoader.Load(CaptureExistsManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.DoesNotContain(h.Calls, c => c.Contains("settings put", StringComparison.Ordinal));
        Assert.Equal(RecipeStepRunStatus.Skipped, result.Steps[1].Status);
    }

    [Fact]
    public async Task ComSnapshotRestauravel_PassoEscreveEUndoUsaValorLido()
    {
        using var h = new Harness();
        h.SettingsDump = "0.5\n1.0\n1.0\n0\n";
        var recipe = RecipeLoader.Load(CaptureExistsManifest);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.Contains(h.Calls, c => c.Contains("settings put global window_animation_scale 0", StringComparison.Ordinal));
        Assert.Equal(RecipeStepRunStatus.Ok, result.Steps[1].Status);
        var undo = h.Journal.GetSteps(result.RunId)
            .First(s => s.ActionId == "android.settings.put" && s.Status == "ok");
        Assert.Equal("0.5", undo.UndoParams["value"].GetString());
    }

    [Fact]
    public async Task CapturaPorConteudo_ApANeonPrimeiraLinhaQueContem()
    {
        using var h = new Harness();
        h.MemInfo = "MemTotal:  3800000 kB\nMemFree: 100000 kB\nMemAvailable: 1500000 kB\n";
        var recipe = RecipeLoader.Load("""
        {
          "schemaVersion": 1,
          "id": "test.ext.contains",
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
              "captures": { "mem_available": { "contains": "MemAvailable:" } },
              "onFail": "stop",
              "timeoutMs": 8000
            }
          ],
          "confirmations": [],
          "title": "maint.title",
          "summary": "maint.desc",
          "estimatedSeconds": 30
        }
        """);

        var result = await h.Engine.RunAsync(recipe, h.Request, new Confirmer(_ => true));

        Assert.Equal(RecipeRunStatus.Completed, result.Status);
        var step = h.Journal.GetSteps(result.RunId).First(s => s.Status == "ok");
        Assert.Equal("MemAvailable: 1500000 kB", step.Captures["mem_available"]);
    }

    [Fact]
    public async Task InputBooleano_ControlaExpansaoDoPlano()
    {
        using var h = new Harness();
        var recipe = RecipeLoader.Load("""
        {
          "schemaVersion": 1,
          "id": "test.ext.bool",
          "version": "1.0.0",
          "product": null,
          "platforms": ["android"],
          "profiles": [],
          "inputs": [
            { "id": "trim", "type": "boolean", "required": false, "default": "false", "label": "maint.act.trim" }
          ],
          "prechecks": [],
          "steps": [
            {
              "action": "android.read-uptime-proc",
              "params": {},
              "label": "maint.snap.uptime",
              "onFail": "warn",
              "timeoutMs": 8000
            },
            {
              "action": "android.trim-caches",
              "params": {},
              "label": "maint.act.trim",
              "when": { "input": "trim", "equals": "true" },
              "onFail": "warn",
              "timeoutMs": 8000
            }
          ],
          "confirmations": [],
          "title": "maint.title",
          "summary": "maint.desc",
          "estimatedSeconds": 30
        }
        """);

        var planOff = await h.Engine.PlanAsync(recipe, h.Request);
        Assert.DoesNotContain(planOff.Steps, s => s.ActionId == "android.trim-caches");

        var onRequest = h.Request with
        {
            Inputs = new Dictionary<string, object?> { ["trim"] = true },
        };
        var planOn = await h.Engine.PlanAsync(recipe, onRequest);
        Assert.Contains(planOn.Steps, s => s.ActionId == "android.trim-caches");
    }

    [Fact]
    public async Task OptionsLoader_LePacotesComPrefixo()
    {
        using var h = new Harness();
        h.Packages = "package:com.alpha\npackage:com.beta\nnot-package\npackage:com.alpha\n";
        var input = RecipeLoader.Load("""
        {
          "schemaVersion": 1,
          "id": "test.ext.opts",
          "version": "1.0.0",
          "product": null,
          "platforms": ["android"],
          "profiles": [],
          "inputs": [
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
          ],
          "prechecks": [],
          "steps": [
            {
              "action": "android.read-uptime-proc",
              "params": {},
              "label": "maint.snap.uptime",
              "onFail": "warn",
              "timeoutMs": 8000
            }
          ],
          "confirmations": [],
          "title": "maint.title",
          "summary": "maint.desc",
          "estimatedSeconds": 30
        }
        """).Inputs[0];

        var options = await RecipeOptionsLoader.LoadAsync(input.OptionsFrom!, h.Exec, "SERIAL1");

        Assert.Equal(["com.alpha", "com.beta"], options);
    }

    [Fact]
    public async Task OptionsLoader_ComFalhaDeLeitura_DevolveVazio()
    {
        using var h = new Harness();
        h.FailPackages = true;
        var source = new RecipeOptionsSource("android.list-packages",
            new Dictionary<string, System.Text.Json.JsonElement>(), "package:");

        var options = await RecipeOptionsLoader.LoadAsync(source, h.Exec, "SERIAL1");

        Assert.Empty(options);
    }

    private sealed class Confirmer(Func<RecipeConfirmationRequest, bool> decide) : IRecipeConfirmer
    {
        public Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default) =>
            Task.FromResult(decide(request));
    }

    private sealed class Harness : IDisposable
    {
        private readonly DirectoryInfo _dir;

        public Harness()
        {
            _dir = Directory.CreateTempSubdirectory("oficinadiag-recipe-ext-");
            var adb = Path.Combine(_dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            Journal = new RecipeRunJournal(Path.Combine(_dir.FullName, "recipe-runs.jsonl"));
            Exec = new DeviceExec(adb, null, Runner);
            Engine = new RecipeEngine(Exec, journal: Journal, probe: new Probe());
            Request = new RecipeRunRequest
            {
                TargetSerial = "SERIAL1",
                Model = "modelo-teste",
                Platform = RecipePlatform.Android,
            };
        }

        public DeviceExec Exec { get; }
        public RecipeEngine Engine { get; }
        public RecipeRunJournal Journal { get; }
        public RecipeRunRequest Request { get; }
        public List<string> Calls { get; } = [];
        public string SettingsDump { get; set; } = "1.0\n1.0\n1.0\n0\n";
        public string MemInfo { get; set; } = "";
        public string Packages { get; set; } = "";
        public bool FailPackages { get; set; }

        private ToolProcessResult Runner(string exe, IReadOnlyList<string> args, int timeoutMs,
            CancellationToken ct, System.Text.Encoding? encoding)
        {
            var line = string.Join(' ', args);
            Calls.Add(line);
            string stdout = "";
            if (line.Contains("window_animation_scale; settings get", StringComparison.Ordinal))
            {
                if (SettingsDump.Length == 0)
                    return new ToolProcessResult("", "erro de leitura", 1, false, false, true);
                stdout = SettingsDump;
            }
            else if (line.Contains("cat /proc/meminfo", StringComparison.Ordinal))
            {
                stdout = MemInfo;
            }
            else if (line.Contains("pm list packages", StringComparison.Ordinal))
            {
                if (FailPackages)
                    return new ToolProcessResult("", "erro", 1, false, false, true);
                stdout = Packages;
            }
            return new ToolProcessResult(stdout, "", 0, false, false, true);
        }

        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }

    private sealed class Probe : IRecipeDeviceProbe
    {
        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default) =>
            Task.FromResult<string?>(expectedTarget);
    }
}
