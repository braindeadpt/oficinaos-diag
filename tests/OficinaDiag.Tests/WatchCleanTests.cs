using System.Text.Json.Nodes;
using OficinaDiag.Agent;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Reports;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>A limpeza do serviço de espionagem, contra um telemóvel a fingir que muda mesmo de estado.</summary>
public sealed class WatchCleanTests
{
    private const string Spy = "com.ispyoo";
    private const string Disguised = "com.exemplo.notas";
    private const string Factory = "app.trackview";
    private const string Reader = "com.outra.leitora";

    private readonly HashSet<string> _byPerson = [Spy, Disguised, Reader];
    private readonly HashSet<string> _factory = ["android", "com.android.vending", "com.android.chrome", Factory];
    private readonly HashSet<string> _disabled = [];
    private readonly HashSet<string> _installers = [Spy, Reader, "com.android.vending"];
    private readonly HashSet<string> _administrators = [];
    private readonly List<DeviceCommand> _writes = [];
    private readonly List<AgentApp> _asked = [];
    private string _verifier = "0";
    private bool _refusesOff, _silent, _losesAfterRemoval, _losesVerifier, _losesAppOps, _connected = true, _yes = true, _readsAgain = true;
    private WatchDecision _decision = WatchDecision.Clean;
    private WatchReportEnd _end = WatchReportEnd.Saved;
    private readonly List<WatchReportDraft> _drafts = [];
    private readonly DeviceReport _report = new()
    {
        Platform = "android",
        WatchApps = [new(Spy, "TheTruthSpy", WatchAppKind.Spyware),
            new(Disguised, "Hoverwatch", WatchAppKind.Spyware, BySigner: true),
            new(Factory, "TrackView", WatchAppKind.Control)],
        ScreenReaders = [],
        UnverifiedApps = [],
    };

    private readonly AgentToolbox _box;

    public WatchCleanTests() => _box = new((command, _, _, _) => Task.FromResult(Answer(command)))
    {
        PhoneReady = () => _connected,
        WatchApps = () => _report.WatchApps,
        WatchReport = () => _report,
        AskDecision = _ => Task.FromResult(_decision),
        ConfirmClean = (app, _) =>
        {
            _asked.Add(app);
            return Task.FromResult(_yes);
        },
        CheckAgain = _ =>
        {
            if (_readsAgain) _report.WatchApps = _report.WatchApps!.Where(a => _byPerson.Contains(a.Package) || _factory.Contains(a.Package)).ToList();
            return Task.FromResult(_readsAgain);
        },
        SaveReport = (draft, _) =>
        {
            _drafts.Add(draft);
            return Task.FromResult(_end);
        },
    };

    private DeviceExecResult Answer(DeviceCommand command)
    {
        static DeviceExecResult Say(string text, int exit = 0) =>
            new() { Started = true, Completed = true, ExitCode = exit, StandardOutput = text };
        if (command.Risk != DeviceRisk.Leitura) _writes.Add(command);
        if (_silent) return Say("", 1);
        var args = command.Arguments;
        var last = args[^1];
        switch (command.Id)
        {
            case "android.list-packages":
                var listed = args.Contains("-d") ? _disabled : args.Contains("-3") ? _byPerson : _byPerson.Union(_factory);
                return Say(string.Join('\n', listed.Select(p => "package:" + p)));
            case "android.uninstall":
                if (_administrators.Contains(last)) return Say("Failure [DELETE_FAILED_DEVICE_POLICY_MANAGER]", 1);
                _byPerson.Remove(last);
                _silent = _losesAfterRemoval;
                return Say("Success");
            case "android.disable-user":
                if (!_refusesOff) _disabled.Add(last);
                return Say("");
            case "android.read-verifier-settings": return Say($"V1={_verifier}\nV2=1");
            case "android.settings.put": _verifier = _losesVerifier ? "null" : last; return Say("");
            case "android.dumpsys.appops":
                return Say("Current AppOps Service state:\n" + string.Join('\n',
                    _installers.Select(p => $"  Package {p}:\n    REQUEST_INSTALL_PACKAGES (allow):")));
            case "android.appops.set": _installers.Remove(command.AuditArguments["package"]!); _silent = _losesAppOps; return Say("");
            default: throw new Xunit.Sdk.XunitException("comando inesperado: " + command.Id);
        }
    }

