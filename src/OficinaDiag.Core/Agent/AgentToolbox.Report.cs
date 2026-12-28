using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;
using OficinaDiag.Reports;

namespace OficinaDiag.Agent;

/// <summary>O que aconteceu ao relatório da pessoa.</summary>
public enum WatchReportEnd { Saved, NotWanted, Failed }

/// <summary>
/// O relatório do serviço de espionagem. Os factos são apontados pelo programa à medida que acontecem;
/// a IA só escreve a explicação, e quem está ao computador lê-a antes de guardar.
/// </summary>
public sealed partial class AgentToolbox
{
    /// <summary>Mostra a explicação e guarda o relatório onde a pessoa quiser. Sem isto não há relatório.</summary>
    public Func<WatchReportDraft, CancellationToken, Task<WatchReportEnd>>? SaveReport { get; init; }

    private const int MaxExplanation = 4000;

    // Só o programa diz o resultado, e nunca diz que o telemóvel ficou limpo ou seguro.
    private static readonly Regex Verdict = new(
        @"\b(telem[oó]vel|aparelho|tel[eé]fono|m[oó]vil|phone|device|t[eé]l[eé]phone|appareil)\b[^.\n]{0,40}"
        + @"\b(limpo|seguro|livre|limpio|libre|clean|safe|secure|propre|s[uû]r(?= *[.,;\n]| *$)|s[eé]curis[eé])\b"
        // A ordem inversa pede o verbo: «é mais seguro noutro telemóvel» e «chose to clean the phone» são legítimos.
        + @"|(?:\b(?:ficou|fica|est[aá]|é|continua|parece|qued[oó]|queda|es|sigue|is|looks|est|reste|semble)|'s)\s+"
        + @"(?:(?:j[aá]|agora|tudo|bem|totalmente|completamente|finalmente|ya|ahora|todo|now|all|completely|fully|maintenant|désormais|tout|bien|totalement|complètement)\s+){0,3}"
        + @"(?:limpo|seguro|livre|limpio|libre|clean|safe|secure|propre|sûr|s[eé]curis[eé])\b[^.\n]{0,40}"
        + @"\b(?:telem[oó]vel|aparelho|tel[eé]fono|m[oó]vil|phone|device|t[eé]l[eé]phone|appareil)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly List<(string Key, string Text)> _deeds = [];
    private WatchReading? _before, _after;
    private WatchDecision? _decision;
    private bool _changedPhone;

    /// <summary>Guarda o que se encontrou antes de qualquer mudança.</summary>
    private void KeepBefore()
    {
        if (_before is null && InWatchService && WatchReport() is { WatchApps: not null } report)
            _before = new(report.CollectedAt, WatchPresenter.Build(report));
    }

    /// <summary>Aponta um facto. O que se diz de novo sobre a mesma coisa substitui o que estava.</summary>
    private void Note(string key, string? text)
    {
        _deeds.RemoveAll(d => d.Key == key);
        if (text is not null) _deeds.Add((key, text));
    }

    // Uma leitura feita antes da última mudança já não diz como o telemóvel ficou.
    private void PhoneChanged() => (_changedPhone, _after) = (true, null);

    private async Task<AgentToolResult> WriteReportAsync(JsonObject args, CancellationToken ct)
    {
        if (_before is not { } before || WatchReport() is not { } report)
            return new(false, "falhou: as aplicações deste telemóvel não foram verificadas; não há nada para pôr num relatório");
        var written = Text(args, "explicacao").Trim();
        if (written.Length is 0 or > MaxExplanation) return Refuse($"a explicação tem de ter entre 1 e {MaxExplanation} letras");
        if (Verdict.IsMatch(written))
            return Refuse("só o programa diz como ficou o telemóvel: tira a frase que o liga a «limpo», «seguro» ou «livre» e escreve só o que se passou");

        var explanation = ShowNames(written);
        var facts = new WatchFacts(DeviceNames.Full(report.Device), before, _decision, _changedPhone, _deeds.Select(d => d.Text).ToList(), _after);
        return await SaveReport!(new(explanation, WatchDocument.ToHtml(facts, explanation), WatchDocument.ToHtml(facts, null)), ct) switch
        {
            WatchReportEnd.Saved => new(true, "feito: o relatório ficou guardado onde a pessoa quis"),
            WatchReportEnd.NotWanted => new(true, "o relatório não ficou guardado, por escolha da pessoa; não insistas"),
            _ => new(false, "falhou: não se conseguiu guardar o relatório; pergunta se quer tentar noutra pasta"),
        };
    }
}
