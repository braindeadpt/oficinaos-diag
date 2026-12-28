using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Presentation;

namespace OficinaDiag.Agent;

/// <summary>
/// A limpeza do serviço de espionagem. Só abre depois de a pessoa escolher «Limpar» no ecrã,
/// cada aplicação pede o seu próprio sim, e o resultado é sempre o que se lê no fim.
/// </summary>
public sealed partial class AgentToolbox
{
    /// <summary>Pergunta à pessoa se se tira esta aplicação. Sem isto não há limpeza.</summary>
    public Func<AgentApp, CancellationToken, Task<bool>>? ConfirmClean { get; init; }

    /// <summary>Repete a verificação no telemóvel e atualiza o relatório. Falso se não se conseguiu ler.</summary>
    public Func<CancellationToken, Task<bool>>? CheckAgain { get; init; }

    private const string NotChosen = "a pessoa ainda não escolheu limpar; usa primeiro pedir_decisao";

    private bool _mayClean;
    // A resposta da pessoa sobre cada aplicação. Vale até ela voltar a decidir o que quer fazer.
    private readonly Dictionary<string, bool> _answers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _off = new(StringComparer.Ordinal);
    private readonly HashSet<string> _closed = new(StringComparer.Ordinal);

    private async Task<HashSet<string>?> InstalledAsync(CancellationToken ct, bool userOnly = false, bool disabledOnly = false)
    {
        var read = await execute(AdbCommands.ListPackages(userOnly, disabledOnly: disabledOnly, userZero: false), 15000, null, ct);
        return AndroidCollector.ReadableOutput(read) is { } output ? CorujaCleanup.ParsePackageNames(output) : null;
    }

    // O pacote «android» existe sempre: sem ele a lista veio cortada e uma app em falta não provava nada.
    private async Task<HashSet<string>?> AllInstalledAsync(CancellationToken ct) =>
        await InstalledAsync(ct) is { } all && all.Contains("android") ? all : null;

    private async Task<AgentToolResult> CleanAppAsync(JsonObject args, CancellationToken ct)
    {
        if (!_mayClean) return Refuse(NotChosen);
        var asked = Text(args, "aplicacao");
        var package = PackageOf(asked);
        if (!DeviceValidation.IsValidPackageName(package)) return Refuse("essa marca não existe; usa a que veio em ver_espionagem");
        var known = Watched.FirstOrDefault(a => a.Package == package);

        if (await AllInstalledAsync(ct) is not { } all || await InstalledAsync(ct, userOnly: true) is not { } byPerson)
            return new(false, "falhou: não consegui ler as aplicações do telemóvel; nada foi mexido");
        var shown = known is null ? AppNames.Of(package) is { } common ? $"{common} ({package})" : package : ShownName(known);
        void Tell(string outcome) => Note("app/" + package, L10n.F("watch.report.app." + outcome, shown));
        if (!all.Contains(package))
        {
            // Um pedido que não se confirmou na altura pode ter resultado.
            if (_deeds.Any(d => d.Key == "app/" + package)) Tell("gone");
            return new(true, asked + " já não está instalada");
        }
        if (AndroidProtectedPackages.IsNeeded(package)) return Refuse(asked + " faz falta ao telemóvel e não se tira");
        var erases = byPerson.Contains(package);
        if (!erases && known is null) return Refuse(asked + " veio de fábrica e não está na lista; não se tira aqui");

        if (!erases && await InstalledAsync(ct, disabledOnly: true) is { } already && already.Contains(package))
        {
            _off.Add(package);
            Tell("off");
            return new(true, asked + " veio de fábrica e já está desligada");
        }

        // Pergunta-se uma vez: um sim serve para repetir depois de desligar a administração, e um não
        // não se volta a pôr à prova.
        if (!_answers.TryGetValue(package, out var agreed))
            _answers[package] = agreed = ConfirmClean is not null && await ConfirmClean(new(shown, package, erases), ct);
        if (!agreed)
        {
            Tell("kept");
            return Refuse("a pessoa não quis mexer em " + asked + "; não insistas. Se ela mudar de ideias, usa pedir_decisao");
        }

        PhoneChanged();
        // Fica assim até uma leitura dizer outra coisa.
        Tell("unconfirmed");

        if (!erases)
        {
            await ChangeAsync("app/" + package, AdbCommands.DisableUser(package), AdbCommands.Enable(package), ct);
            if (await InstalledAsync(ct, disabledOnly: true) is not { } off) return Unconfirmed(asked);
            if (!off.Contains(package))
            {
                Tell("still");
                return new(false, $"falhou: {asked} veio de fábrica e o telemóvel não a deixou desligar");
            }
            _off.Add(package);
            Tell("off");
            return new(true, $"feito e confirmado: {asked} veio de fábrica, por isso não se apaga, mas ficou desligada");
        }

        var removal = await execute(AdbCommands.Uninstall(package, keepData: false), 60000, null, ct);
        if (await AllInstalledAsync(ct) is not { } after) return Unconfirmed(asked);
        Tell(after.Contains(package) ? "still" : "gone");
        if (!after.Contains(package)) return new(true, $"feito e confirmado: {asked} saiu do telemóvel");
        var answer = removal.StandardOutput + "\n" + removal.StandardError;
        return new(false, answer.Contains("DEVICE_POLICY_MANAGER", StringComparison.Ordinal)
            ? $"falhou: {asked} continua instalada porque é administradora do telemóvel. Pede à pessoa para abrir as Definições, "
                + "procurar «administração do dispositivo» e desligar essa aplicação; depois repete uma vez"
            : $"falhou: {asked} continua instalada; o telemóvel não a deixou tirar"
                // O resto da mensagem pode trazer o nome.
                + (Regex.Match(answer, @"\b[A-Z]+(?:_[A-Z]+)+\b") is { Success: true } code ? $" ({code.Value})" : ""));
    }