    private Task<AgentToolResult> Run(string name, string? app = null) =>
        _box.RunAsync(name, app is null ? [] : new JsonObject { ["aplicacao"] = app }, default);

    private async Task<AgentToolResult> Clean(string app)
    {
        await Run("pedir_decisao");
        return await Run("limpar_aplicacao", app);
    }

    private static void NoNames(string text)
    {
        foreach (var name in new[] { "ispyoo", "TheTruthSpy", Disguised, "Hoverwatch", "trackview" })
            Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SemAPessoaEscolherLimpar_NadaMuda()
    {
        Assert.False((await Run("limpar_aplicacao", "[app 1]")).Ok);
        Assert.False((await Run("fechar_portas")).Ok);
        foreach (var other in new[] { WatchDecision.Leave, WatchDecision.GetHelp })
        {
            _decision = WatchDecision.Clean;
            await Run("pedir_decisao");
            // Mudar de ideias volta a fechar a limpeza.
            _decision = other;
            Assert.False((await Clean("[app 1]")).Ok);
            Assert.False((await Run("fechar_portas")).Ok);
        }
        Assert.Empty(_writes);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task TiraSoAAppPedida_ComOSimDaPessoa_ESemONomeSeguir()
    {
        var done = await Clean("[app 1]");
        Assert.True(done.Ok, done.Text);
        Assert.Equal("feito e confirmado: [app 1] saiu do telemóvel", done.Text);
        var app = Assert.Single(_asked);
        Assert.Equal("TheTruthSpy (com.ispyoo)", app.Name);
        Assert.True(app.Erases);
        Assert.Equal(["shell", "pm", "uninstall", "--user", "0", Spy], Assert.Single(_writes).Arguments);
    }

    [Fact]
    public async Task ONaoDaPessoaPara_ESemLeituraNadaSeMexe()
    {
        _yes = false;
        Assert.False((await Clean("[app 1]")).Ok);
        _yes = true;
        // A IA não pode insistir até ouvir um sim: só uma nova decisão volta a perguntar.
        Assert.False((await Run("limpar_aplicacao", "[app 1]")).Ok);
        Assert.Single(_asked);
        _silent = true;
        Assert.Contains("nada foi mexido", (await Clean("[app 1]")).Text);
        _silent = false;
        _factory.Remove("android");
        Assert.Contains("nada foi mexido", (await Clean("[app 1]")).Text);
        Assert.Empty(_writes);
    }

    [Fact]
    public async Task UmaAppAdministradoraNaoSai_ERepetirNaoVoltaAPerguntar()
    {
        _administrators.Add(Spy);
        var first = await Clean("[app 1]");
        Assert.False(first.Ok);
        Assert.Contains("administradora", first.Text);
        _administrators.Clear();
        Assert.True((await Run("limpar_aplicacao", "[app 1]")).Ok);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task ADeFabricaDesligaSe_ESoSeDizDesligadaSeFicou()
    {
        _refusesOff = true;
        Assert.False((await Clean("[app 3]")).Ok);
        _refusesOff = false;
        Assert.Contains("ficou desligada", (await Clean("[app 3]")).Text);
        Assert.False(_asked[0].Erases);
        var (writes, asked) = (_writes.Count, _asked.Count);
        Assert.Contains("já está desligada", (await Clean("[app 3]")).Text);
        Assert.Equal((writes, asked), (_writes.Count, _asked.Count));
        Assert.DoesNotContain(_writes, w => w.Id == "android.uninstall");
        Assert.Contains("[app 3]: localização ou controlo parental, vendida às claras; de fábrica, já desligada", (await Run("ver_espionagem")).Text);
    }

    [Theory]
    [InlineData("com.android.chrome")]
    [InlineData("com.android.vending")]
    [InlineData("android")]
    [InlineData("[app 9]")]
    [InlineData(Spy)]
    [InlineData("com.x; reboot")]
    public async Task OQueNaoSePodeTirar_NemChegaAPerguntar(string app)
    {
        var refused = await Clean(app);
        Assert.False(refused.Ok, refused.Text);
        Assert.Empty(_writes);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task UmaAppForaDaLista_TambemSePodeTirar()
    {
        Assert.True((await Clean(Reader)).Ok);
        Assert.Equal(Reader, Assert.Single(_asked).Name);
        Assert.DoesNotContain(Reader, _byPerson);
    }

    [Fact]
    public async Task FechaAsPortas_EConfirmaLendoOutraVez()
    {
        await Run("pedir_decisao");
        var closed = await Run("fechar_portas");
        Assert.True(closed.Ok, closed.Text);
        NoNames(closed.Text);
        Assert.Contains("a verificação de aplicações ficou ligada", closed.Text);
        Assert.Contains("[app 1]", closed.Text);
        Assert.Contains(Reader, closed.Text);
        // A loja de aplicações precisa de instalar.
        Assert.Equal(["com.android.vending"], _installers);

        _writes.Clear();
        Assert.True((await Run("fechar_portas")).Ok);
        Assert.Empty(_writes);
    }

    [Fact]
    public async Task OQueNaoSeVe_NaoSeDaPorFechado()
    {
        _verifier = "null";
        await Run("pedir_decisao");
        var closed = await Run("fechar_portas");
        Assert.False(closed.Ok);
        Assert.Contains("por fazer: daqui não se vê se a verificação de aplicações está ligada", closed.Text);
        Assert.DoesNotContain(_writes, w => w.Id == "android.settings.put");
        _silent = true;
        Assert.Contains("não consegui ler que aplicações podem instalar outras", (await Run("fechar_portas")).Text);
    }

    [Fact]
    public async Task VerificacaoLigadaMasPorConfirmar_NaoSeDizDesligada()
    {
        _losesVerifier = true;
        await Run("pedir_decisao");
        var closed = await Run("fechar_portas");
        Assert.False(closed.Ok);
        Assert.Contains("por fazer: pedi para ligar a verificação de aplicações mas não consegui confirmar", closed.Text);
        Assert.DoesNotContain("continua desligada", closed.Text);
        Assert.Contains(L10n.T("watch.report.verifier.unread"), (await Report()).Text);
    }

    [Fact]
    public async Task AppQueVoltouAPoderInstalar_NaoFicaComoFechadaSemSeConfirmar()
    {
        _installers.Remove(Spy);
        await Run("pedir_decisao");
        await Run("fechar_portas");
        Assert.Contains("Já não podem instalar outras apps: " + Reader, (await Report()).Text);

        _installers.Add(Reader);
        _losesAppOps = true;
        Assert.False((await Run("fechar_portas")).Ok);
        var text = (await Report()).Text;
        Assert.DoesNotContain("Já não podem instalar", text);
        Assert.Contains(L10n.T("watch.report.installers.unread"), text);
    }

    [Fact]
    public async Task VerificarOutraVez_MantemAsMarcasEOSegredo()
    {
        await Clean("[app 1]");
        var again = await Run("verificar_outra_vez");
        Assert.True(again.Ok);
        Assert.StartsWith("verificação nova, feita agora", again.Text);
        Assert.Contains("[app 1]: espiã conhecida; já não está instalada", again.Text);
        Assert.Contains("[app 2]: espiã conhecida; com outro nome", again.Text);
        Assert.Contains("estado=encontrada", again.Text);

        // A segunda app só se conhece pela assinatura: depois de sair, o nome continua escondido.
        await Run("limpar_aplicacao", "[app 2]");
        await Run("verificar_outra_vez");
        Assert.DoesNotContain(_report.WatchApps!, a => a.Package == Disguised);
        Assert.Equal("era a [app 2]", _box.KeepPrivate("era a " + Disguised));
        Assert.False((await _box.RunAsync("ver_aplicacao", new JsonObject { ["pacote"] = Disguised }, default)).Ok);

        _readsAgain = false;
        Assert.Contains("não digas que ficou resolvido", (await Run("verificar_outra_vez")).Text);
    }

    [Fact]
    public void ComOCaboFora_NaoHaLimpeza()
    {
        string[] changing = ["limpar_aplicacao", "fechar_portas", "verificar_outra_vez"];
        Assert.Equal(changing.Order(), _box.Names.Intersect(changing).Order());
        foreach (var name in changing) Assert.NotEqual("agent.tool." + name, L10n.T("agent.tool." + name));
        _connected = false;
        Assert.Empty(_box.Names.Intersect(changing));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALeituraRepetida_AtualizaORelatorio_ESemRespostaNaoOMuda(bool audited)
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-espionagem-");
        try
        {
            var adb = Path.Combine(dir.FullName, "adb.exe");
            File.WriteAllText(adb, "fake");
            var packages = "";
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                return new(line.Contains("pm list packages -3 -f -i") ? "#fim" : line.Contains("pm list packages") ? packages
                    : line.Contains("package_verifier_enable") ? "V1=1\nV2=1" : "", "", 0, false, false, true);
            });
            _report.Set("security.mdm", "pass", "sem gestão");
            if (audited) _report.Set("security.audit.sideload", "info", "ficou a meio");

            Assert.False(await new AndroidCollector(exec).CheckWatchAgainAsync(_report, "SERIEDETESTE1", default));
            Assert.Equal(3, _report.WatchApps!.Count);

            packages = $"package:android\npackage:{Factory}\n";
            Assert.True(await new AndroidCollector(exec).CheckWatchAgainAsync(_report, "SERIEDETESTE1", default));
            Assert.Equal(Factory, Assert.Single(_report.WatchApps!).Package);
            Assert.Equal("pass", _report.Results["security.mdm"].Status);
            if (audited) Assert.Equal("pass", _report.Results["security.audit.verifier"].Status);
            else Assert.DoesNotContain("security.audit.verifier", _report.Results.Keys);
        }
        finally { dir.Delete(true); }
    }

    private async Task<(AgentToolResult Result, string Text)> Report(string explanation = "A pessoa viu a [app 1] e decidiu.")
    {
        var result = await _box.RunAsync("escrever_relatorio", new JsonObject { ["explicacao"] = explanation }, default);
        return (result, _drafts.Count == 0 ? "" : System.Net.WebUtility.HtmlDecode(_drafts[^1].Html));
    }

    [Fact]
    public async Task ORelatorio_ContaOAntesOQueSeFezEODepois_ESoOProgramaDizOsFactos()
    {
        _report.Device.Serial = "SERIEDETESTE1";
        _administrators.Add(Disguised);
        await Clean("[app 1]");
        await Run("limpar_aplicacao", "[app 2]");
        await Run("limpar_aplicacao", "[app 3]");
        await Run("fechar_portas");
        Assert.Contains(L10n.T("watch.report.unchecked"), (await Report()).Text);

        await Run("verificar_outra_vez");
        var (result, text) = await Report("A pessoa viu a [app 1] <script>alert(1)</script>");
        Assert.True(result.Ok);
        NoNames(result.Text);
        var after = text.IndexOf("Nova verificação em", StringComparison.Ordinal);
        Assert.Contains("TheTruthSpy: app espiã (com.ispyoo)", text[..after]);
        Assert.Contains("Saiu do telemóvel: TheTruthSpy (com.ispyoo).", text);
        Assert.Contains("continua no telemóvel: Hoverwatch (com.exemplo.notas).", text);
        Assert.Contains("veio de fábrica e não se apaga: TrackView (app.trackview).", text);
        Assert.Contains("Já não podem instalar outras apps: ", text);
        Assert.Contains("A verificação de apps do Android está ligada.", text);
        Assert.Contains(L10n.T("watch.service.decide.clean"), text);
        Assert.DoesNotContain("TheTruthSpy: app espiã", text[after..]);
        Assert.DoesNotContain(L10n.T("watch.report.unchecked"), text);
        Assert.DoesNotContain("SERIEDETESTE1", text);

        Assert.Contains("A pessoa viu a TheTruthSpy (com.ispyoo)", _drafts[^1].Html);
        Assert.DoesNotContain("<script", _drafts[^1].Html);
        Assert.DoesNotContain("A pessoa viu", _drafts[^1].FactsHtml);
        Assert.DoesNotContain(L10n.T("watch.report.byai"), _drafts[^1].FactsHtml);
        Assert.Contains("Saiu do telem", _drafts[^1].FactsHtml);
    }

    [Fact]
    public async Task ORelatorioDeQuemNaoMexeu_DizQueNadaMudou_ETambemSemCabo()
    {
        await Run("ver_espionagem");
        _decision = WatchDecision.GetHelp;
        await Run("pedir_decisao");
        _connected = false;
        var (result, text) = await Report();
        Assert.True(result.Ok);
        Assert.Contains(L10n.T("watch.report.untouched"), text);
        Assert.Contains(L10n.T("watch.service.decide.help"), text);
        Assert.DoesNotContain(L10n.T("watch.report.unchecked"), text);
        Assert.Contains(L10n.T("watch.report.keep"), text);
        Assert.Contains("116 006", text);
    }

    [Fact]
    public async Task OQueNaoSeConfirmou_FicaPorConfirmarNoRelatorio()
    {
        _yes = false;
        await Clean("[app 3]");
        Assert.Contains("Ficou como estava, por decisão da pessoa: TrackView", (await Report()).Text);
        Assert.Contains(L10n.T("watch.report.untouched"), (await Report()).Text);

        _yes = true;
        _losesAfterRemoval = true;
        await Clean("[app 1]");
        Assert.Contains("não se conseguiu confirmar: TheTruthSpy", (await Report()).Text);
        _silent = _losesAfterRemoval = false;
        await Run("limpar_aplicacao", "[app 1]");
        Assert.Contains("Saiu do telemóvel: TheTruthSpy", (await Report()).Text);
    }

    [Theory]
    [InlineData("O telemóvel ficou limpo.")]
    [InlineData("Agora o teu telemóvel já está seguro")]
    [InlineData("The phone is now clean.")]
    [InlineData("Le téléphone est sûr.")]
    [InlineData("Ficou limpo o telemóvel.")]
    [InlineData("Está agora totalmente seguro este aparelho")]
    [InlineData("It's now safe to use the phone.")]
    [InlineData("Il est propre, ce téléphone.")]
    [InlineData("")]
    public async Task AExplicacaoNaoPodeDizerQueFicouLimpo(string explanation)
    {
        Assert.False((await Report(explanation)).Result.Ok);
        Assert.Empty(_drafts);
    }

    [Theory]
    [InlineData("A pessoa quis limpar o telemóvel.")]
    [InlineData("É mais seguro mudar as palavras-passe noutro telemóvel.")]
    [InlineData("The person chose to clean the phone.")]
    [InlineData("L'app est sur le téléphone. La vérification porte sur le téléphone et sur les apps connues.")]
    public async Task AExplicacaoPodeContarOQueSePassou(string explanation) =>
        Assert.True((await Report(explanation)).Result.Ok);

    [Fact]
    public async Task SemDecisao_ORelatorioDiloEmVezDeOCalar()
    {
        Assert.Contains(L10n.T("watch.report.undecided"), (await Report()).Text);
        await Run("pedir_decisao");
        Assert.DoesNotContain(L10n.T("watch.report.undecided"), (await Report()).Text);
    }

    [Fact]
    public async Task AppRecusadaQueDepoisDesapareceu_SaiuSemDizerQuemATirou()
    {
        _yes = false;
        await Clean("[app 1]");
        _byPerson.Remove(Spy);
        await Run("limpar_aplicacao", "[app 1]");
        var text = (await Report()).Text;
        Assert.Contains("Saiu do telemóvel: TheTruthSpy", text);
        Assert.DoesNotContain("por decisão da pessoa", text);
        Assert.Contains(L10n.T("watch.report.untouched"), text);
    }

    [Fact]
    public async Task GuardarOuNao_EDaPessoa_EUmaFalhaNaoPassaPorGuardado()
    {
        _end = WatchReportEnd.NotWanted;
        Assert.Contains("não ficou guardado", (await Report()).Result.Text);
        _end = WatchReportEnd.Failed;
        Assert.False((await Report()).Result.Ok);
    }

    private sealed class Notes : IDeviceAuditSink
    {
        public List<DeviceAuditEntry> Entries { get; } = [];
        public void Write(DeviceAuditEntry entry) => Entries.Add(entry);
    }

    [Fact]
    public void ORegistoDesteComputadorNaoGuardaQueAppSaiu()
    {
        var notes = new Notes();
        var undo = AdbCommands.Enable(Spy);
        var command = AdbCommands.AppOpsSet(Spy, "REQUEST_INSTALL_PACKAGES", "deny");
        new PrivateAuditSink(notes).Write(new(DateTimeOffset.UnixEpoch, command.Id, command.Risk, "SERIE", command.AuditArguments,
            true, 0, false, false, false, null, new(undo.Id, undo.AuditArguments)));
        var entry = Assert.Single(notes.Entries);
        Assert.Equal("app do serviço", entry.Arguments["package"]);
        Assert.Equal("app do serviço", entry.Undo!.Arguments["package"]);
        Assert.Equal("deny", entry.Arguments["mode"]);
    }
}
