using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Maintenance;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// A prova de equivalência da DG-2b: para o mesmo estado lido, a receita
/// embutida produz EXATAMENTE a sequência de comandos do caminho antigo
/// (AndroidMaintenance). As sondas «este é o mesmo aparelho?» do motor são
/// filtradas — são uma melhoria de segurança do motor, não passos da limpeza.
/// </summary>
public sealed class MaintenanceEquivalenceTests
{
    private const string Serial = "SERIAL1";

    [Fact]
    public async Task ReceitaEmbutida_ProduzMesmaSequenciaQueCaminhoAntigo()
    {
        using var device = new FakeDevice();

        // ── caminho antigo: AndroidMaintenance com o shell encaminhado para o mesmo aparelho falso
        var oldLines = new List<string>();
        var oldExec = device.ExecRecording(oldLines);
        var maintenance = new AndroidMaintenance(cmd => Task.FromResult(
            oldExec.ExecuteAsync(Serial, cmd, 15000).Result.StandardOutput));
        var plan = new MaintenancePlan
        {
            TrimCaches = true,
            ClearCachePackages = ["com.alpha", "com.beta"],
            ZeroAnimations = true,
            ForceStopPackages = ["com.alpha", "com.beta"],
            KillBackgroundApps = true,
            BatterySaver = true,
            OpenBatteryOptimization = true,
        };
        await maintenance.RunCleanupAsync(plan);

        // ── caminho novo: a receita embutida no motor
        var newLines = new List<string>();
        var newExec = device.ExecRecording(newLines);
        var journal = device.NewJournal();
        var engine = new RecipeEngine(newExec, journal: journal, probe: new PresentProbe());
        var recipe = EmbeddedRecipes.LoadMaintenance();
        var request = new RecipeRunRequest
        {
            TargetSerial = Serial,
            Model = "modelo-teste",
            Platform = RecipePlatform.Android,
            Inputs = new Dictionary<string, object?>
            {
                ["trim"] = true,
                ["clearcache"] = true,
                ["forcestop"] = true,
                ["killall"] = true,
                ["animoff"] = true,
                ["animrestore"] = false,
                ["batteryopt"] = true,
                ["saver"] = "on",
                ["packages"] = new List<string> { "com.alpha", "com.beta" },
            },
        };
        var result = await engine.RunAsync(recipe, request, new YesConfirmer());
        Assert.True(result.Success, "a execução da receita falhou: " + result.Error);

        var oldSequence = StepLines(oldLines);
        var newSequence = StepLines(newLines);

        // 6 leituras + trim + 2 clear-cache + 3 escritas de animação + 2 force-stop
        // + kill-all + poupança + ecrã de bateria + 6 leituras = 23 comandos no aparelho.
        // Sem esta contagem, uma falha de routing dava duas sequências vazias — iguais por acidente.
        Assert.Equal(23, oldSequence.Count);
        Assert.Equal(23, newSequence.Count);

        var message = "sequência antiga:\n" + string.Join('\n', oldSequence)
            + "\n\nsequência nova:\n" + string.Join('\n', newSequence);
        Assert.True(oldSequence.SequenceEqual(newSequence), message);
    }

    [Fact]
    public async Task ReposicaoDeAnimacoes_UsaPutOuDeleteComoCaminhoAntigo()
    {
        using var device = new FakeDevice();

        // caminho antigo: repor com window=1.5, transition nunca escrita (null → delete), animator=0.5
        var oldLines = new List<string>();
        var oldExec = device.ExecRecording(oldLines);
        var maintenance = new AndroidMaintenance(cmd => Task.FromResult(
            oldExec.ExecuteAsync(Serial, cmd, 15000).Result.StandardOutput));
        await maintenance.RunCleanupAsync(new MaintenancePlan
        {
            TrimCaches = false,
            RestoreAnimations = new AnimationScales(1.5, null, 0.5),
        });

        var newLines = new List<string>();
        var newExec = device.ExecRecording(newLines);
        var engine = new RecipeEngine(newExec, journal: device.NewJournal(), probe: new PresentProbe());
        var recipe = EmbeddedRecipes.LoadMaintenance();
        var result = await engine.RunAsync(recipe, new RecipeRunRequest
        {
            TargetSerial = Serial,
            Model = "modelo-teste",
            Platform = RecipePlatform.Android,
            Inputs = new Dictionary<string, object?>
            {
                ["animrestore"] = true,
                ["trim"] = false,
                ["restore_window"] = "1.5",
                ["restore_transition"] = "null",
                ["restore_animator"] = "0.5",
            },
        }, new YesConfirmer());
        Assert.True(result.Success, "a execução da receita falhou: " + result.Error);

        var oldSequence = StepLines(oldLines);
        var newSequence = StepLines(newLines);
        // 6 leituras + 3 reposições (put/delete) + 6 leituras = 15 comandos.
        Assert.Equal(15, oldSequence.Count);
        Assert.Equal(15, newSequence.Count);
        var message = "sequência antiga:\n" + string.Join('\n', oldSequence)
            + "\n\nsequência nova:\n" + string.Join('\n', newSequence);
        Assert.True(oldSequence.SequenceEqual(newSequence), message);
    }

