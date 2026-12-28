using OficinaDiag.Agent;
using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

/// <summary>O que o ecrã «Verificar espionagem» diz.</summary>
/// <param name="Glyph">warn, info ou skipped; nunca pass, porque nada aqui prova que o telemóvel está limpo.</param>
/// <param name="Signals">Outros sinais a rever; vazio quando não há.</param>
internal sealed record WatchPage(string Glyph, string Title, string Body, IReadOnlyList<WatchApp> Apps,
    IReadOnlyList<string> Signals, IReadOnlyList<string> Advice);

internal static class WatchPresenter
{
    // Já lidos no diagnóstico; os da auditoria de apps só existem com a conta ligada.
    private static readonly string[] SignalKeys =
        ["security.mdm", "security.audit.permissions", "security.audit.installpackages", "security.audit.verifier"];

    internal static WatchPage Build(DeviceReport report)
    {
        if (report.Platform.Equals("ios", StringComparison.OrdinalIgnoreCase)) return Page("ios", "info", []);
        // Também é o caso de um diagnóstico aberto do histórico: o resultado nunca é guardado.
        if (report.WatchApps is not { } apps) return Page("unread", "skipped", []);
        var signals = Signals(report);
        if (apps.Any(a => a.Kind == WatchAppKind.Spyware)) return Page("spyware", "warn", signals, apps);
        if (apps.Count > 0) return Page("control", "warn", signals, apps);
        return report.UnverifiedApps is { Count: 0 } ? Page("none", "info", signals) : Page("partial", "skipped", signals);
    }

    private static WatchPage Page(string state, string glyph, IReadOnlyList<string> signals, IReadOnlyList<WatchApp>? apps = null) =>
        new(glyph, L10n.T($"watch.{state}.title"), L10n.T($"watch.{state}.body"), apps ?? [], signals,
            L10n.T($"watch.{state}.advice").Split('\n', StringSplitOptions.RemoveEmptyEntries));

    internal static string Line(WatchApp app)
    {
        var line = L10n.F(app.Kind == WatchAppKind.Spyware ? "watch.app.spyware" : "watch.app.control", app.Family, app.Package);
        return app.BySigner ? L10n.F("watch.app.bysigner", line) : line;
    }

    private static List<string> Signals(DeviceReport report)
    {
        var signals = new List<string>();
        if (report.ScreenReaders is not { } readers) signals.Add(L10n.T("watch.signal.unread"));
        else if (readers.Count > 0)
            signals.Add(L10n.F("watch.signal.screen", string.Join(", ", readers.Select(p => AppNames.Of(p) ?? p))));
        if (report.UnverifiedApps is not { } unverified) signals.Add(L10n.T("watch.signal.signers.unread"));
        else if (unverified.Count > 0)
            signals.Add(L10n.F("watch.signal.signers", string.Join(", ", unverified.Select(p => AppNames.Of(p) ?? p))));
        signals.AddRange(SignalKeys
            .Where(key => report.Results.TryGetValue(key, out var check) && check.Status == "warn")
            .Select(key => L10n.T("watch.signal." + key[(key.LastIndexOf('.') + 1)..])));
        return signals;
    }
}
