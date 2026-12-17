using System.Text.RegularExpressions;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class RecipeRunJournalTests
{
    [Fact]
    public void RunsTerminadasExpiramAos90Dias_MasIncompletasFicamParaRecuperacao()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-journal-");
        try
        {
        var file = Path.Combine(dir.FullName, "recipe-runs.jsonl");
        var journal = new RecipeRunJournal(file);
        var recipe = RecipeLoader.Load(MinimalManifest);
        var inputs = new Dictionary<string, object?>();

        journal.Start("run-fechada", recipe, new string('a', 64), inputs, "plano");
        journal.Finish("run-fechada", recipe, new string('a', 64), "completed");
        journal.Start("run-aberta", recipe, new string('a', 64), inputs, "plano");

        var json = File.ReadAllText(file);
        json = Regex.Replace(json, "\"At\":\"[^\"]+\"", "\"At\":\"2020-01-01T00:00:00+00:00\"");
        File.WriteAllText(file, json);

        Assert.Null(journal.GetStart("run-fechada"));
        Assert.NotNull(journal.GetStart("run-aberta"));
        Assert.DoesNotContain("run-fechada", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Contains("run-aberta", File.ReadAllText(file), StringComparison.Ordinal);
        }
        finally
        {
            try { dir.Delete(true); } catch { }
        }
    }

    [Fact]
    public async Task LockDoAparelho_TemTetoDeEsperaEmVezDeRetryInfinito()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-journal-lock-");
        var budget = RecipeRunJournal.LockWaitBudget;
        try
        {
            RecipeRunJournal.LockWaitBudget = TimeSpan.FromMilliseconds(300);
            var journal = new RecipeRunJournal(Path.Combine(dir.FullName, "recipe-runs.jsonl"));
            using var first = await journal.AcquireDeviceLockAsync(new string('b', 64));

            await Assert.ThrowsAsync<IOException>(() =>
                journal.AcquireDeviceLockAsync(new string('b', 64)));
        }
        finally
        {
            RecipeRunJournal.LockWaitBudget = budget;
            try { dir.Delete(true); } catch { }
        }
    }

    [Fact]
    public void CaudaTruncadaPorCrash_NaoEngoleOAppendSeguinte()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-journal-tail-");
        try
        {
        var file = Path.Combine(dir.FullName, "recipe-runs.jsonl");
        var journal = new RecipeRunJournal(file);
        var recipe = RecipeLoader.Load(MinimalManifest);
        var inputs = new Dictionary<string, object?>();

        journal.Start("run-boa", recipe, new string('a', 64), inputs, "plano");
        // Simula o crash a meio de um append: JSON incompleto sem terminador.
        File.AppendAllText(file, "{\"Type\":\"step\",\"RunId\":\"run-boa");

        journal.Start("run-nova", recipe, new string('a', 64), inputs, "plano");

        Assert.NotNull(journal.GetStart("run-boa"));
        Assert.NotNull(journal.GetStart("run-nova"));
        }
        finally
        {
            try { dir.Delete(true); } catch { }
        }
    }

    private const string MinimalManifest = """
    {
      "schemaVersion": 1,
      "id": "test.journal",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.settings.put",
          "params": { "namespace": "global", "key": "low_power", "value": "1" },
          "label": "maint.act.saver",
          "undo": {
            "action": "android.settings.put",
            "params": { "namespace": "global", "key": "low_power", "value": "0" }
          },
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
