using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

/// <summary>Linha simples «antes / agora» do ecrã Entregar.</summary>
public sealed record DeliveryRow(string LabelKey, string Before, string Now, bool Improved);

/// <summary>Plano puro do ecrã Entregar — sem WPF, para a comparação ser testável.</summary>
public sealed record DeliveryPlan(
    bool HasPrevious,
    DateTimeOffset? PreviousAt,
    DateTimeOffset CurrentAt,
    IReadOnlyList<DeliveryRow> Rows,
    bool Delivered = false,
    string? DeliveredAt = null);

/// <summary>
/// Resume a comparação de entrada/saída nas quatro linhas que o cliente
/// entende. Não inventa melhoria: só marca verde quando a severidade ou o
/// número de verificações boas melhora mesmo.
/// </summary>
public static class DeliveryPlanner
{
    private static readonly Dictionary<string, int> Severity = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fail"] = 3,
        ["warn"] = 2,
        ["skipped"] = 1,
        ["unavailable"] = 1,
        ["info"] = 0,
        ["pass"] = 0,
    };

    public static DeliveryPlan Build(DeviceReport current, DeviceReport? previous)
    {
        current.Results.TryGetValue("service.delivery", out var delivery);
        if (previous is null)
            return new DeliveryPlan(false, null, current.CollectedAt, [],
                delivery is not null, delivery?.Value);

        var rows = new List<DeliveryRow>();
        AddMetric(rows, previous, current, "delivery.row.screen",
            "test.touch", "test.screen", "test.edges", "checklist.screen_visual");
        AddMetric(rows, previous, current, "delivery.row.temperature",
            "perf.thermal", "power.thermal", "battery.temperature", "battery.temp");
        AddMetric(rows, previous, current, "delivery.row.battery",
            "battery.capacity", "battery.health");
        AddTests(rows, previous, current);
        return new DeliveryPlan(true, previous.CollectedAt, current.CollectedAt, rows,
            delivery is not null, delivery?.Value);
    }

    private static void AddMetric(List<DeliveryRow> rows, DeviceReport before, DeviceReport now,
        string labelKey, params string[] keys)
    {
        var oldCheck = keys.Select(k => before.Results.TryGetValue(k, out var c) ? c : null)
            .FirstOrDefault(c => c is not null);
        var newCheck = keys.Select(k => now.Results.TryGetValue(k, out var c) ? c : null)
            .FirstOrDefault(c => c is not null);
        if (oldCheck is null && newCheck is null) return;
        var oldSev = oldCheck is null ? -1 : Severity.GetValueOrDefault(oldCheck.Status);
        var newSev = newCheck is null ? -1 : Severity.GetValueOrDefault(newCheck.Status);
        rows.Add(new DeliveryRow(
            labelKey,
            Text(oldCheck),
            Text(newCheck),
            oldCheck is not null && newCheck is not null && newSev < oldSev));
    }

    private static void AddTests(List<DeliveryRow> rows, DeviceReport before, DeviceReport now)
    {
        var (oldGood, oldTotal) = TestScore(before);
        var (newGood, newTotal) = TestScore(now);
        if (oldTotal == 0 || newTotal == 0) return;
        rows.Add(new DeliveryRow(
            "delivery.row.tests",
            L10n.F("delivery.tests.count", oldGood, oldTotal),
            L10n.F("delivery.tests.count", newGood, newTotal),
            newGood > oldGood && newTotal >= oldTotal));
    }

    private static (int Good, int Total) TestScore(DeviceReport report)
    {
        var checks = report.Results.Where(kv => CountsAsDiagnostic(kv.Key)).ToList();
        return (checks.Count(kv => kv.Value.Status is "pass" or "info"), checks.Count);
    }

    private static bool CountsAsDiagnostic(string key) =>
        !key.StartsWith("grade.", StringComparison.Ordinal)
        && !key.StartsWith("suggest.", StringComparison.Ordinal)
        && !key.StartsWith("health.", StringComparison.Ordinal)
        && !key.StartsWith("tpl.", StringComparison.Ordinal)
        && !key.StartsWith("service.", StringComparison.Ordinal)
        && key != "scan";

    private static string Text(CheckResult? check)
    {
        if (check is null) return "—";
        // O estado técnico já está na cor/marca da comparação; esta vista é
        // para o cliente e não mostra enums internos («[fail]») em inglês.
        return check.Value ?? check.Status;
    }
}
