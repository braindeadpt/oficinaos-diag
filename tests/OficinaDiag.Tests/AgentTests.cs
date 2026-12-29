using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using OficinaDiag.Agent;
using OficinaDiag.Cloud;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Firmware;
using OficinaDiag.Install;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O agente decide, o programa trava. Estes testes fazem de IA e de telemóvel
/// para provar que nenhuma decisão do modelo passa por cima dos travões.
/// </summary>
public sealed class AgentTests
{
    private const string Owner = "pt.oficinaos.coruja/org.abueloos.os.AbueloDeviceAdminReceiver";

    private const string OwnerActive = "Device Owner:\n    admin=ComponentInfo{" + Owner + "}\n";

    private sealed class Phone
    {
        public readonly List<string> Commands = [];
        public Func<string, DeviceExecResult?> Reply = _ => null;

        public Task<DeviceExecResult> Execute(DeviceCommand command, int ms, DeviceAuditUndo? undo, CancellationToken ct)
        {
            var line = string.Join(' ', command.Arguments);
            Commands.Add(line);
            return Task.FromResult(Reply(line) ?? Out(""));
        }
    }

    private static DeviceExecResult Out(string text, int exit = 0) =>
        new() { Started = true, Completed = true, ExitCode = exit, StandardOutput = text };

    private static AgentToolbox Install(Phone phone, bool? confirm = null) => new(phone.Execute)
    {
        ResolveArtifact = (id, _) => id == "coruja-apk"
            ? Task.FromResult(Path.Combine(Path.GetTempPath(), "coruja.apk"))
            : throw new InvalidOperationException("artefacto fora desta instalação"),
        ConfirmOwner = confirm is { } yes ? _ => Task.FromResult(yes) : null,
        AskPerson = (_, _, _) => Task.FromResult("feito"),
        Wait = (_, _) => Task.CompletedTask,
    };

    private static Task<AgentToolResult> Run(AgentToolbox box, string name, params (string, JsonNode)[] args) =>
        box.RunAsync(name, new JsonObject(args.Select(a => KeyValuePair.Create(a.Item1, (JsonNode?)a.Item2))), default);

    [Theory]
    [InlineData(SamsungSystemOutcome.Newer, true, "última=A105FNXXS9CWC1")]
    [InlineData(SamsungSystemOutcome.Current, true, "já tem a última")]
    [InlineData(SamsungSystemOutcome.Unknown, true, "não sei se há mais nova")]
    [InlineData(SamsungSystemOutcome.NotFound, true, "não há sistema oficial")]
    [InlineData(SamsungSystemOutcome.Failed, false, "internet")]
    [InlineData(SamsungSystemOutcome.Unsupported, false, "modelo ou país")]
    [InlineData(SamsungSystemOutcome.Missing, false, "falta uma parte")]
    public async Task ProcurarSistema_SoLe_EDizOQueEncontrou(SamsungSystemOutcome outcome, bool ok, string expected)
    {
        var phone = SamsungPhone("A105FNXXS9CWB1");
        (string, string, string)? asked = null;
        var box = new AgentToolbox(phone.Execute)
        {
            // Procurar não é uma mudança: não gasta a pergunta que protege o telemóvel.
            ConfirmChanges = _ => throw new Xunit.Sdk.XunitException("procurar não pede licença para mexer"),
            LookForSystem = (model, region, installed, _) =>
            {
                asked = (model, region, installed);
                return Task.FromResult(new SamsungSystemResult(outcome, "A105FNXXS9CWC1/A105FNOXM9CWC1/A105FNXXS9CWC1/A105FNXXS9CWC1"));
            },
        };
        var result = await Run(box, "procurar_sistema");
        Assert.Equal(ok, result.Ok);
        Assert.Contains(expected, result.Text);
        Assert.Equal(("SM-A105FN", "TPH", "A105FNXXS9CWB1"), asked);
        Assert.All(phone.Commands, c => Assert.Contains("getprop", c));
    }

    [Fact]
    public async Task ProcurarSistema_SemLerAVersao_NaoPergunta_EForaDeUmSamsungNaoExiste()
    {
        var box = new AgentToolbox(SamsungPhone("").Execute)
        {
            LookForSystem = (_, _, _, _) => throw new Xunit.Sdk.XunitException("sem versão não há o que comparar"),
        };
        Assert.False((await Run(box, "procurar_sistema")).Ok);
        Assert.DoesNotContain("procurar_sistema", new AgentToolbox(new Phone().Execute).Names);
    }

    [Theory]
    [InlineData(SamsungSystemOutcome.Newer, SamsungDownloadOutcome.Ready, true, "passou a verificação")]
    [InlineData(SamsungSystemOutcome.Current, SamsungDownloadOutcome.Ready, true, "não foi alterado")]
    [InlineData(SamsungSystemOutcome.Newer, SamsungDownloadOutcome.Declined, false, "não quis")]
    [InlineData(SamsungSystemOutcome.Newer, SamsungDownloadOutcome.Failed, false, "continua de onde ficou")]
    [InlineData(SamsungSystemOutcome.Unknown, null, false, "não sei se há mais nova")]
    [InlineData(SamsungSystemOutcome.NotFound, null, false, "não há sistema oficial")]
    public async Task DescarregarSistema_SoAUltimaDaLista_ENaoMexeNoTelemovel(
        SamsungSystemOutcome found, SamsungDownloadOutcome? outcome, bool ok, string expected)
    {
        const string latest = "A105FNXXS9CWC1/A105FNOXM9CWC1/A105FNXXS9CWC1/A105FNXXS9CWC1";
        var phone = SamsungPhone("A105FNXXS9CWB1");
        string? asked = null;
        var box = new AgentToolbox(phone.Execute)
        {
            LookForSystem = (_, _, _, _) => Task.FromResult(new SamsungSystemResult(found, latest)),
            DownloadSystem = (model, region, version, _) =>
            {
                asked = $"{model} {region} {version}";
                return Task.FromResult(outcome ?? throw new Xunit.Sdk.XunitException("sem versão certa não se descarrega"));
            },
        };
        // A IA pode escrever outra versão: não conta.
        var result = await Run(box, "descarregar_sistema", ("versao", "A105FNXXU1AAA1"));
        Assert.Equal(ok, result.Ok);
        Assert.Contains(expected, result.Text);
        Assert.Equal(outcome is null ? null : "SM-A105FN TPH " + latest, asked);
        Assert.All(phone.Commands, c => Assert.Contains("getprop", c));
        Assert.DoesNotContain("descarregar_sistema", new AgentToolbox(phone.Execute).Names);
    }

    [Theory]
    [InlineData(SamsungSystemOutcome.Newer, SamsungInstallOutcome.Installed, true, "feito e confirmado")]
    [InlineData(SamsungSystemOutcome.Current, SamsungInstallOutcome.Declined, false, "não quis")]
    [InlineData(SamsungSystemOutcome.Current, SamsungInstallOutcome.NoFiles, false, "descarrega-o primeiro")]
    [InlineData(SamsungSystemOutcome.Current, SamsungInstallOutcome.NoDownloadMode, false, "não foi alterado")]
    [InlineData(SamsungSystemOutcome.Current, SamsungInstallOutcome.Interrupted, false, "pode não arrancar")]
    [InlineData(SamsungSystemOutcome.Current, SamsungInstallOutcome.UnverifiedPhone, false, "identidade do Samsung original")]
    [InlineData(SamsungSystemOutcome.Current, SamsungInstallOutcome.NotConfirmed, false, "ainda não respondeu")]
    [InlineData(SamsungSystemOutcome.Unknown, null, false, "não sei se há mais nova")]
    [InlineData(SamsungSystemOutcome.NotFound, null, false, "não há sistema oficial")]
    public async Task InstalarSistema_SoAUltimaDaLista(
        SamsungSystemOutcome found, SamsungInstallOutcome? outcome, bool ok, string expected)
    {
        const string latest = "A105FNXXS9CWC1/A105FNOXM9CWC1/A105FNXXS9CWC1/A105FNXXS9CWC1";
        var phone = SamsungPhone("A105FNXXS9CWB1");
        SamsungTarget? asked = null;
        var box = new AgentToolbox(phone.Execute)
        {
            LookForSystem = (_, _, _, _) => Task.FromResult(new SamsungSystemResult(found, latest)),
            InstallSystem = (target, _) =>
            {
                asked = target;
                return Task.FromResult(outcome ?? throw new Xunit.Sdk.XunitException("sem versão certa não se instala"));
            },
        };
        var result = await Run(box, "instalar_sistema", ("versao", "A105FNXXU1AAA1"));
        Assert.Equal(ok, result.Ok);
        Assert.Contains(expected, result.Text);
        Assert.Equal(outcome is null ? null : new SamsungTarget("SM-A105FN", "TPH", latest), asked);
        Assert.DoesNotContain("instalar_sistema", new AgentToolbox(phone.Execute).Names);
        Assert.NotEqual("agent.tool.instalar_sistema", L10n.T("agent.tool.instalar_sistema"));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    [InlineData("true", false)]
    public async Task InstalarSistema_SoApagaComAEscolhaClara(object? choice, bool erase)
    {
        SamsungTarget? asked = null;
        var box = new AgentToolbox(SamsungPhone("A105FNXXS9CWB1").Execute)
        {
            LookForSystem = (_, _, _, _) => Task.FromResult(new SamsungSystemResult(SamsungSystemOutcome.Current,
                "A105FNXXS9CWB1/A105FNOXM9CWB1/A105FNXXS9CWB1/A105FNXXS9CWB1")),
            InstallSystem = (target, _) =>
            {
                asked = target;
                return Task.FromResult(target!.Erase ? SamsungInstallOutcome.Erased : SamsungInstallOutcome.Installed);
            },
        };
        var args = new JsonObject();
        if (choice is bool flag) args["apagar_tudo"] = flag;
        if (choice is string text) args["apagar_tudo"] = text;
        var result = await box.RunAsync("instalar_sistema", args, default);
        Assert.True(result.Ok);
        Assert.Equal(erase, asked!.Erase);
        Assert.Contains(erase ? "Falta confirmar" : "mantém os dados", result.Text);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, null, true)]
    [InlineData(true, null, false)]
    public async Task InstalacaoAMeio_NaoTrocaDeEscolhaSemSeDarPorIsso(bool pending, bool? asked, bool continues)
    {
        var calls = 0;
        var box = new AgentToolbox(SamsungPhone("A105FNXXS9CWB1").Execute)
        {
            PhoneReady = () => false,
            InstallPending = () => true,
            PendingErase = () => pending,
            LookForSystem = (_, _, _, _) => throw new Xunit.Sdk.XunitException("o telemóvel não responde"),
            InstallSystem = (_, _) => { calls++; return Task.FromResult(SamsungInstallOutcome.Interrupted); },
        };
        var args = new JsonObject();
        if (asked is { } flag) args["apagar_tudo"] = flag;
        await box.RunAsync("instalar_sistema", args, default);
        Assert.Equal(continues ? 1 : 0, calls);
    }

