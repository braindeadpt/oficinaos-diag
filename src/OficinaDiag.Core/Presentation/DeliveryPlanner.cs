using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

public enum DeliveryVerdict { NoComparison, RetestNeeded, Persistent, Worsened, Improved, Verified, Unchanged }

public sealed record DeliveryRow(string LabelKey, string Before, string Now, bool Improved,
    DeliveryVerdict Verdict = DeliveryVerdict.Unchanged, string? TestKey = null);

public sealed record DeliveryPlan(bool HasPrevious, DateTimeOffset? PreviousAt,
    DateTimeOffset CurrentAt, IReadOnlyList<DeliveryRow> Rows,
    bool Delivered = false, string? DeliveredAt = null)
{
    public bool HasVerifiedImprovement => Rows.Any(r => r.Verdict == DeliveryVerdict.Verified);
    public bool HasCurrentIssues { get; init; }
    public bool RequiresReview => HasCurrentIssues || Rows.Any(r => r.Verdict is
        DeliveryVerdict.Worsened or DeliveryVerdict.Persistent or DeliveryVerdict.RetestNeeded or DeliveryVerdict.Improved);
}

public static class DeliveryPlanner
{
    private static readonly string[] Screen = ["test.touch", "test.screen", "test.edges", "checklist.screen_visual"];
    private static readonly string[] Temperature = ["perf.thermal", "power.thermal", "battery.temperature", "battery.temp"];
    private static readonly string[] Battery = ["battery.capacity", "battery.health"];

    // Only completed verdicts can establish a change. Informational and
    // unavailable results cannot prove a repair.
    private static int? Severity(string status) => status.ToLowerInvariant() switch
    {
        "pass" => 0, "warn" => 1, "fail" => 2, _ => null
    };

    public static string? DeliveryDate(DeviceReport report) =>
        report.Results.TryGetValue("service.delivery", out var delivery) && delivery.Status == "info"
            && !string.IsNullOrWhiteSpace(delivery.Value) ? delivery.Value : null;

    public static DeliveryPlan Build(DeviceReport current, DeviceReport? previous)
    {
        var deliveredAt = DeliveryDate(current);
        // A new fault may have no previous reading or be outside the comparison table.
        var newTests = DeviceStatePresenter.Build(current);
        var hasIssues = newTests.Items.Any(item => item.Status is "warn" or "fail");
        if (previous is null || !IsPreviousForSameDevice(current, previous))
            return new(false, null, current.CollectedAt, [], deliveredAt is not null, deliveredAt)
            {
                HasCurrentIssues = hasIssues,
            };

        var rows = new List<DeliveryRow>();
        AddMetric(rows, previous, current, "delivery.row.screen", Screen);
        AddMetric(rows, previous, current, "delivery.row.temperature", Temperature);
        AddMetric(rows, previous, current, "delivery.row.battery", Battery);
        var oldTests = DeviceStatePresenter.Build(previous);
        if (oldTests.Total > 0 || newTests.Total > 0)
        {
            // Counts describe coverage only. Compare individual test evidence
            // in the metric rows instead of inferring a repair from totals.
            rows.Add(new("delivery.row.tests",
                L10n.F("delivery.tests.coverage", oldTests.Tested, oldTests.Total, oldTests.Approved),
                L10n.F("delivery.tests.coverage", newTests.Tested, newTests.Total, newTests.Approved), false));
        }
        return new(true, previous.CollectedAt, current.CollectedAt, rows, deliveredAt is not null, deliveredAt)
        {
            HasCurrentIssues = hasIssues,
        };
    }