    /// <summary>As linhas que são passos da limpeza — as sondas `devices` do motor ficam de fora.</summary>
    private static List<string> StepLines(IEnumerable<string> lines) =>
        lines.Where(l => l.Contains("-s " + Serial, StringComparison.Ordinal)).ToList();

    private sealed class YesConfirmer : IRecipeConfirmer
    {
        public Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    private sealed class PresentProbe : IRecipeDeviceProbe
    {
        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default) =>
            Task.FromResult<string?>(expectedTarget);
    }

    /// <summary>
    /// Aparelho falso partilhado pelos dois caminhos. As leituras são fixas —
    /// o que se compara é a sequência de comandos, não a evolução do estado —
    /// e cada escrita fica registada na ordem exata em que sairia para o adb.
    /// </summary>
    private sealed class FakeDevice : IDisposable
    {
        private readonly DirectoryInfo _dir;
        private int _journalCount;

        public FakeDevice()
        {
            _dir = Directory.CreateTempSubdirectory("oficinadiag-equiv-");
            File.WriteAllText(Path.Combine(_dir.FullName, "adb.exe"), "fake");
        }

        public DeviceExec ExecRecording(List<string> lines) =>
            new(Path.Combine(_dir.FullName, "adb.exe"), null,
                (exe, args, timeoutMs, ct, encoding) => Runner(lines, args));

        public RecipeRunJournal NewJournal() =>
            new(Path.Combine(_dir.FullName, $"journal-{_journalCount++}.jsonl"));

        private static ToolProcessResult Runner(List<string> lines, IReadOnlyList<string> args)
        {
            var line = string.Join(' ', args);
            lines.Add(line);
            string stdout = "";
            if (line.Contains("df /data", StringComparison.Ordinal))
            {
                stdout = "Filesystem 1K-blocks Used Available Use% Mounted on\n" +
                    "/dev/block/dm-1 108567532 23456789 85106743 22% /data\n";
            }
            else if (line.Contains("cat /proc/meminfo", StringComparison.Ordinal))
            {
                stdout = "MemTotal: 3800000 kB\nMemFree: 100000 kB\nMemAvailable: 1500000 kB\n";
            }
            else if (line.Contains("cat /proc/uptime", StringComparison.Ordinal))
            {
                stdout = "12345.67 89012.34\n";
            }
            else if (line.Contains("window_animation_scale; settings get", StringComparison.Ordinal))
            {
                stdout = "1.0\n1.0\n1.0\n0\n";
            }
            else if (line.Contains("dumpsys battery", StringComparison.Ordinal))
            {
                stdout = "Current Battery Service state:\n  AC powered: false\n  status: 2\n  health: 2\n" +
                    "  present: true\n  level: 68\n  scale: 100\n  voltage: 4038\n  temperature: 286\n  technology: Li-ion\n";
            }
            else if (line.Contains("ps -A", StringComparison.Ordinal))
            {
                stdout = "142\n";
            }
            else if (line.Contains("pm clear", StringComparison.Ordinal))
            {
                stdout = "Success\n";
            }
            else if (line.Contains("am start", StringComparison.Ordinal))
            {
                stdout = "Starting: Intent { act=android.settings.IGNORE_BATTERY_OPTIMIZATION_SETTINGS }\n";
            }
            return new ToolProcessResult(stdout, "", 0, false, false, true);
        }

        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }
}