    [Fact]
    public async Task InstalacaoParadaAMeio_ContinuaSemLerOTelemovel_ENaoDizQueNadaMudou()
    {
        var phone = SamsungPhone("A105FNXXS9CWB1");
        var asked = 0;
        var box = new AgentToolbox(phone.Execute)
        {
            PhoneReady = () => false,
            InstallPending = () => true,
            LookForSystem = (_, _, _, _) => throw new Xunit.Sdk.XunitException("o telemóvel não responde"),
            InstallSystem = (target, _) =>
            {
                Assert.Null(target);
                asked++;
                return Task.FromResult(SamsungInstallOutcome.NoDownloadMode);
            },
        };
        Assert.Contains("instalar_sistema", box.Names);
        var result = await Run(box, "instalar_sistema");
        Assert.Equal(1, asked);
        Assert.DoesNotContain("não foi alterado", result.Text);
        Assert.Empty(phone.Commands);
    }

    [Fact]
    public async Task AVersaoDoSistema_ChegaInteiraAIA_EONumeroDeSerieNao()
    {
        JsonArray? last = null;
        var box = new AgentToolbox(SamsungPhone("A105FNXXS9CWB1").Execute)
        {
            LookForSystem = (_, _, _, _) => Task.FromResult(new SamsungSystemResult(SamsungSystemOutcome.Current,
                "A105FNXXS9CWB1/A105FNOXM9CWB1/A105FNXXS9CWB1/A105FNXXS9CWB1")),
        };
        var turns = 0;
        var session = new AgentSession(box, (messages, _, _) =>
        {
            last = messages;
            return Task.FromResult(turns++ == 0 ? Use("procurar_sistema", []) : new AgentTurn(true, "ok", [], null));
        }, []);
        await session.RunAsync("o meu é R58M00TESTE1", default);
        Assert.Contains("A105FNXXS9CWB1", last!.ToJsonString());
        Assert.DoesNotContain("R58M00TESTE1", last.ToJsonString());
    }

    [Theory]
    [InlineData("JOB_INVALID", true, AgentEnd.WaitingForPerson)]
    [InlineData("JOB_TOO_LONG", true, AgentEnd.WaitingForPerson)]
    [InlineData("CONVERSATION_TOO_LONG", true, AgentEnd.ServerFailed)]
    [InlineData("JOB_INVALID", false, AgentEnd.ServerFailed)]
    public async Task PrazoAcabado_ContinuaAMesmaConversaSemRepetirAPergunta(string error, bool renews, AgentEnd expected)
    {
        List<string?> jobs = [];
        JsonArray? last = null;
        var session = new AgentSession(new AgentToolbox(new Phone().Execute), (messages, job, _) =>
        {
            jobs.Add(job);
            last = messages;
            return Task.FromResult(job == "velha" ? new AgentTurn(false, "", [], null, error)
                : new AgentTurn(true, "olá", [], jobs.Count == 1 ? "velha" : "nova"));
        }, []) { RenewsJob = renews };
        await session.RunAsync("primeira", default);
        Assert.Equal(expected, await session.RunAsync("ainda não faz? porquê?", default));
        List<string?> used = expected == AgentEnd.ServerFailed ? [null, "velha"] : [null, "velha", null];
        Assert.Equal(used, jobs);
        Assert.Equal(1, last!.Count(m => (string?)m!["text"] == "ainda não faz? porquê?"));
        Assert.Contains(last!, m => (string?)m!["text"] == "primeira");
    }

    private static Phone SamsungPhone(string build) => new()
    {
        Reply = c => Out(c.Contains("ro.product.model") ? "SM-A105FN\n" : c.Contains("sales_code") ? "TPH\n" : build),
    };

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task OPassoSemVolta_SemConfirmacao_NuncaChegaAoTelemovel(bool? confirm)
    {
        var phone = new Phone();
        var result = await Run(Install(phone, confirm), "tornar_administrador", ("pacote", "pt.oficinaos.coruja"));
        Assert.False(result.Ok);
        Assert.Empty(phone.Commands);
    }

    [Fact]
    public async Task OPassoSemVolta_Confirmado_SoContaDepoisDeVerificado()
    {
        var phone = new Phone { Reply = c => c.Contains("device_policy") ? Out(OwnerActive) : null };
        var box = Install(phone, true);
        Assert.True((await Run(box, "tornar_administrador", ("pacote", "pt.oficinaos.coruja"))).Ok);
        Assert.True(box.PastPointOfNoReturn);

        var refused = Install(new Phone(), true);
        Assert.False((await Run(refused, "tornar_administrador", ("pacote", "pt.oficinaos.coruja"))).Ok);
        Assert.False(refused.PastPointOfNoReturn);
    }