    internal static DeviceReport? PreviousReportFor(DeviceReport current, DeviceReport? reference,
        IEnumerable<DeviceReport> history)
    {
        // A standalone cleanup has measurements in Maintenance, not in the
        // diagnostic checks. It must not hide an earlier measured diagnosis.
        bool Eligible(DeviceReport? candidate) => candidate is not null
            && IsPreviousForSameDevice(current, candidate)
            && candidate.Results.Values.Any(check => Severity(check.Status) is not null);
        if (Eligible(reference)) return reference;

        // Use the most recent comparable functional test, independently of
        // whether it passed or failed. A visual inspection alone is a fallback.
        bool Shared(DeviceReport prior, string key) =>
            prior.Results.TryGetValue(key, out var before) && Severity(before.Status) is not null
            && current.Results.TryGetValue(key, out var now) && Severity(now.Status) is not null
            && !current.WasCarriedOver(key);
        int Rank(DeviceReport prior)
        {
            if (Battery.Any(k => Shared(prior, k)) || Temperature.Any(k => Shared(prior, k))
                || Screen.Any(k => k != "checklist.screen_visual" && Shared(prior, k))) return 2;
            return Shared(prior, "checklist.screen_visual") ? 1 : 0;
        }
        return history.Where(Eligible).MaxBy(r => (Rank(r), r.CollectedAt));
    }

    // A model name alone cannot identify a handset. Never present another
    // device's readings as evidence of a repair, or compare a scan to itself.
    public static bool IsPreviousForSameDevice(DeviceReport current, DeviceReport? previous)
    {
        if (previous is null || previous.CollectedAt >= current.CollectedAt) return false;
        var serial = DeviceIds.Canonical(current.Device.Serial?.Trim());
        if (string.IsNullOrEmpty(serial)) return false;
        var earlier = DeviceIds.Canonical(previous.Device.Serial?.Trim());
        if (!string.Equals(serial, earlier, StringComparison.OrdinalIgnoreCase))
        {
            // An inspection made before the first iOS scan only has the UDID.
            return current.Platform == "ios" && previous.Platform == "ios"
                && current.IosConnectionId is { } udid && IosCollector.IsValidUdid(udid)
                && string.Equals(udid, earlier, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(current.Platform, "unknown", StringComparison.OrdinalIgnoreCase)
            || string.Equals(previous.Platform, "unknown", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(current.Platform) || string.IsNullOrWhiteSpace(previous.Platform)
            || string.Equals(current.Platform, previous.Platform, StringComparison.OrdinalIgnoreCase);
    }

    private static void AddMetric(List<DeliveryRow> rows, DeviceReport before, DeviceReport now,
        string labelKey, params string[] keys)
    {
        foreach (var key in keys)
        {
            before.Results.TryGetValue(key, out var oldCheck);
            now.Results.TryGetValue(key, out var newCheck);
            if (oldCheck is null && newCheck is null) continue;
            var oldSeverity = oldCheck is null ? null : Severity(oldCheck.Status);
            var newSeverity = newCheck is null ? null : Severity(newCheck.Status);
            // PreserveManualFrom copies CheckResult references into a fresh
            // scan. Such a result has not been measured again.
            var carried = DeviceReport.IsManualKey(key) && oldCheck is not null
                && (now.WasCarriedOver(key) || ReferenceEquals(oldCheck, newCheck));
            var verdict = oldSeverity is null ? DeliveryVerdict.NoComparison
                : carried ? DeliveryVerdict.RetestNeeded
                : newSeverity is null ? DeliveryVerdict.RetestNeeded
                : newSeverity > oldSeverity ? DeliveryVerdict.Worsened
                : oldSeverity > 0 && newSeverity == 0 ? DeliveryVerdict.Verified
                : oldSeverity > newSeverity ? DeliveryVerdict.Improved
                : newSeverity > 0 ? DeliveryVerdict.Persistent : DeliveryVerdict.Unchanged;
            // Keep each measurement separate even when the display group
            // contains several tests.
            rows.Add(new(labelKey, Text(key, oldCheck), Text(key, newCheck),
                verdict is DeliveryVerdict.Verified or DeliveryVerdict.Improved, verdict, key));
        }
    }

    private static string Text(string key, CheckResult? check) =>
        check is null
            ? L10n.T("delivery.noReading")
            : check.Status == "unavailable" ? L10n.T("status.unavailable")
            : string.IsNullOrWhiteSpace(check.Value) ? L10n.T($"status.{check.Status}")
                : DeviceValueText.Simple(key, check.Value) ?? L10n.T($"status.{check.Status}");
}
