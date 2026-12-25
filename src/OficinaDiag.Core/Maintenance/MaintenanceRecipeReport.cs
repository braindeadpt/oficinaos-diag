using System.Globalization;
using System.Text.RegularExpressions;
using OficinaDiag.Recipes;

namespace OficinaDiag.Maintenance;

/// <summary>
/// Reconstrói o <see cref="MaintenanceReport"/> de uma execução da receita
/// embutida de manutenção: as medições vêm das capturas gravadas no journal
/// (antes/depois) e as linhas de ação dos resultados dos passos de escrita.
/// Nenhum número é inventado — uma captura em falta fica null como antes.
/// </summary>
public static class MaintenanceRecipeReport
{
    /// <summary>
    /// Monta o relatório de uma execução terminada. `previous` é a limpeza
    /// mais antiga conhecida: as origens das animações nunca são substituídas
    /// pelos zeros que uma limpeza anterior deixou (a mesma regra do caminho antigo).
    /// </summary>
    public static MaintenanceReport Build(
        Recipe recipe,
        RecipeRunJournal journal,
        string runId,
        IReadOnlyList<RecipeStepResult> steps,
        MaintenanceReport? previous = null)
    {
        var captures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in journal.GetSteps(runId).OrderBy(s => s.At))
        {
            if (step.Status is not ("ok" or "warning")) continue;
            foreach (var capture in step.Captures)
                captures[capture.Key] = capture.Value;
        }

        var before = Snapshot(captures, "before_");
        var after = Snapshot(captures, "after_");
        var actions = ActionRows(recipe, steps);
        var report = MaintenanceReport.Build(before, after, actions);