    private static AgentToolResult Unconfirmed(string asked) =>
        new(false, $"falhou: pedi para tirar {asked} mas não consegui confirmar; verifica outra vez antes de dizer que saiu");

    /// <summary>
    /// Liga a verificação de aplicações e tira a autorização para instalar outras. O que a própria
    /// app espiã tinha (ler o ecrã, administrar) já saiu com ela.
    /// </summary>
    private async Task<AgentToolResult> CloseDoorsAsync(CancellationToken ct)
    {
        if (!_mayClean) return Refuse(NotChosen);
        List<string> done = [], left = [];

        async Task<bool?> VerifierAsync() => AndroidSecurityAudit.ParseVerifierSettings(
            AndroidCollector.ReadableOutput(await execute(AdbCommands.ReadVerifierSettings(), 8000, null, ct))).Enabled;
        const string key = "package_verifier_enable";
        switch (await VerifierAsync())
        {
            case true:
                Note("verifier", L10n.T("watch.report.verifier.on"));
                done.Add("a verificação de aplicações já estava ligada");
                break;
            case null:
                Note("verifier", L10n.T("watch.report.verifier.unread"));
                left.Add("daqui não se vê se a verificação de aplicações está ligada");
                break;
            default:
                PhoneChanged();
                await ChangeAsync("global/" + key, AdbCommands.SettingsPut("global", key, "1"), AdbCommands.SettingsPut("global", key, "0"), ct);
                var on = await VerifierAsync();
                Note("verifier", L10n.T("watch.report.verifier." + (on switch { true => "on", false => "off", _ => "unread" })));
                if (on == true) done.Add("a verificação de aplicações ficou ligada");
                else left.Add(on is null ? "pedi para ligar a verificação de aplicações mas não consegui confirmar"
                    : "a verificação de aplicações continua desligada");
                break;
        }

        async Task<HashSet<string>?> InstallersAsync()
        {
            var allowed = AndroidSecurityAudit.ParseInstallPackagesAppOps(
                AndroidCollector.ReadableOutput(await execute(AdbCommands.DumpsysAppOps(), 30000, null, ct)));
            // As de fábrica, como a loja de aplicações, precisam desta autorização.
            if (allowed is null || await InstalledAsync(ct, userOnly: true) is not { } byPerson) return null;
            allowed.IntersectWith(byPerson);
            return allowed;
        }
        const string op = "REQUEST_INSTALL_PACKAGES";
        // O relatório é da pessoa: ali os nomes vão por extenso.
        string InFull(IEnumerable<string> packages) => string.Join(", ", packages.Select(p => ShowNames(Label(p))));
        Note("installers", null);
        if (await InstallersAsync() is not { } before)
        {
            Note("installers", L10n.T("watch.report.installers.unread"));
            left.Add("não consegui ler que aplicações podem instalar outras");
        }
        else if (before.Count == 0) done.Add("nenhuma aplicação instalada depois podia instalar outras");
        else
        {
            PhoneChanged();
            // Quem voltou a poder instalar deixa de contar como fechada até se ler outra vez.
            _closed.ExceptWith(before);
            foreach (var package in before)
                await ChangeAsync(package + "/" + op, AdbCommands.AppOpsSet(package, op, "deny"), AdbCommands.AppOpsSet(package, op, "allow"), ct);
            if (await InstallersAsync() is not { } after)
            {
                Note("installers", L10n.T("watch.report.installers.unread"));
                left.Add("tirei a autorização de instalar outras aplicações mas não consegui confirmar");
            }
            else
            {
                if (before.Except(after).ToList() is { Count: > 0 } closed)
                {
                    _closed.UnionWith(closed);
                    done.Add("já não podem instalar outras aplicações: " + string.Join(", ", closed.Select(Label)));
                }
                _closed.ExceptWith(after);
                if (after.Count > 0)
                {
                    Note("installers", L10n.F("watch.report.installers.left", InFull(after)));
                    left.Add("ainda podem instalar outras aplicações: " + string.Join(", ", after.Select(Label)));
                }
            }
        }

        Note("closed", _closed.Count > 0 ? L10n.F("watch.report.installers.closed", InFull(_closed)) : null);

        return new(left.Count == 0, (done.Count > 0 ? "feito e confirmado: " + string.Join("; ", done) + "\n" : "")
            + (left.Count > 0 ? "por fazer: " + string.Join("; ", left) + "\n" : "")
            + "pede à pessoa para confirmar na Play Store, em Play Protect, que a análise de aplicações está ligada");
    }

    private async Task<AgentToolResult> CheckAgainAsync(CancellationToken ct)
    {
        if (!await CheckAgain!(ct))
            return new(false, "falhou: não consegui ler o telemóvel outra vez; não digas que ficou resolvido");
        if (WatchReport() is { } report) _after = new(DateTimeOffset.UtcNow, WatchPresenter.Build(report));
        var read = ReadWatch();
        return read with { Text = "verificação nova, feita agora\n" + read.Text };
    }

    /// <summary>Uma app da lista só se diz pela marca, também dentro de uma frase do programa.</summary>
    private string Label(string package)
    {
        for (var i = 0; i < Watched.Count; i++)
            if (Watched[i].Package == package) return Mark(i);
        return AppNames.Of(package) is { } name ? $"{name} ({package})" : package;
    }
}