    [Fact]
    public async Task AtivacaoRecusada_NaoDesinstalaNemApagaDados()
    {
        // Administrador ativo não é dono do aparelho: não pode contar como feito.
        var phone = new Phone
        {
            Reply = c => c.Contains("device_policy") ? Out("Enabled Device Admins:\n  " + Owner + "\n")
                : c.Contains("dpm") ? Out("Not allowed: already some accounts", 1) : null,
        };
        var box = Install(phone, true);
        var result = await Run(box, "tornar_administrador", ("pacote", "pt.oficinaos.coruja"));
        Assert.False(result.Ok);
        Assert.Contains("accounts", result.Text);
        Assert.False(box.PastPointOfNoReturn);
        Assert.True(box.OwnerAttempted);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("uninstall"));
    }

    [Fact]
    public async Task TirarOBloqueio_SoDepoisDoSimDaAtivacao()
    {
        var phone = new Phone { Reply = c => c.Contains("device_policy") ? Out(OwnerActive) : null };
        var box = Install(phone, true);
        Assert.False((await Run(box, "desligar_bloqueio_ecra")).Ok);
        Assert.Empty(phone.Commands);
        await Run(box, "tornar_administrador", ("pacote", "pt.oficinaos.coruja"));
        Assert.True((await Run(box, "desligar_bloqueio_ecra")).Ok);
    }

    [Theory]
    [InlineData("({0})")]
    [InlineData("\"{0}\",")]
    [InlineData("código:{0}.")]
    [InlineData("linha\n{0}\nfim")]
    public void OCodigoDaFamilia_ReconheceSeEmQualquerSitio(string around)
    {
        const string key = "chave-de-teste-com-mais-de-vinte";
        var code = CorujaFamilySetupCode.Build("https://familia.example.com", key, "avo");
        var kept = Install(new Phone()).KeepFamilyCode(around.Replace("{0}", code));
        Assert.Contains("[código da família guardado]", kept);
        Assert.DoesNotContain(key, kept);
    }

    [Fact]
    public void OCodigoDaFamiliaPartido_TambemNaoDeixaAChaveSolta()
    {
        const string key = "chave-de-teste-com-mais-de-vinte";
        var code = CorujaFamilySetupCode.Build("https://familia.example.com", key, "avo");
        Assert.DoesNotContain(key, Install(new Phone()).KeepFamilyCode(code.Replace("&key=", "\n&key=")));
    }

    [Fact]
    public async Task ForaDasListas_NadaChegaAoTelemovel()
    {
        var phone = new Phone();
        var box = Install(phone, true);
        AgentToolResult[] results =
        [
            await Run(box, "shell", ("cmd", "rm")),
            await Run(box, "mudar_definicao", ("grupo", "global"), ("chave", "adb_enabled"), ("valor", "0")),
            await Run(box, "mudar_definicao", ("grupo", "global"), ("chave", "package_verifier_enable"), ("valor", "0")),
            await Run(box, "tornar_administrador", ("pacote", "com.mau.app")),
            await Run(box, "dar_papel", ("papel", "HOME"), ("pacote", "com.mau.app")),
            await Run(box, "dar_permissao", ("pacote", "com.mau.app"), ("permissao", "READ_CONTACTS")),
            await Run(box, "dar_permissao", ("pacote", "pt.oficinaos.coruja"), ("permissao", "WRITE_SECURE_SETTINGS")),
            await Run(box, "mudar_operacao", ("pacote", "com.mau.app"), ("operacao", "WRITE_SETTINGS"), ("modo", "allow")),
            await Run(box, "abrir_aplicacao", ("pacote", "com.mau.app")),
            await Run(box, "instalar_aplicacao", ("artefacto", "outra")),
            await Run(box, "parar_aplicacao", ("pacote", "com.a; reboot")),
            await Run(box, "mudar_nfc"),
        ];
        Assert.All(results, r => Assert.False(r.Ok));
        Assert.Empty(phone.Commands);
    }

    [Fact]
    public async Task NoDiagnostico_NaoHaFerramentasDeInstalacao()
    {
        var box = new AgentToolbox(new Phone().Execute);
        Assert.DoesNotContain("instalar_aplicacao", box.Names);
        Assert.DoesNotContain("tornar_administrador", box.Names);
        Assert.False((await Run(box, "tornar_administrador", ("pacote", "pt.oficinaos.coruja"))).Ok);
    }

    [Fact]
    public async Task Desfazer_RepoeOValorDeOrigem()
    {
        var phone = new Phone { Reply = c => c.Contains("settings get") ? Out("60\n") : c.Contains("dumpsys nfc") ? Out("State: on\n") : null };
        var box = new AgentToolbox(phone.Execute);
        foreach (var value in new[] { "185", "200" })
            await Run(box, "mudar_definicao", ("grupo", "system"), ("chave", "screen_brightness"), ("valor", value));
        await Run(box, "mudar_nfc", ("ligado", false));
        phone.Commands.Clear();

        Assert.Equal(0, await box.UndoAsync());
        Assert.Equal(["shell svc nfc enable", "shell settings put system screen_brightness 60"], phone.Commands);
        Assert.Empty(box.Changes);
    }

    [Fact]
    public async Task Desfazer_RepoeOModoQueAAplicacaoTinha()
    {
        var phone = new Phone { Reply = c => c.Contains("appops get") ? Out("POST_NOTIFICATION: ignore; time=+1h ago\n") : null };
        var box = new AgentToolbox(phone.Execute);
        await Run(box, "mudar_operacao", ("pacote", "com.exemplo.app"), ("operacao", "POST_NOTIFICATION"), ("modo", "default"));
        phone.Commands.Clear();
        await box.UndoAsync();
        Assert.EndsWith("appops set com.exemplo.app POST_NOTIFICATION ignore", Assert.Single(phone.Commands));
    }

    /// <summary>Um telemóvel com um jogo de fábrica, uma aplicação da pessoa, o telefone e o WhatsApp.</summary>
    private sealed class AppsPhone
    {
        private const string Game = "com.samsung.android.game.gamehome";
        public readonly HashSet<string> Off = [];
        public readonly HashSet<string> Gone = [];
        public bool Stuck;
        public bool NoKeyboard;
        public bool NoHomeChosen;
        public bool NoIcons;
        public bool NoRoles;
        public readonly Phone Phone = new();

        public AppsPhone() => Phone.Reply = c =>
        {
            string[] all = [.. new[] { Game, "com.exemplo.jogo", "com.exemplo.nova", "com.samsung.android.dialer", "com.whatsapp", "com.google.android.apps.maps", "com.exemplo.sms", "com.exemplo.camera", "com.exemplo.ouvido" }.Where(p => !Gone.Contains(p))];
            string List(IEnumerable<string> names) => string.Join('\n', names.Select(n => "package:" + n));
            var last = c[(c.LastIndexOf(' ') + 1)..];
            if (c.Contains("disable-user")) { if (!Stuck) Off.Add(last); return Out(""); }
            if (c.Contains("pm uninstall")) { Gone.Add(last); return Out("Success"); }
            if (c.Contains("query-activities")) return Out(NoIcons ? "" : string.Join('\n', all.Where(p => p != Game && !Off.Contains(p)).Select(p => p + "/.Main")));
            if (c.Contains("resolve-activity") && c.Contains("HOME")) return Out(NoHomeChosen
                ? "priority=0\nandroid/com.android.internal.app.ResolverActivity" : "priority=0\ncom.exemplo.nova/.Home");
            if (c.Contains("default_input_method")) return Out(NoKeyboard ? "null" : "com.exemplo.teclado/.Ime");
            if (c.Contains("voice_recognition_service")) return Out("com.exemplo.ouvido/.Service");
            if (c.Contains("dumpsys role")) return Out(NoRoles ? "" : "name=android.app.role.SMS\nholders=com.exemplo.sms");
            if (c.Contains("list packages")) return Out(List(
                c.Contains(" -d") ? Off : c.Contains(" -3") ? all.Where(p => p.StartsWith("com.exemplo", StringComparison.Ordinal) || p == "com.whatsapp") : all));
            return null;
        };
    }

    private static JsonArray Apps(params string[] packages) =>
        new(packages.Select(p => (JsonNode)new JsonObject { ["nome"] = "Nome " + p, ["pacote"] = p }).ToArray());

    private static AgentToolbox Cleaner(AppsPhone phone, bool confirm, List<AgentApp>? seen = null) => new(phone.Phone.Execute)
    {
        ConfirmApps = (apps, _) => { seen?.AddRange(apps); return Task.FromResult(confirm); },
    };

    [Fact]
    public async Task TirarAplicacoes_DizQualVaiEmCadaMomento_ENoFimCala()
    {
        List<(int Number, int Total, string Name)?> said = [];
        var box = new AgentToolbox(new AppsPhone().Phone.Execute) { ConfirmApps = (_, _) => Task.FromResult(true), Removing = said.Add };
        await Run(box, "tirar_aplicacoes", ("aplicacoes", Apps("com.samsung.android.game.gamehome", "com.exemplo.jogo")));
        Assert.Equal([(1, 2), (2, 2), null], said.Select(now => now is { } app ? (app.Number, app.Total) : ((int, int)?)null));
        Assert.All(said.SkipLast(1), now => Assert.NotEmpty(now!.Value.Name));
    }

    [Fact]
    public async Task TirarAplicacoes_DesligaAsDeFabricaEApagaSoAsDaPessoa()
    {
        var phone = new AppsPhone();
        List<AgentApp> seen = [];
        var box = Cleaner(phone, confirm: true, seen);
        var list = await Run(box, "ver_estado", ("parte", "aplicacoes_visiveis"));
        Assert.Contains("com.samsung.android.game.gamehome (de fábrica", list.Text); // sem ícone, mas a mais
        Assert.Contains("com.exemplo.jogo (instalada depois", list.Text);

        var result = await Run(box, "tirar_aplicacoes", ("aplicacoes", Apps("com.samsung.android.game.gamehome", "com.exemplo.jogo")));
        Assert.True(result.Ok, result.Text);
        Assert.Equal([false, true], seen.Select(a => a.Erases));
        Assert.Equal("com.samsung.android.game.gamehome", Assert.Single(phone.Off));
        Assert.Equal("com.exemplo.jogo", Assert.Single(phone.Gone));

        // Só o que se desligou se pode voltar a ligar.
        Assert.Equal("app/com.samsung.android.game.gamehome", Assert.Single(box.Changes).Key);
        phone.Phone.Commands.Clear();
        Assert.False((await Run(box, "repor_aplicacao", ("pacote", "com.exemplo.suspeita"))).Ok);
        Assert.Empty(phone.Phone.Commands);
        Assert.True((await Run(box, "repor_aplicacao", ("pacote", "com.samsung.android.game.gamehome"))).Ok);
        Assert.Equal("shell pm enable --user 0 com.samsung.android.game.gamehome", Assert.Single(phone.Phone.Commands));
    }

    [Theory]
    [InlineData("com.samsung.android.dialer")] // o telefone
    [InlineData("com.whatsapp")]
    [InlineData("com.exemplo.sms")]            // recebe as mensagens, de outra marca
    [InlineData("com.exemplo.camera")]
    [InlineData("com.exemplo.ouvido")]         // reconhece o que se diz
    [InlineData("com.exemplo.nova")]           // o ecrã inicial em uso
    [InlineData("com.android.systemui")]
    [InlineData("com.google.android.apps.maps")] // a Coruja abre-o em «LEVAR-ME A CASA»
    [InlineData("com.exemplo.inexistente")]
    public async Task TirarAplicacoes_OQueFazFaltaTravaAListaToda(string package)
    {
        var phone = new AppsPhone();
        List<AgentApp> seen = [];
        var result = await Run(Cleaner(phone, confirm: true, seen), "tirar_aplicacoes", ("aplicacoes", Apps("com.exemplo.jogo", package)));
        Assert.False(result.Ok);
        Assert.Empty(seen);
        Assert.Empty(phone.Gone);
        Assert.Empty(phone.Off);
    }

    // Reais e públicos, da lista embutida: uma espiã e uma de localização.
    private const string Spy = "com.ispyoo";
    private const string Tracker = "app.cybrook.trackview";

    [Theory]
    [InlineData("ver_estado", "parte", "aplicacoes", "package:com.exemplo.jogo\npackage:" + Spy + "\npackage:" + Tracker, "com.exemplo.jogo")]
    [InlineData("ver_estado", "parte", "componentes_que_falham", "  2 >>> com.android.nfc <<<\n  9 >>> " + Spy + ":remote <<<", "com.android.nfc")]
    [InlineData("ver_estado", "parte", "papeis",
        "name=android.app.role.HOME\nholders=com.exemplo.nova\nname=android.app.role.CALL_SCREENING\nholders=" + Spy, "com.exemplo.nova")]
    public async Task AsAppsDeVigilancia_NaoChegamAIa(string tool, string key, string value, string output, string stays)
    {
        var phone = new Phone { Reply = _ => Out(output) };
        var result = await Run(new AgentToolbox(phone.Execute), tool, (key, value));
        Assert.True(result.Ok, result.Text);
        Assert.Contains(stays, result.Text);
        Assert.DoesNotContain(Spy, result.Text);
        Assert.DoesNotContain(Tracker, result.Text);
    }

    [Fact]
    public async Task UmaAppApanhadaPelaAssinatura_TambemNaoChegaAIa()
    {
        const string disguised = "com.exemplo.notas";
        var phone = new Phone { Reply = _ => Out("package:com.exemplo.jogo\npackage:" + disguised) };
        var box = new AgentToolbox(phone.Execute)
            { WatchApps = () => [new(disguised, "TheTruthSpy", OficinaDiag.Devices.WatchAppKind.Spyware, BySigner: true)] };
        var result = await Run(box, "ver_estado", ("parte", "aplicacoes"));
        Assert.Contains("com.exemplo.jogo", result.Text);
        Assert.DoesNotContain(disguised, result.Text);
        Assert.False((await Run(box, "ver_aplicacao", ("pacote", disguised))).Ok);
    }

    [Fact]
    public async Task UmaLeituraSoComAppsDeVigilancia_NaoDizQueEstaVazia()
    {
        var phone = new Phone { Reply = _ => Out(Spy + "/.Servico") };
        var result = await Run(new AgentToolbox(phone.Execute), "ver_definicao",
            ("grupo", "secure"), ("chave", "enabled_accessibility_services"));
        Assert.False(result.Ok);
        Assert.DoesNotContain(Spy, result.Text);
    }

    [Fact]
    public async Task UmNomeCortadoAMeio_NaoEscapa()
    {
        // O corte cai dentro do nome da app espiã.
        var filler = string.Join('\n', Enumerable.Repeat("package:com.exemplo.aaaaaaaaaaa", 150));
        var output = filler + "\n" + new string('x', 6000 - filler.Length - 10) + "\n" + Spy;
        Assert.InRange(6000 - output.IndexOf(Spy, StringComparison.Ordinal), 1, Spy.Length - 1);
        var result = await Run(new AgentToolbox(new Phone { Reply = _ => Out(output) }.Execute), "ver_estado", ("parte", "aplicacoes"));
        Assert.DoesNotContain(Spy[..8], result.Text);
    }

    [Theory]
    [InlineData(Spy)]
    [InlineData(Tracker)]
    public async Task AIa_NaoMexeNumaAppDeVigilancia(string package)
    {
        var phone = new AppsPhone();
        List<AgentApp> seen = [];
        var box = Cleaner(phone, confirm: true, seen);
        foreach (var result in new[]
        {
            await Run(box, "tirar_aplicacoes", ("aplicacoes", Apps("com.exemplo.jogo", package))),
            await Run(box, "ver_aplicacao", ("pacote", package)),
            await Run(box, "parar_aplicacao", ("pacote", package)),
        })
        {
            Assert.False(result.Ok);
            Assert.Contains("Verificar espionagem", result.Text);
        }
        Assert.Empty(seen);
        // Nem se pergunta ao telemóvel: a resposta é igual quer ela lá esteja quer não.
        Assert.Empty(phone.Phone.Commands);
    }

    [Fact]
    public async Task TirarAplicacoes_SemSimOuSemLeitura_NadaMuda()
    {
        var refused = new AppsPhone();
        Assert.False((await Run(Cleaner(refused, confirm: false), "tirar_aplicacoes", ("aplicacoes", Apps("com.exemplo.jogo")))).Ok);
        Assert.Empty(refused.Gone.Concat(refused.Off));
        foreach (var unread in new AppsPhone[] { new() { NoKeyboard = true }, new() { NoHomeChosen = true }, new() { NoIcons = true }, new() { NoRoles = true } })
        {
            Assert.False((await Run(Cleaner(unread, confirm: true), "tirar_aplicacoes", ("aplicacoes", Apps("com.exemplo.jogo")))).Ok);
            Assert.Empty(unread.Gone.Concat(unread.Off));
        }
        var forged = new JsonArray(new JsonObject { ["nome"] = "Jogo\nOutra", ["pacote"] = "com.exemplo.jogo" });
        Assert.False((await Run(Cleaner(refused, confirm: true), "tirar_aplicacoes", ("aplicacoes", forged))).Ok);
        Assert.Empty(refused.Gone);
        Assert.DoesNotContain("tirar_aplicacoes", new AgentToolbox(new Phone().Execute).Names);
    }

    [Fact]
    public async Task TirarAplicacoes_OProgramaCorrigeONomeQueSabe()
    {
        List<AgentApp> seen = [];
        await Run(Cleaner(new AppsPhone(), confirm: false, seen), "tirar_aplicacoes",
            ("aplicacoes", Apps("com.samsung.android.game.gamehome", "com.exemplo.jogo")));
        Assert.Equal(["Game Launcher", "Nome com.exemplo.jogo"], seen.Select(a => a.Name));
        Assert.Equal("Google Drive", AppNames.Of("com.google.android.apps.docs"));
    }

    [Theory]
    [InlineData("""["Sim","Não"]""", 2)]
    [InlineData("""[" Já está "]""", 1)]
    [InlineData("[]", 0)]
    [InlineData("null", 0)]
    [InlineData("""["a","b","c","d"]""", 0)]
    [InlineData("""["Sim",""]""", 0)]
    [InlineData("""["Sim",5]""", 0)]
    [InlineData("""["Sim","uma resposta que nunca caberia dentro de um botão"]""", 0)]
    public async Task PedirAPessoa_CadaRespostaCertaEUmBotao(string answers, int buttons)
    {
        IReadOnlyList<string>? shown = null;
        var box = new AgentToolbox(new Phone().Execute)
        {
            AskPerson = (_, options, _) => { shown = options; return Task.FromResult("sim"); },
        };
        var args = new JsonObject { ["instrucao"] = "Vês a Coruja?", ["respostas"] = JsonNode.Parse(answers) };
        Assert.True((await box.RunAsync("pedir_a_pessoa", args, default)).Ok);
        Assert.Equal(buttons, shown!.Count);
        Assert.All(shown, text => Assert.Equal(text.Trim(), text));
    }

    [Fact]
    public async Task TirarAplicacoes_SeUmaFicar_NaoDizQueEstaFeito()
    {
        var result = await Run(Cleaner(new AppsPhone { Stuck = true }, confirm: true), "tirar_aplicacoes",
            ("aplicacoes", Apps("com.samsung.android.game.gamehome")));
        Assert.False(result.Ok);
        Assert.Contains("ficaram", result.Text);
    }

    [Fact]
    public async Task Voz_DizQueFaltaEmVezDeAdivinhar()
    {
        var phone = new Phone
        {
            Reply = c => c.Contains("AbueloVoice")
                ? Out("--------- beginning of main\n12-26 03:38:54.038  100  100 W AbueloVoice: Offline voice unavailable for the selected language\n")
                : c.Contains("tts_default_synth") ? Out("com.google.android.tts\n") : null,
        };
        var read = await Run(Install(phone), "ver_estado", ("parte", "voz"));
        Assert.Contains("tts_default_synth=com.google.android.tts", read.Text);
        Assert.Contains("não encontrou voz instalada em 12-26 03:38:54", read.Text);

        Assert.True((await Run(Install(phone), "mudar_definicao", ("grupo", "secure"), ("chave", "tts_default_locale"),
            ("valor", "com.google.android.tts:pt_PT"))).Ok);
        // Esta não existe no Android: mudá-la parecia resultar e não mudava nada.
        Assert.False((await Run(Install(phone), "mudar_definicao", ("grupo", "secure"), ("chave", "tts_default_engine"),
            ("valor", "com.google.android.tts"))).Ok);

        var missing = new Phone { Reply = _ => Out("Error: Activity not started, unable to resolve Intent") };
        Assert.False((await Run(Install(missing), "abrir_voz")).Ok);
    }

    [Fact]
    public async Task Localizacao_SoSeLigaESoAoInstalar()
    {
        (string, JsonNode)[] Mode(string value) => [("grupo", "secure"), ("chave", "location_mode"), ("valor", value)];
        var phone = new Phone { Reply = _ => Out("0\n") };
        var install = Install(phone);
        Assert.True((await Run(install, "mudar_definicao", Mode("3"))).Ok);
        Assert.Single(install.Changes);
        Assert.False((await Run(install, "mudar_definicao", Mode("0"))).Ok);
        Assert.False((await Run(new AgentToolbox(phone.Execute), "mudar_definicao", Mode("3"))).Ok);
    }

    [Fact]
    public async Task EspacoLivre_ChegaLegivelENaoTapadoComoTelefone()
    {
        var phone = new Phone { Reply = _ => Out("Filesystem 1K-blocks Used Available Use% Mounted on\n/dev/block/dm-4 25605120 9218720 16386400 39% /data") };
        Assert.Equal("espaço livre: 16002 MB", (await Run(Install(phone), "ver_estado", ("parte", "armazenamento"))).Text);
    }

    [Fact]
    public void AConversaGuardada_NaoLevaTelefonesNemCodigos() => Assert.Equal(
        "a Ana é (tel) e o código é (cod), Android 11",
        AgentToolbox.HidePrivate("a Ana é 900 000 001 e o código é OD-AB12-CD34, Android 11", "(tel)", "(cod)"));

    [Fact]
    public void AConversaGuardada_NaoLevaAChaveDaFamilia() => Assert.DoesNotContain(
        "segredo", AgentToolbox.HidePrivate("é este coruja-family://setup?v=1&key=segredo", "(tel)", "(cod)"));

    [Fact]
    public async Task NfcQueNaoSeConsegueLer_NaoSeMuda()
    {
        var phone = new Phone();
        var box = new AgentToolbox(phone.Execute);
        Assert.False((await Run(box, "mudar_nfc", ("ligado", false))).Ok);
        Assert.Empty(box.Changes);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("svc nfc"));
    }

    [Theory]
    [InlineData("mState=off\n")]
    [InlineData("State: off\nScreen State: OFF_UNLOCKED\n")] // A10 real
    public async Task NfcJaComoSePediu_NaoContaComoMudanca(string dump)
    {
        var phone = new Phone { Reply = c => c.Contains("dumpsys nfc") ? Out(dump) : null };
        var box = new AgentToolbox(phone.Execute);
        Assert.True((await Run(box, "mudar_nfc", ("ligado", false))).Ok);
        Assert.Empty(box.Changes);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("svc nfc"));
    }

    private static JsonObject Contact(string name, string relation, string mark) =>
        new() { ["nome"] = name, ["parentesco"] = relation, ["numero"] = mark };

    private static AgentToolbox WithContacts(Phone phone, bool confirm, List<AgentContact>? seen = null) => new(phone.Execute)
    {
        ConfirmContacts = (contacts, _, _) => { seen?.AddRange(contacts); return Task.FromResult(confirm); },
    };

    [Fact]
    public async Task Contactos_AIaSoVeMarcasEOProgramaPoeOsNumeros()
    {
        var phone = new Phone { Reply = c => c.Contains("SET_LOCAL_CONFIG") ? Out("Broadcast completed: result=1, data=\"applied: 2 contacts, -1 reminders, 0 album photos\"") : null };
        List<AgentContact> seen = [];
        var box = WithContacts(phone, confirm: true, seen);

        var text = box.KeepPrivate("a filha Ana é 900 000 001 e o Zé d'Ávila +351 900000002, e outra vez 900000001");
        Assert.Equal("a filha Ana é [número 1] e o Zé d'Ávila [número 2], e outra vez [número 1]", text);

        var result = await Run(box, "por_contactos", ("contactos", new JsonArray(
            Contact("Ana", "Filha", "[número 1]"), Contact("Zé d'Ávila \"x\"; reboot", "", "[número 2]"))), ("urgencia", "[número 2]"));

        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain("90000000", result.Text);
        Assert.Equal(["900000001", "+351900000002"], seen.Select(c => c.Phone));
        var line = Assert.Single(phone.Commands);
        var quoted = line[(line.IndexOf("--es json ", StringComparison.Ordinal) + 10)..];
        // Só as plicas de fora: um nome não consegue sair para a shell.
        Assert.Equal(2, quoted.Count(c => c == '\''));
        var config = JsonNode.Parse(quoted.Trim('\''))!;
        Assert.Equal("Zé d'Ávila \"x\"; reboot", (string?)config["contacts"]![1]!["name"]);
        Assert.Equal((string?)config["contacts"]![1]!["id"], (string?)config["elder"]!["urgent_contact_id"]);
        Assert.True((bool)config["elder"]!["show_sos_tile"]!);
    }

    [Fact]
    public async Task Contactos_SoRecebeALocalizacaoQuemAPessoaDisse()
    {
        var phone = new Phone { Reply = _ => Out("result=1, data=\"applied: 2 contacts, -1 reminders, 0 album photos\"") };
        List<AgentContact> seen = [];
        var box = WithContacts(phone, confirm: true, seen);
        box.KeepPrivate("900000001 e 900000002");
        var ana = Contact("Ana", "", "[número 1]");
        ana["recebe_localizacao"] = true;
        var all = new JsonArray(ana, Contact("Rui", "", "[número 2]"));
        var result = await Run(box, "por_contactos", ("contactos", all.DeepClone()), ("urgencia", "desligada"));
        Assert.Equal([true, false], seen.Select(c => c.GetsLocation));
        Assert.Contains("\"location_allowed\":true", Assert.Single(phone.Commands));
        Assert.DoesNotContain("não tem a quem avisar", result.Text);

        ana["recebe_localizacao"] = false;
        result = await Run(box, "por_contactos", ("contactos", all), ("urgencia", "desligada"));
        Assert.Contains("não tem a quem avisar", result.Text);
    }

    [Fact]
    public async Task Morada_VaiParaACoruja_ENuncaParaAIa()
    {
        const string address = "Rua d'Exemplo 1, Lisboa";
        AgentHome? home = new(address, 38.7, -9.1);
        // O comando repete o que recebeu, como faz o Android.
        var phone = new Phone { Reply = c => c.Contains("dumpsys package") ? Out("versionCode=13 minSdk=28") : Out(c + "\nresult=1, data=\"applied: -1 contacts, -1 reminders, 0 album photos\"") };
        var box = new AgentToolbox(phone.Execute) { AskHome = _ => Task.FromResult<AgentHome?>(home) };
        var result = await Run(box, "por_morada");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain("Exemplo", result.Text);
        var line = Assert.Single(phone.Commands, c => c.Contains("SET_LOCAL_CONFIG"));
        var config = JsonNode.Parse(line[(line.IndexOf("--es json ", StringComparison.Ordinal) + 10)..].Trim('\''))!["home"]!;
        Assert.Equal((address, 38.7, -9.1), ((string?)config["address"], (double)config["lat"]!, (double)config["lon"]!));

        phone.Commands.Clear();
        home = null;
        Assert.False((await Run(box, "por_morada")).Ok);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("SET_LOCAL_CONFIG"));
        Assert.DoesNotContain("por_morada", new AgentToolbox(phone.Execute).Names);
    }

    [Fact]
    public async Task Morada_SemAConfirmacaoDaCoruja_NaoContaComoFeita_NemMostraAMorada()
    {
        var box = new AgentToolbox(new Phone { Reply = c => c.Contains("dumpsys package") ? Out("versionCode=13 minSdk=28") : Out(c + "\nresult=0") }.Execute)
        {
            AskHome = _ => Task.FromResult<AgentHome?>(new AgentHome("Rua de Exemplo 1, Lisboa", 38.7, -9.1)),
        };
        var result = await Run(box, "por_morada");
        Assert.False(result.Ok);
        Assert.DoesNotContain("Exemplo", result.Text);
    }

    [Theory]
    [InlineData(true, true, true)]    // a limpeza tinha-o desligado: volta a ligar-se
    [InlineData(true, false, false)]  // o telemóvel não o deixou ligar
    [InlineData(false, true, false)]  // não está instalado
    public async Task Morada_DeixaOMapsLigado_OuDizQueOCaminhoNaoAbre(bool installed, bool enables, bool ready)
    {
        const string maps = "com.google.android.apps.maps";
        var off = installed;
        var phone = new Phone();
        phone.Reply = c =>
        {
            if (c.Contains("dumpsys package")) return Out("versionCode=13 minSdk=28");
            if (c.Contains("list packages")) return Out((c.Contains(" -d") ? off : installed) ? "package:" + maps : "package:com.exemplo.app");
            if (c.Contains("pm enable")) { if (enables) off = false; return Out(""); }
            return Out("data=\"applied: -1 contacts\"");
        };
        var box = new AgentToolbox(phone.Execute) { AskHome = _ => Task.FromResult<AgentHome?>(new AgentHome("Rua de Exemplo 1, Lisboa", 38.7, -9.1)) };
        var result = await Run(box, "por_morada");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(!ready, result.Text.Contains("não abre o caminho"));
        Assert.Equal(installed ? 1 : 0, phone.Commands.Count(c => c.EndsWith("pm enable --user 0 " + maps, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Morada_LevaOMapaPeloCabo_ELimpaOTelemovel()
    {
        var phone = new Phone { Reply = c => c.Contains("dumpsys package") ? Out("versionCode=14 minSdk=28")
            : c.Contains("--es dir") ? Out("result=1, data=\"applied: -1 contacts, -1 reminders, 0 album photos, 1 maps\"")
            : c.Contains("SET_LOCAL_CONFIG") ? Out("data=\"applied: -1 contacts\"") : Out("") };
        var box = MapBox(phone, () => { });
        var result = await Run(box, "por_morada");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain("Exemplo", result.Text);
        Assert.Contains(phone.Commands, c => c.StartsWith("push ", StringComparison.Ordinal) && c.EndsWith("/W10_N35.rd5", StringComparison.Ordinal));
        Assert.Contains("rm -rf", phone.Commands[^1]);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("list packages")); // já não precisa do Google Maps
    }

    [Fact]
    public async Task Morada_SemOMapaConfirmado_DizO_ENaoVoltaAPerguntarAMorada()
    {
        var asked = 0;
        var copied = false;
        var phone = new Phone { Reply = c => c.Contains("dumpsys package") ? Out("versionCode=14 minSdk=28")
            : c.Contains("--es dir") ? Out(copied ? "data=\"applied: x, 1 maps\"" : "result=0, data=\"rejected: no space for the map\"")
            : c.Contains("SET_LOCAL_CONFIG") ? Out("data=\"applied: -1 contacts\"") : Out("") };
        var box = MapBox(phone, () => asked++);
        var first = await Run(box, "por_morada");
        Assert.False(first.Ok);
        Assert.Contains("a morada ficou posta", first.Text);
        Assert.Contains("rm -rf", phone.Commands[^1]);
        copied = true;
        var second = await Run(box, "por_morada");
        Assert.True(second.Ok, second.Text);
        Assert.Contains("já tinha dado", second.Text);
        Assert.Equal(1, asked);
        await Run(box, "por_morada");
        Assert.Equal(2, asked);
    }

    private static AgentToolbox MapBox(Phone phone, Action asked) => new(phone.Execute)
    {
        AskHome = _ => { asked(); return Task.FromResult<AgentHome?>(new AgentHome("Rua de Exemplo 1, Lisboa", 38.7, -9.1)); },
        GetMaps = (_, _) => Task.FromResult<IReadOnlyList<OficinaDiag.Install.WalkMap>>(
            [new("W10_N35.rd5", Path.Combine(Path.GetTempPath(), "W10_N35.rd5"), new string('a', 64))]),
    };

    [Theory]
    [InlineData("versionCode=8 minSdk=28")] // 3.4.1: responde «applied» e deita a morada fora
    [InlineData("")]
    public async Task Morada_ComUmaCorujaQueNaoAGuarda_NemSePergunta(string installed)
    {
        var asked = false;
        var phone = new Phone { Reply = c => Out(c.Contains("dumpsys package") ? installed : "data=\"applied: -1 contacts\"") };
        var box = new AgentToolbox(phone.Execute) { AskHome = _ => { asked = true; return Task.FromResult<AgentHome?>(null); } };
        Assert.False((await Run(box, "por_morada")).Ok);
        Assert.False(asked);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("SET_LOCAL_CONFIG"));
    }

    [Theory]
    [InlineData("38.71234, -9.14321", true)]
    [InlineData(" (38.71234,-9.14321) ", true)]
    [InlineData("@38.71234,-9.14321,17z", true)]
    [InlineData("https://www.google.com/maps/place/Rua+de+Exemplo+1/@38.7,-9.1,17z/data=!3m1!4b1!4m6!3m5!1s0x0:0x0!8m2!3d38.71234!4d-9.14321!16s", true)]
    [InlineData("https://www.google.pt/maps/place/Rua+de+Exemplo+1/@38.71234,-9.14321,17z", true)]
    [InlineData("https://www.google.com/maps/search/Rua+de+Exemplo+1/@38.7,-9.1,12z", false)] // várias casas: o centro do ecrã não é nenhuma
    [InlineData("https://www.google.com/maps/place/x/@38.7,-9.1,17z/data=!8m2!3d38.71234!4d-9.14321!8m2!3d38.5!4d-9.5", false)] // dois sítios: não se adivinha
    [InlineData("https://www.exemplo.pt/maps/place/x/@38.71234,-9.14321,17z", false)]
    [InlineData("0, 0", false)]
    [InlineData("91, 10", false)]
    [InlineData("38,71234, -9,14321", false)]
    [InlineData("Rua de Exemplo 1", false)]
    [InlineData("", false)]
    public void Coordenadas_SoAsQueOMapaCopia(string pasted, bool valid)
    {
        (double, double)? expected = valid ? (38.71234, -9.14321) : null;
        Assert.Equal(expected, AgentHome.Coordinates(pasted));
    }

    [Theory]
    [InlineData("https://www.google.com/maps/place/x/@38.71234,-9.14321,17z", true)]
    [InlineData("38.71234, -9.14321", false)] // copiado por outra razão qualquer: só vale se a pessoa o colar
    [InlineData("a minha palavra-passe", false)]
    public void SoOEnderecoDoMapaSeApanhaSozinho(string copied, bool taken) =>
        Assert.Equal(taken, AgentHome.IsMapLink(copied));

    [Fact]
    public async Task Contactos_SemSimOuSemNumero_NadaChegaAoTelemovel()
    {
        var phone = new Phone();
        var box = WithContacts(phone, confirm: false);
        box.KeepPrivate("900000001");
        Assert.False((await Run(box, "por_contactos", ("contactos", new JsonArray(Contact("Ana", "", "[número 1]"))), ("urgencia", "desligada"))).Ok);
        Assert.False((await Run(WithContacts(phone, true), "por_contactos", ("contactos", new JsonArray(Contact("Ana", "", "[número 1]"))), ("urgencia", "desligada"))).Ok);
        Assert.Empty(phone.Commands);
    }

    [Theory]
    [InlineData("912\u00a0345\u00a0678", "[número 1]")]
    [InlineData("912 345\u2013678", "[número 1]")]
    [InlineData("+351 (912) 345 678", "[número 1]")]
    [InlineData("351 912 345 678", "[número 1]")]
    [InlineData("06 12 34 56 78", "[número 1]")]
    [InlineData("22345678", "[número 1]")]
    [InlineData("1 900 000 001", "1 [número 1]")]
    [InlineData("900000001 112", "[número 1] 112")]
    [InlineData("900 000 001 900 000 002", "[número 1] [número 2]")]
    [InlineData("+351 900 000 001 900 000 002", "[número 1] [número 2]")]
    [InlineData("a Coruja 3.4.2 no Android 11, liga ao 112", "a Coruja 3.4.2 no Android 11, liga ao 112")]
    public void OsNumeros_FicamNoPrograma(string written, string seen) =>
        Assert.Equal(seen, WithContacts(new Phone(), true).KeepPrivate(written));

    [Fact]
    public async Task Contactos_SemDizerQuemAUrgenciaChama_NadaMuda()
    {
        var phone = new Phone();
        var box = WithContacts(phone, confirm: true);
        box.KeepPrivate("900000001");
        Assert.False((await Run(box, "por_contactos", ("contactos", new JsonArray(Contact("Ana", "", "[número 1]"))), ("urgencia", ""))).Ok);
        Assert.Empty(phone.Commands);
    }

    [Fact]
    public async Task Contactos_SemRespostaDaCoruja_NaoContaComoFeito()
    {
        var box = WithContacts(new Phone { Reply = _ => Out("Broadcast completed: result=0") }, confirm: true);
        box.KeepPrivate("900000001");
        Assert.False((await Run(box, "por_contactos", ("contactos", new JsonArray(Contact("Ana", "", "[número 1]"))), ("urgencia", "desligada"))).Ok);
    }

    [Fact]
    public async Task SemLerOValorAnterior_NaoMuda()
    {
        var phone = new Phone { Reply = _ => Out("", 1) };
        var result = await Run(new AgentToolbox(phone.Execute), "mudar_definicao",
            ("grupo", "system"), ("chave", "screen_brightness"), ("valor", "185"));
        Assert.False(result.Ok);
        Assert.DoesNotContain(phone.Commands, c => c.Contains("settings put"));
    }

    [Fact]
    public async Task ContasIlegiveis_NuncaContamComoNenhuma()
    {
        var phone = new Phone { Reply = _ => Out("Account {name=ana@example.com, type=com.google}") };
        var result = await Run(new AgentToolbox(phone.Execute), "ver_estado", ("parte", "contas"));
        Assert.False(result.Ok);
        Assert.DoesNotContain("ana@", result.Text);
    }

    private static AgentTurn Say(string text) => new(true, text, [], "senha");
    private static AgentTurn Use(string name, JsonObject? args = null) =>
        new(true, "", [new AgentCall("c" + name, name, args ?? [])], "senha");

    [Fact]
    public async Task OCiclo_VeOResultadoEContinuaAteConcluir()
    {
        var turns = new Queue<AgentTurn>(
        [
            Say("Vou ver.") with { Calls = [new("c1", "ver_estado", new JsonObject { ["parte"] = "bateria" })] },
            Use("concluir", new JsonObject { ["resultado"] = "resolvido", ["resumo"] = "Está pronto.", ["falta"] = "" }),
        ]);
        var sent = new List<(JsonArray Messages, string? Job)>();
        var said = new List<string>();
        var phone = new Phone { Reply = _ => Out("level: 80 serial R58M123CE5M") };
        var session = new AgentSession(new AgentToolbox(phone.Execute), (m, job, _) =>
        {
            sent.Add((m, job));
            return Task.FromResult(turns.Dequeue());
        }, ["R58M123CE5M"]);
        session.Said += said.Add;
        var worked = new List<string>();
        session.Worked += (name, ok, _) => worked.Add($"{name} {ok}");

        Assert.Equal(AgentEnd.Finished, await session.RunAsync("está lento", default));
        Assert.Equal(["ver_estado True"], worked);
        Assert.Equal(2, session.Rounds);
        Assert.Equal("resolvido", session.Outcome);
        Assert.Equal(["Vou ver.", "Está pronto."], said);
        Assert.Null(sent[0].Job);
        Assert.Equal("senha", sent[1].Job);
        var tool = sent[1].Messages[^1]!;
        Assert.Equal("c1", (string?)tool["callId"]);
        Assert.Contains("level: 80", (string?)tool["text"]);
        Assert.DoesNotContain("R58M123CE5M", sent[1].Messages.ToJsonString());
    }

    [Fact]
    public async Task ServidorOcupado_RepeteEDepoisDiz()
    {
        var (count, warned) = (0, 0);
        var session = new AgentSession(new AgentToolbox(new Phone().Execute),
            (_, _, _) => { count++; return Task.FromResult(new AgentTurn(false, "", [], null, "AI_BUSY")); }, [])
        { RetryDelay = (_, _) => Task.CompletedTask };
        session.Retrying += _ => warned++;
        Assert.Equal(AgentEnd.ServerFailed, await session.RunAsync("olá", default));
        Assert.Equal((AgentSession.MaxAttempts, AgentSession.MaxAttempts - 1), (count, warned));
        Assert.Equal("AI_BUSY", session.LastError);
    }

    [Fact]
    public async Task UmCicloSemFim_Para()
    {
        var session = new AgentSession(new AgentToolbox(new Phone().Execute),
            (_, _, _) => Task.FromResult(Use("ver_estado", new JsonObject { ["parte"] = "bateria" })), []);
        Assert.Equal(AgentEnd.TooLong, await session.RunAsync("olá", default));
    }

    [Fact]
    public async Task PararAMeio_DeixaTodasAsFerramentasComResposta()
    {
        using var stop = new CancellationTokenSource();
        JsonArray? last = null;
        var first = true;
        var box = new AgentToolbox(new Phone().Execute)
        {
            Wait = (_, _) => { stop.Cancel(); throw new OperationCanceledException(); },
        };
        var session = new AgentSession(box, (m, _, _) =>
        {
            last = m;
            if (!first) return Task.FromResult(Say("ok"));
            first = false;
            return Task.FromResult(new AgentTurn(true, "",
            [
                new("a", "esperar", new JsonObject { ["segundos"] = 5 }),
                new("b", "ver_estado", new JsonObject { ["parte"] = "bateria" }),
            ], "senha"));
        }, []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RunAsync("olá", stop.Token));
        await session.RunAsync("continua", default);
        Assert.Equal(["a", "b"], last!.Where(m => (string?)m!["role"] == "tool").Select(m => (string?)m!["callId"]));
    }

    [Fact]
    public async Task OCodigoDaFamilia_NuncaChegaAIa()
    {
        const string key = "chave-de-teste-com-mais-de-vinte";
        var code = CorujaFamilySetupCode.Build("https://familia.example.com", key, "avo");
        var phone = new Phone { Reply = c => c.StartsWith("logcat -d", StringComparison.Ordinal) ? Out("cloud config saved") : null };
        var box = Install(phone, true);
        Assert.False((await Run(box, "ligar_familia")).Ok);

        var sent = "";
        var session = new AgentSession(box, (m, _, _) => { sent = m.ToJsonString(); return Task.FromResult(Say("ok")); }, []);
        await session.RunAsync("é este: " + code, default);
        Assert.DoesNotContain(key, sent);
        Assert.True((await Run(box, "ligar_familia")).Ok);
        Assert.Contains(phone.Commands, c => c.Contains(key));
    }

    [Theory]
    [InlineData("instala a Coruja", true)]
    [InlineData("Põe-me a coruja neste telemóvel", true)]
    [InlineData("install Coruja", true)]
    [InlineData("instalar la Coruja", true)]
    [InlineData("installe Coruja", true)]
    [InlineData("Instala a Coruja no meu telemóvel", true)]
    [InlineData("podes pôr a coruja no telemóvel?", true)]
    [InlineData("não instales a coruja", false)]
    [InlineData("no instales la Coruja", false)]
    [InlineData("no quiero instalar Coruja", false)]
    [InlineData("por que falha a Coruja?", false)]
    [InlineData("don't install Coruja", false)]
    [InlineData("tira a coruja", false)]
    [InlineData("põe a morada de casa na Coruja", false)]
    [InlineData("configura os contactos da Coruja", false)]
    [InlineData("mete fotografias na Coruja", false)]
    [InlineData("prepara o telemóvel para a Coruja", true)]
    [InlineData("put the home address in Coruja", false)]
    [InlineData("pon la dirección en Coruja", false)]
    [InlineData("mets l'adresse dans Coruja", false)]
    [InlineData("instala a Coruja com os contactos e a morada", true)]
    [InlineData("o que é a Coruja?", false)]
    [InlineData("o telemóvel está lento", false)]
    public void ReconheceOPedidoDeInstalar(string text, bool expected) =>
        Assert.Equal(expected, AgentIntent.IsCorujaInstall(text));

    [Theory]
    [InlineData("atualiza a coruja", true)]
    [InlineData("Actualiza la Coruja", true)]
    [InlineData("update Coruja please", true)]
    [InlineData("mets à jour Coruja", true)]
    [InlineData("instala a atualização da Coruja", true)]
    [InlineData("não atualizes a coruja", false)]
    [InlineData("no actualices la Coruja", false)]
    [InlineData("instala a Coruja", false)]
    [InlineData("atualiza o telemóvel", false)]
    public void ReconheceOPedidoDeAtualizar(string text, bool expected) =>
        Assert.Equal(expected, AgentIntent.IsCorujaUpdate(text));

    [Theory]
    [InlineData("atualiza a coruja", true)]
    [InlineData("Olá, podes atualizar a Coruja?", true)]
    [InlineData("por favor instala a atualização da Coruja", true)]
    [InlineData("mets à jour Coruja", true)]
    [InlineData("Atualizar a Coruja", true)]
    [InlineData("Actualizar Coruja", true)]
    [InlineData("Mettre à jour Coruja", true)]
    [InlineData("Peux-tu mettre à jour Coruja ?", true)]
    [InlineData("S'il vous plaît, pouvez-vous mettre à jour Coruja ?", true)]
    [InlineData("Há uma nova versão da Coruja?", false)]
    [InlineData("como se atualiza a Coruja?", false)]
    [InlineData("quero saber se devo atualizar a Coruja", false)]
    [InlineData("a atualização da Coruja estragou o som", false)]
    public void SoUmaOrdemInstalaSemPerguntar(string text, bool expected) =>
        Assert.Equal(expected, AgentIntent.IsOrder(text));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NumaConversa_APrimeiraMudancaPedeOSim_UmaSoVez(bool yes)
    {
        var phone = new Phone();
        var asked = 0;
        var box = new AgentToolbox(phone.Execute) { ConfirmChanges = _ => { asked++; return Task.FromResult(yes); } };
        await Run(box, "ver_estado", ("parte", "bateria"));
        Assert.Equal(0, asked);
        phone.Commands.Clear();

        Assert.Equal(yes, (await Run(box, "parar_aplicacao", ("pacote", "com.exemplo.jogo"))).Ok);
        Assert.Equal(yes ? 1 : 0, phone.Commands.Count);
        await Run(box, "parar_aplicacao", ("pacote", "com.exemplo.jogo"));
        // Depois do sim não volta a perguntar; depois do não, cada tentativa pede outra vez.
        Assert.Equal(yes ? 1 : 2, asked);
    }

    [Fact]
    public async Task SemTelemovelPronto_SoHaAsMedicoesGuardadas()
    {
        var phone = new Phone();
        var ready = false;
        var box = new AgentToolbox(phone.Execute)
        {
            PhoneReady = () => ready, Diagnosis = () => "battery.level: info; 82%",
            AskPerson = (_, _, _) => Task.FromResult("sim"),
        };
        Assert.Equal(["ver_estado", "concluir", "pedir_a_pessoa"], box.Names);
        Assert.False((await Run(box, "parar_aplicacao", ("pacote", "com.exemplo.jogo"))).Ok);
        Assert.False((await Run(box, "ver_estado", ("parte", "bateria"))).Ok);
        Assert.Contains("82%", (await Run(box, "ver_estado", ("parte", "diagnostico"))).Text);
        Assert.Empty(phone.Commands);
        ready = true;
        Assert.Contains("parar_aplicacao", box.Names);
    }

    [Fact]
    public async Task NumIphone_LeEmDiretoEnaoMandaMexerNoCaboSemRazao()
    {
        var phone = new Phone();
        string? live = "nível: 24%";
        var box = new AgentToolbox(phone.Execute)
        {
            PhoneReady = () => false, Diagnosis = () => "battery.level: info; 82%",
            ReadIphone = (part, _) => Task.FromResult(live is null ? null : part + ": " + live),
        };
        Assert.Equal(["ver_estado", "esperar", "concluir"], box.Names);
        Assert.Equal("bateria: nível: 24%", (await Run(box, "ver_estado", ("parte", "bateria"))).Text);
        Assert.Contains("82%", (await Run(box, "ver_estado", ("parte", "diagnostico"))).Text);
        Assert.Contains("mexer no cabo ou desbloquear não muda isto", (await Run(box, "ver_estado", ("parte", "memoria"))).Text);
        Assert.False((await Run(box, "parar_aplicacao", ("pacote", "com.exemplo.jogo"))).Ok);
        live = null;
        var silent = await Run(box, "ver_estado", ("parte", "falhas"));
        Assert.False(silent.Ok);
        Assert.Contains("ligado por cabo e desbloqueado", silent.Text);
        Assert.Empty(phone.Commands);
    }

    [Fact]
    public async Task RelatarProblema_SoExisteComOSimDaPessoa_ENaoLevaONomeDosContactos()
    {
        Assert.DoesNotContain("relatar_problema", Install(new Phone(), true).Names);

        List<(string Failed, string Text)> told = [];
        var phone = new Phone { Reply = c => c.Contains("svc nfc") ? Out("erro", 1) : null };
        var box = new AgentToolbox(phone.Execute)
        {
            ReportProblem = (failed, text) => told.Add((failed, text)),
            ConfirmContacts = (_, _, _) => Task.FromResult(false),
        };
        Assert.Contains("relatar_problema", box.Names);
        Assert.False((await Run(box, "relatar_problema")).Ok);

        var mark = box.KeepPrivate("900000001");
        await Run(box, "por_contactos", ("contactos", new JsonArray(new JsonObject
        {
            ["nome"] = "Maria Teste", ["parentesco"] = "Filha", ["numero"] = mark,
        })), ("urgencia", "desligada"));
        var told1 = await Run(box, "relatar_problema",
            ("falhou", "Os contactos de maria teste não entraram"), ("tentei", "Repetir"), ("resultou", ""));
        Assert.Equal("registado", told1.Text);
        Assert.Equal("por_contactos", told[0].Failed);
        Assert.Equal("Falhou: Os contactos de [nome] não entraram\nTentou: Repetir", told[0].Text);

        for (var i = 0; i < 5; i++) await Run(box, "relatar_problema", ("falhou", "outra"));
        Assert.Equal(3, told.Count);
    }

    [Fact]
    public void CadaFerramenta_TemNomeParaAPessoa()
    {
        foreach (var name in Install(new Phone(), true).Names.Concat(Cleaner(new(), true).Names).Append("relatar_problema").Where(n => n != "concluir"))
            Assert.NotEqual("agent.tool." + name, L10n.T("agent.tool." + name));
    }

    private sealed class Server(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public string Sent = "";
        public HttpRequestMessage? Request;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }
    }

    private static CloudClient Client(HttpMessageHandler handler) =>
        new(new DiagConfig { CloudUrl = "http://127.0.0.1:1" }, new HttpMessageInvoker(handler),
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), _ => Task.CompletedTask);

    [Fact]
    public async Task OPedido_LevaSoOQueOServidorAceita()
    {
        var server = new Server(HttpStatusCode.OK,
            """{"calls":[{"id":"c1","name":"mudar_nfc","args":{"ligado":false}}],"job":"s","text":""}""");
        var turn = await Client(server).AgentTurnAsync(
            new("diagnose", null, "balcao", "pt", ["ver_estado"], ComputerId: new string('a', 32)), [], null);
        Assert.True(turn.Ok);
        Assert.Equal("mudar_nfc", turn.Calls[0].Name);
        Assert.False((bool)turn.Calls[0].Args["ligado"]!);
        var body = JsonNode.Parse(server.Sent)!.AsObject();
        Assert.Equal(["goal", "profile", "lang", "tools", "messages", "computerId"], body.Select(p => p.Key));
        Assert.Null(server.Request!.Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone, """{"error":{"code":"OFFER_ENDED"}}""", "OFFER_ENDED")]
    [InlineData(HttpStatusCode.OK, "{}", "AI_BAD_RESPONSE")]
    [InlineData(HttpStatusCode.OK, "não é json", "AI_BAD_RESPONSE")]
    public async Task RespostaMa_DaUmCodigoENaoRebenta(HttpStatusCode status, string body, string expected)
    {
        var turn = await Client(new Server(status, body)).AgentTurnAsync(
            new("diagnose", null, "balcao", "pt", ["ver_estado"]), [], null);
        Assert.False(turn.Ok);
        Assert.Equal(expected, turn.ErrorCode);
    }

    [Fact]
    public async Task PerfilMudadoNaConversa_RevalidaFerramentasSamsungMesmoSemCabo()
    {
        var technical = true;
        var ready = true;
        var pending = false;
        var calls = 0;
        var box = new AgentToolbox(new Phone().Execute)
        {
            CanManageSystem = () => technical,
            PhoneReady = () => ready,
            InstallPending = () => pending,
            LookForSystem = (_, _, _, _) => throw new Xunit.Sdk.XunitException("não devia procurar"),
            DownloadSystem = (_, _, _, _) => throw new Xunit.Sdk.XunitException("não devia descarregar"),
            InstallSystem = (_, _) => { calls++; return Task.FromResult(SamsungInstallOutcome.Installed); },
        };
        Assert.Contains("descarregar_sistema", box.Names);
        technical = false;
        Assert.DoesNotContain("descarregar_sistema", box.Names);
        Assert.False((await Run(box, "descarregar_sistema")).Ok);
        Assert.False((await Run(box, "instalar_sistema")).Ok);
        technical = true;
        Assert.Contains("descarregar_sistema", box.Names);
        ready = false;
        pending = true;
        Assert.Contains("instalar_sistema", box.Names);
        technical = false;
        Assert.DoesNotContain("instalar_sistema", box.Names);
        Assert.False((await Run(box, "instalar_sistema")).Ok);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ConversaTerminada_RevogaLocalizacaoEMantemDiagnostico()
    {
        var phone = new Phone { Reply = _ => Out("0\n") };
        var box = Install(phone);
        (string, JsonNode)[] Mode() => [("grupo", "secure"), ("chave", "location_mode"), ("valor", "3")];
        Assert.Contains("instalar_aplicacao", box.Names);
        Assert.True((await Run(box, "mudar_definicao", Mode())).Ok);
        box.EndInstallation();
        var count = phone.Commands.Count;
        Assert.Contains("instalar_aplicacao", box.Names);
        Assert.False((await Run(box, "mudar_definicao", Mode())).Ok);
        Assert.Equal(count, phone.Commands.Count);
        Assert.Contains("ver_estado", box.Names);
    }
}