        if (before?.Animations is { } current && actions.Any(a => a.Key == "animations-off"))
        {
            var stillZero = (current.Window ?? 0) == 0 && (current.Transition ?? 0) == 0
                && (current.Animator ?? 0) == 0;
            report.AnimationsBefore = stillZero && previous?.AnimationsBefore is { } kept
                ? kept : current;
        }
        else if (previous?.AnimationsBefore is { } keptOriginals)
            report.AnimationsBefore = keptOriginals;
        return report;
    }

    /// <summary>Verdade quando a execução correu ações de escrita — sem ações não há nada a guardar.</summary>
    public static bool HasActions(IReadOnlyList<RecipeStepResult> steps) =>
        steps.Any(s => RecipeActionRegistry.Default.Require(s.ActionId).Risk != Devices.Exec.DeviceRisk.Leitura
            && s.Status is RecipeStepRunStatus.Ok or RecipeStepRunStatus.Warning);

    private static MaintenanceSnapshot? Snapshot(IReadOnlyDictionary<string, string> captures, string prefix)
    {
        // Sem nenhuma captura desta fase não há snapshot — o antes/depois fica
        // ausente em vez de um objeto cheio de nulos que fingiria uma leitura.
        if (!captures.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            return null;

        var snapshot = new MaintenanceSnapshot();
        if (captures.TryGetValue(prefix + "df", out var df) &&
            MaintenanceParsing.ParseDf(df) is { } dfParsed)
        {
            snapshot.StorageUsedBytes = dfParsed.UsedKb * 1024L;
            snapshot.StorageFreeBytes = dfParsed.AvailKb * 1024L;
        }
        if (captures.TryGetValue(prefix + "mem", out var mem) &&
            MaintenanceParsing.ParseMemAvailableKb(mem) is { } memKb)
            snapshot.MemAvailableBytes = memKb * 1024L;
        if (captures.TryGetValue(prefix + "uptime", out var uptime) &&
            MaintenanceParsing.ParseUptimeSeconds(uptime) is { } up)
            snapshot.UptimeSeconds = (long)up;

        var hasWindow = captures.TryGetValue(prefix + "window", out var window);
        var hasTransition = captures.TryGetValue(prefix + "transition", out var transition);
        var hasAnimator = captures.TryGetValue(prefix + "animator", out var animator);
        if (hasWindow && hasTransition && hasAnimator)
        {
            // Tal como no parsing antigo: um token inválido torna as escalas
            // desconhecidas — nunca se repõe nem se reporta um valor inventado.
            if (TryScale(window, out var w) && TryScale(transition, out var t) && TryScale(animator, out var a))
                snapshot.Animations = new AnimationScales(w, t, a);
        }
        if (captures.TryGetValue(prefix + "lowpower", out var lowPower) &&
            int.TryParse(lowPower, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lp))
            snapshot.LowPowerMode = lp;

        int? level = null;
        double? temp = null;
        if (captures.TryGetValue(prefix + "battlevel", out var levelLine))
        {
            var m = Regex.Match(levelLine, @"level:\s*(\d+)");
            if (m.Success) level = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        if (captures.TryGetValue(prefix + "batttemp", out var tempLine))
        {
            var m = Regex.Match(tempLine, @"temperature:\s*(\d+)");
            if (m.Success)
            {
                var t = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 10.0;
                temp = t > 0 ? t : null;
            }
        }
        snapshot.BatteryLevelPct = level;
        snapshot.BatteryTempC = temp;

        if (captures.TryGetValue(prefix + "procs", out var procs))
            snapshot.RunningProcesses = MaintenanceParsing.ParseProcessCount(procs);
        return snapshot;
    }

    private static bool TryScale(string? token, out double? scale)
    {
        scale = null;
        if (token is null) return false;
        if (token.Equals("null", StringComparison.OrdinalIgnoreCase)) return true;
        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return false;
        scale = parsed;
        return true;
    }

    /// <summary>
    /// Linhas de ação do relatório — os passos de leitura não entram (nunca
    /// foram ações no caminho antigo) e os foreach voltam a agregar-se numa
    /// linha por ação, como o relatório sempre mostrou.
    /// </summary>
    private static List<MaintenanceActionResult> ActionRows(
        Recipe recipe, IReadOnlyList<RecipeStepResult> steps)
    {
        var rows = new List<MaintenanceActionResult>();
        var registry = RecipeActionRegistry.Default;

        string StatusOf(List<RecipeStepResult> list)
        {
            if (list.All(s => s.Status == RecipeStepRunStatus.Skipped)) return "skipped";
            var ok = list.Count(s => s.Status == RecipeStepRunStatus.Ok);
            if (ok == list.Count) return "ok";
            return ok > 0 ? "partial" : "fail";
        }

        // Uma passagem pelos passos do MANIFESTO: os passos de leitura não
        // entram (nunca foram ações no caminho antigo) e os foreach agregam-se
        // por índice de manifesto, como o relatório sempre mostrou. As três
        // escritas de escalas fundem-se numa linha por ação.
        for (var index = 0; index < recipe.Steps.Count; index++)
        {
            var manifestStep = recipe.Steps[index];
            if (registry.Require(manifestStep.Action).Risk == Devices.Exec.DeviceRisk.Leitura)
                continue;
            var group = steps.Where(s => s.StepIndex == index).ToList();
            if (group.Count == 0) continue;
            var status = StatusOf(group);
            var done = group.Count(s => s.Status == RecipeStepRunStatus.Ok);
            var settingKey = manifestStep.Params.TryGetValue("key", out var keyEl)
                ? keyEl.GetString() : null;
            var isScaleKey = settingKey is "window_animation_scale"
                or "transition_animation_scale" or "animator_duration_scale";

            switch (manifestStep.Action)
            {
                case "android.trim-caches":
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "trim-caches",
                        LabelPt = "Limpeza de caches do sistema (pm trim-caches)",
                        Status = status,
                        Detail = status == "ok" ? "caches do sistema libertados" : DetailOf(group[0]),
                    });
                    break;
                case "android.clear-cache-only":
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "clear-cache",
                        LabelPt = "Limpeza de cache das apps selecionadas",
                        Status = status,
                        Detail = $"{done}/{group.Count} apps",
                    });
                    break;
                case "android.force-stop":
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "force-stop",
                        LabelPt = "Forçar paragem das apps selecionadas",
                        Status = status,
                        Detail = $"{done}/{group.Count} apps paradas",
                    });
                    break;
                case "android.kill-background-apps":
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "kill-background",
                        LabelPt = "Fecho de apps em segundo plano (am kill-all)",
                        Status = status,
                        Detail = status == "ok" ? "processos em segundo plano terminados" : DetailOf(group[0]),
                    });
                    break;
                case "android.open-battery-optimization":
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "battery-optimization",
                        LabelPt = "Ecrã de otimização de bateria aberto no telemóvel",
                        Status = status,
                        Detail = status == "ok"
                            ? "o telemóvel mostra as apps fora da otimização — rever com o cliente"
                            : DetailOf(group[0]),
                    });
                    break;
                case "android.set-nfc":
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "nfc-off",
                        LabelPt = "Desligar o NFC",
                        Status = status,
                        Detail = status == "ok"
                            ? "NFC desligado para confirmar se as falhas param"
                            : DetailOf(group[0]),
                    });
                    break;
                case "android.settings.put" when isScaleKey:
                    AddOrMergeScaleRow(rows, "animations-off", "Animações do sistema a 0", status);
                    break;
                case "android.settings.put" when settingKey == "low_power":
                {
                    var on = manifestStep.Params.TryGetValue("value", out var valueEl)
                        && valueEl.GetString() == "1";
                    rows.Add(new MaintenanceActionResult
                    {
                        Key = "battery-saver",
                        LabelPt = on ? "Modo poupança ligado" : "Modo poupança desligado",
                        Status = status,
                        Detail = status == "ok"
                            ? (on ? "modo poupança ativo" : "modo poupança desativado")
                            : DetailOf(group[0]),
                    });
                    break;
                }
                case "android.settings.restore" when isScaleKey:
                    AddOrMergeScaleRow(rows, "animations-restore", "Animações repostas aos valores anteriores", status);
                    break;
            }
        }
        return rows;
    }

    /// <summary>As 3 escritas de escalas são uma linha só no relatório — o pior estado ganha.</summary>
    private static void AddOrMergeScaleRow(
        List<MaintenanceActionResult> rows, string key, string label, string status)
    {
        var existing = rows.FirstOrDefault(r => r.Key == key);
        if (existing is null)
        {
            rows.Add(new MaintenanceActionResult { Key = key, LabelPt = label, Status = status });
            return;
        }
        var merged = (status == "fail" || existing.Status == "fail") ? "fail"
            : (status == "ok" || existing.Status == "ok") ? "ok"
            : existing.Status;
        if (merged != existing.Status)
            rows[rows.IndexOf(existing)] = new MaintenanceActionResult
            {
                Key = key, LabelPt = label, Status = merged, Detail = existing.Detail,
            };
    }

    private static string? DetailOf(RecipeStepResult step) =>
        string.IsNullOrWhiteSpace(step.Detail) || step.Status == RecipeStepRunStatus.Ok
            ? null
            : step.Detail;
}
