using System.Globalization;
using System.Net;
using System.Text;
using OficinaDiag.Agent;
using OficinaDiag.Presentation;

namespace OficinaDiag.Reports;

/// <summary>O que uma leitura disse, e quando.</summary>
internal sealed record WatchReading(DateTimeOffset At, WatchPage Page);

/// <summary>Os factos do serviço de espionagem, todos do programa.</summary>
/// <param name="After">A leitura feita depois da última mudança; nulo se não houve.</param>
internal sealed record WatchFacts(string Model, WatchReading Before, WatchDecision? Decision, bool Changed,
    IReadOnlyList<string> Deeds, WatchReading? After);

/// <summary>O relatório pronto a guardar, com e sem a explicação da IA.</summary>
public sealed record WatchReportDraft(string Explanation, string Html, string FactsHtml);

/// <summary>
/// O relatório que a pessoa leva. Não tem número de série, IMEI nem o nome da loja, e o título não
/// diz do que se trata, porque aparece no separador do browser.
/// </summary>
internal static class WatchDocument
{
    internal static string ToHtml(WatchFacts facts, string? explanation)
    {
        var sb = new StringBuilder($$"""
            <!DOCTYPE html><html lang="{{(L10n.Current == "xx" ? "pt" : L10n.Current)}}"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(L10n.T("watch.report.file"))}}</title><style>
            body{font-family:'Segoe UI',Arial,sans-serif;line-height:1.5;color:#14223d;max-width:720px;margin:2em auto;padding:0 1.5em;overflow-wrap:anywhere}
            h1{font-size:1.5em;margin:0}
            h2{font-size:1.1em;margin:1.8em 0 .4em}
            p,ul{margin:.4em 0}ul{padding-left:1.3em}
            .meta,.note{color:#55617a;font-size:.9em}
            .result{font-weight:600}
            .keep{border:1px solid #9a6a00;padding:.8em 1em;margin-top:1.5em}
            @media print{body{margin:0;max-width:none}h2{break-after:avoid}@page{margin:15mm} }
            </style></head><body>

            """);
        void Heading(string text) => sb.Append("<h2>").Append(E(text)).Append("</h2>\n");
        void Line(string text, string? css = null) =>
            sb.Append(css is null ? "<p>" : $"<p class=\"{css}\">").Append(E(text)).Append("</p>\n");
        void Lines(string text)
        {
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) Line(line);
        }
        void Items(IEnumerable<string> items)
        {
            var list = string.Concat(items.Select(i => $"<li>{E(i)}</li>\n"));
            if (list.Length > 0) sb.Append("<ul>\n").Append(list).Append("</ul>\n");
        }
        void Reading(WatchReading reading)
        {
            Line(reading.Page.Title, "result");
            Items(reading.Page.Apps.Select(WatchPresenter.Line));
            Line(reading.Page.Body);
            if (reading.Page.Signals.Count == 0) return;
            Line(L10n.T("watch.signals"));
            Items(reading.Page.Signals);
        }

        sb.Append("<h1>").Append(E(L10n.T("watch.report.title"))).Append("</h1>\n");
        Line(facts.Model, "meta");
        Line(L10n.T("watch.report.keep"), "keep");

        Heading(L10n.F("watch.report.before", When(facts.Before.At)));
        Reading(facts.Before);

        Heading(L10n.T("watch.report.decision"));
        Line(L10n.T(facts.Decision switch
        {
            WatchDecision.Clean => "watch.service.decide.clean",
            WatchDecision.GetHelp => "watch.service.decide.help",
            WatchDecision.Leave => "watch.service.decide.leave",
            // Sem nada encontrado não há o que decidir, e a pessoa pode querer o relatório na mesma.
            _ => "watch.report.undecided",
        }));

        Heading(L10n.T("watch.report.done"));
        if (!facts.Changed) Line(L10n.T("watch.report.untouched"));
        Items(facts.Deeds);

        if (facts.After is { } after)
        {
            Heading(L10n.F("watch.report.after", When(after.At)));
            Reading(after);
        }
        else if (facts.Changed) Line(L10n.T("watch.report.unchecked"));

        if (explanation is not null)
        {
            Heading(L10n.T("watch.report.explanation"));
            Line(L10n.T("watch.report.byai"), "note");
            Lines(explanation);
        }

        Heading(L10n.T("watch.report.limits"));
        Lines(L10n.T("watch.report.limits.text"));
        Heading(L10n.T("watch.help"));
        Lines(L10n.T("watch.help.contacts"));
        return sb.Append("</body></html>\n").ToString();
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);

    private static string When(DateTimeOffset at) => at.ToLocalTime().ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture);
}
