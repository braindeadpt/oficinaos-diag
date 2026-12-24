using OficinaDiag.Devices;

namespace OficinaDiag.Presentation;

/// <summary>O que se escreve sobre o que o cabo disse.</summary>
/// <param name="Glyph">pass, warn ou info, como no StatusGlyph.</param>
/// <param name="Steps">O que experimentar, por ordem; vazio quando não há.</param>
internal sealed record NoPowerFinding(string Glyph, string Title, string Body, IReadOnlyList<string> Steps, string? Guide);

/// <summary>Como entrar e sair de um modo, e o que o computador ouve entretanto.</summary>
/// <param name="Exit">Uma linha por família de modelos, não passos seguidos.</param>
/// <param name="Care">Vazio quando o cuidado era só para a entrada e o telemóvel já entrou.</param>
internal sealed record ModeGuide(string Title, string Purpose, IReadOnlyList<string> Enter, IReadOnlyList<string> Exit,
    string Care, bool Confirmed, string Status);

internal static class NoPowerPresenter
{
    private static readonly string[] Everyone = ["odin", "iosrecovery", "dfu", "fastboot"];

    // Sem botões garantidos e só úteis com ferramentas de bancada.
    private static readonly string[] Bench = ["edl", "brom"];

    private static readonly string[] CareOnlyToEnter = ["odin", "edl", "brom"];

    internal static IReadOnlyList<string> Guides(bool technician) => technician ? [.. Everyone, .. Bench] : Everyone;

    internal static bool IsIphone(string guide) => guide is "dfu" or "iosrecovery";

    internal static string ModeName(string mode) => L10n.T($"nopower.mode.{mode}.name");

    internal static NoPowerFinding Describe(CableHeard heard)
    {
        if (heard is { Signal: CableSignal.Mode, Mode: { } mode })
            return new("pass", L10n.F("nopower.heard.mode.title", ModeName(mode)),
                L10n.T($"nopower.mode.{mode}.heard"), [], mode);

        var key = "nopower.heard." + heard.Signal.ToString().ToLowerInvariant();
        var glyph = heard.Signal switch
        {
            CableSignal.Phone => "pass",
            CableSignal.Fault or CableSignal.FaultBefore or CableSignal.Unstable => "warn",
            _ => "info",
        };
        var body = heard.Signal == CableSignal.Other
            ? L10n.F(key + ".body", string.IsNullOrWhiteSpace(heard.Name) ? "USB" : heard.Name)
            : L10n.T(key + ".body");
        return new(glyph, L10n.T(key + ".title"), body, Lines(key + ".steps"), null);
    }

    internal static ModeGuide Guide(string mode, CableHeard heard)
    {
        var key = $"nopower.mode.{mode}";
        var confirmed = heard.Signal == CableSignal.Mode && heard.Mode == mode;
        var status = confirmed ? L10n.T("nopower.guide.confirmed")
            : heard is { Signal: CableSignal.Mode, Mode: { } other } ? L10n.F("nopower.guide.other", ModeName(other))
            : heard.Signal == CableSignal.Unreadable ? L10n.T("nopower.guide.unreadable")
            : L10n.T("nopower.guide.waiting");
        return new(ModeName(mode), L10n.T(key + ".purpose"), Lines(key + ".enter"), Lines(key + ".exit"),
            confirmed && CareOnlyToEnter.Contains(mode) ? "" : L10n.T(key + ".care"), confirmed, status);
    }

    /// <summary>Um passo por linha; sem chave, não há passos (T devolve a própria chave).</summary>
    private static string[] Lines(string key) => L10n.T(key) is var text && text == key
        ? [] : text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
