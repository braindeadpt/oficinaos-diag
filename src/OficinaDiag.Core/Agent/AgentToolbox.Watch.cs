using System.Text;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;

namespace OficinaDiag.Agent;

/// <summary>
/// As leituras e as perguntas do serviço de espionagem. O que muda o telemóvel está em AgentToolbox.Clean.cs.
/// O nome das apps da lista fica no programa; a IA conhece-as por [app 1], [app 2].
/// </summary>
public sealed partial class AgentToolbox
{
    /// <summary>Fecha tudo sem dizer porquê. Quem a trata é a conversa, porque nem a resposta se mostra.</summary>
    internal const string HushTool = "parar_sem_dizer";

    private static readonly Regex AppMark = new(@"\[app (\d{1,3})\]", RegexOptions.CultureInvariant);

    /// <summary>
    /// Mostra as três saídas com o mesmo peso e devolve a escolha da pessoa. Ter esta
    /// pergunta é o que faz desta conversa o serviço de espionagem.
    /// </summary>
    public Func<CancellationToken, Task<WatchDecision>>? AskDecision { get; init; }

    /// <summary>O relatório com o que a verificação encontrou.</summary>
    public Func<DeviceReport?> WatchReport { get; init; } = () => null;

    private bool InWatchService => AskDecision is not null;

    private readonly List<WatchApp> _watched = [];

    /// <summary>
    /// Tudo o que se encontrou desde o início. Só cresce: uma app que já saiu continua com a sua marca,
    /// e o nome dela continua a não seguir para a IA.
    /// </summary>
    private IReadOnlyList<WatchApp> Watched
    {
        get
        {
            if (!InWatchService) return [];
            foreach (var app in WatchApps() ?? [])
                if (_watched.All(w => w.Package != app.Package)) _watched.Add(app);
            return _watched;
        }
    }

    private IReadOnlyList<WatchApp>? Hidden => InWatchService ? Watched : WatchApps();

    private List<string> WatchNames()
    {
        List<string> names = ["ver_espionagem", "ver_estado", "esperar", "concluir", "pedir_decisao", HushTool];
        if (AskPerson is not null) names.Add("pedir_a_pessoa");
        // Não toca no telemóvel: também se faz com o cabo já tirado.
        if (SaveReport is not null) names.Add("escrever_relatorio");
        if (!PhoneReady()) return names;
        names.AddRange(["ver_aplicacao", "ver_definicao"]);
        if (ConfirmClean is not null) names.AddRange(["limpar_aplicacao", "fechar_portas"]);
        if (CheckAgain is not null) names.Add("verificar_outra_vez");
        return names;
    }

    private static string Mark(int index) => $"[app {index + 1}]";

    private static string ShownName(WatchApp app) => $"{app.Family} ({app.Package})";

    /// <summary>O pacote por trás de uma marca, ou o próprio texto se não for uma marca.</summary>
    private string PackageOf(string text) =>
        AppMark.Match(text) is { Success: true } mark && mark.Value == text
            && int.Parse(mark.Groups[1].Value) is var number && number >= 1 && number <= Watched.Count
            ? Watched[number - 1].Package : text;

    /// <summary>O que a IA escreveu, com as marcas trocadas pelos nomes, só para o ecrã.</summary>
    public string ShowNames(string text) => AppMark.Replace(text, mark =>
        int.Parse(mark.Groups[1].Value) is var number && number >= 1 && number <= Watched.Count
            ? ShownName(Watched[number - 1]) : mark.Value);

    /// <summary>Quem está ao computador lê os nomes no ecrã e pode escrevê-los: voltam a ser marcas antes de sair.</summary>
    private string HideNames(string text)
    {
        for (var i = 0; i < Watched.Count; i++)
            foreach (var name in new[] { ShownName(Watched[i]), Watched[i].Package, Watched[i].Family })
                text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)", Mark(i),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return text;
    }

    private AgentToolResult ReadWatch()
    {
        if (WatchReport() is not { } report || report.WatchApps is not { } apps)
            return new(false, "falhou: as aplicações deste telemóvel não foram verificadas; isto não quer dizer que não haja nenhuma");

        var text = new StringBuilder("estado=").AppendLine(
            apps.Any(a => a.Kind == WatchAppKind.Spyware) ? "encontrada"
            : apps.Count > 0 ? "só localização ou controlo"
            : report.UnverifiedApps is { Count: 0 } ? "nada da lista" : "incompleta");
        for (var i = 0; i < Watched.Count; i++)
        {
            var app = Watched[i];
            text.Append(Mark(i)).Append(": ")
                .Append(app.Kind == WatchAppKind.Spyware ? "espiã conhecida" : "localização ou controlo parental, vendida às claras")
                .Append(app.BySigner ? "; com outro nome, reconhecida pela assinatura" : "")
                .AppendLine(apps.All(a => a.Package != app.Package) ? "; já não está instalada"
                    : _off.Contains(app.Package) ? "; de fábrica, já desligada" : "");
        }

        List<string> signals = [];
        if (report.ScreenReaders is not { } readers) signals.Add("não se conseguiu ler que outras aplicações leem o ecrã");
        else if (readers.Count > 0) signals.Add("outras aplicações que conseguem ler o ecrã: " + Named(readers));
        foreach (var (key, meaning) in Signals)
            if (report.Results.TryGetValue(key, out var check) && check.Status == "warn") signals.Add(meaning);
        text.Append("sinais: ").AppendLine(signals.Count == 0 ? "nenhum" : string.Join("; ", signals));

        text.Append("por verificar: ").Append(report.UnverifiedApps switch
        {
            null => "as aplicações que não vieram da Play Store",
            { Count: 0 } => "nenhuma",
            var missing => Named(missing),
        });
        return new(true, text.ToString());
    }

    private static readonly (string Key, string Meaning)[] Signals =
    [
        ("security.mdm", "o telemóvel é gerido à distância, pode ser de uma empresa"),
        ("security.audit.permissions", "há aplicações de fora da Play Store com acesso a SMS, contactos ou chamadas"),
        ("security.audit.installpackages", "há aplicações com autorização para instalar outras"),
        ("security.audit.verifier", "a verificação de aplicações do Android está desligada"),
    ];

    private static string Named(IEnumerable<string> packages) =>
        string.Join(", ", packages.Select(p => AppNames.Of(p) is { } name ? $"{name} ({p})" : p));

    private async Task<AgentToolResult> DecideAsync(CancellationToken ct)
    {
        var decision = await AskDecision!(ct);
        // Vale a última decisão: quem muda de ideias volta a fechar a limpeza.
        _mayClean = decision == WatchDecision.Clean;
        _answers.Clear();
        _decision = decision;
        return new(true, decision switch
        {
            WatchDecision.Clean => "escolheu: limpar",
            WatchDecision.GetHelp => "escolheu: pedir_ajuda. O programa já mostrou os contactos",
            _ => "escolheu: deixar",
        });
    }
}
