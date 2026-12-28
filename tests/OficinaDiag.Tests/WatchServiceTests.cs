using System.Text.Json.Nodes;
using OficinaDiag.Agent;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>O serviço de espionagem: o que a IA pode saber e fazer é decidido aqui, e não por ela.</summary>
public sealed class WatchServiceTests
{
    private const string Disguised = "com.exemplo.notas";

    private readonly List<string> _commands = [];
    private readonly DeviceReport _report = new()
    {
        Platform = "android",
        WatchApps = [new("com.ispyoo", "TheTruthSpy", WatchAppKind.Spyware),
            new(Disguised, "Hoverwatch", WatchAppKind.Spyware, BySigner: true),
            new("app.trackview", "TrackView", WatchAppKind.Control)],
        ScreenReaders = [],
        UnverifiedApps = [],
    };
    private string _phoneSays = "";
    private bool _connected = true;

    private AgentToolbox Service(WatchDecision decision = WatchDecision.Leave, string answer = "Não") => new((command, _, _, _) =>
    {
        _commands.Add(string.Join(' ', command.Arguments));
        return Task.FromResult(new DeviceExecResult { Started = true, Completed = true, ExitCode = 0, StandardOutput = _phoneSays });
    })
    {
        PhoneReady = () => _connected,
        WatchApps = () => _report.WatchApps,
        WatchReport = () => _report,
        AskPerson = (_, _, _) => Task.FromResult(answer),
        AskDecision = _ => Task.FromResult(decision),
        // Mesmo que alguém as ligue por engano, este serviço não as mostra à IA.
        ConfirmApps = (_, _) => Task.FromResult(true),
        ReportProblem = (_, _) => throw new Xunit.Sdk.XunitException("este serviço não faz relatos"),
    };

    private static Task<AgentToolResult> Run(AgentToolbox box, string name, params (string, JsonNode)[] args) =>
        box.RunAsync(name, new JsonObject(args.Select(a => KeyValuePair.Create(a.Item1, (JsonNode?)a.Item2))), default);

    private static void NoNames(string text)
    {
        foreach (var name in new[] { "ispyoo", "TheTruthSpy", Disguised, "Hoverwatch", "trackview" })
            Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SoHaLeiturasEPerguntas()
    {
        Assert.Equal(["concluir", "esperar", "parar_sem_dizer", "pedir_a_pessoa", "pedir_decisao", "ver_aplicacao",
            "ver_definicao", "ver_espionagem", "ver_estado"], Service().Names.Order(StringComparer.Ordinal));
        foreach (var name in new[] { "tirar_aplicacoes", "mudar_definicao", "parar_aplicacao", "relatar_problema" })
            Assert.False((await Run(Service(), name)).Ok);
        Assert.Empty(_commands);
        foreach (var name in Service().Names.Where(n => n is not ("concluir" or "parar_sem_dizer")))
            Assert.NotEqual("agent.tool." + name, L10n.T("agent.tool." + name));
    }

    [Fact]
    public void NumaConversaNormalNadaDistoExiste()
    {
        var normal = new AgentToolbox((_, _, _, _) => throw new InvalidOperationException()) { WatchApps = () => _report.WatchApps };
        Assert.DoesNotContain(normal.Names, n => n is "ver_espionagem" or "pedir_decisao" or "parar_sem_dizer");
        Assert.Equal("[app 1]", normal.ShowNames("[app 1]"));
    }

    [Fact]
    public async Task AIaRecebeMarcasENuncaOsNomes()
    {
        var read = await Run(Service(), "ver_espionagem");
        Assert.True(read.Ok);
        NoNames(read.Text);
        Assert.Contains("estado=encontrada", read.Text);
        Assert.Contains("[app 1]: espiã conhecida", read.Text);
        Assert.Contains("[app 2]: espiã conhecida; com outro nome", read.Text);
        Assert.Contains("[app 3]: localização ou controlo parental", read.Text);
        Assert.Contains("sinais: nenhum", read.Text);
    }

    [Fact]
    public async Task OsSinaisEOQueFaltouSeguem_EOVazioNaoSeConfundeComPorLer()
    {
        _report.WatchApps = [];
        Assert.Contains("estado=nada da lista", (await Run(Service(), "ver_espionagem")).Text);

        _report.ScreenReaders = null;
        _report.UnverifiedApps = ["com.outra.app"];
        _report.Set("security.audit.verifier", "warn", "desligada");
        var read = (await Run(Service(), "ver_espionagem")).Text;
        Assert.Contains("estado=incompleta", read);
        Assert.Contains("não se conseguiu ler que outras aplicações leem o ecrã", read);
        Assert.Contains("verificação de aplicações do Android está desligada", read);
        Assert.Contains("por verificar: com.outra.app", read);

        _report.WatchApps = null;
        Assert.False((await Run(Service(), "ver_espionagem")).Ok);
    }

    [Fact]
    public async Task UmaMarcaServeParaVerAApp_SemONomeVoltar()
    {
        _phoneSays = $"Package [{Disguised}] (1a2b):\n  versionName=2.1\n  {Disguised}.permission.X: granted=true\n  android.permission.READ_SMS: granted=true";
        var read = await Run(Service(), "ver_aplicacao", ("pacote", "[app 2]"));
        Assert.Contains(Disguised, Assert.Single(_commands));
        Assert.True(read.Ok);
        Assert.Contains("READ_SMS", read.Text);
        NoNames(read.Text);

        _phoneSays = "";
        Assert.Equal("[app 2] não está instalada", (await Run(Service(), "ver_aplicacao", ("pacote", "[app 2]"))).Text);
        Assert.False((await Run(Service(), "ver_aplicacao", ("pacote", "[app 9]"))).Ok);
        Assert.False((await Run(Service(), "ver_aplicacao", ("pacote", Disguised))).Ok);
    }

    [Fact]
    public async Task OsNomesVeemSeNoEcraEVoltamASerMarcas()
    {
        var box = Service(answer: "não conheço o hoverwatch nem o com.ispyoo");
        Assert.Equal("Conheces a TheTruthSpy (com.ispyoo)? E a [app 9]?", box.ShowNames("Conheces a [app 1]? E a [app 9]?"));
        Assert.Equal("é a [app 1], sim", box.KeepPrivate("é a TheTruthSpy (com.ispyoo), sim"));
        Assert.EndsWith("não conheço o [app 2] nem o [app 1]", (await Run(box, "pedir_a_pessoa", ("instrucao", "?"))).Text);
    }

    [Theory]
    [InlineData(WatchDecision.Leave, "escolheu: deixar")]
    [InlineData(WatchDecision.GetHelp, "escolheu: pedir_ajuda")]
    [InlineData(WatchDecision.Clean, "escolheu: limpar. Esta versão do programa ainda não limpa")]
    public async Task ADecisaoVemDoEcra_ENenhumaMexeNoTelemovel(WatchDecision decision, string expected)
    {
        Assert.StartsWith(expected, (await Run(Service(decision), "pedir_decisao")).Text);
        Assert.Empty(_commands);
    }

    [Fact]
    public async Task ComOCaboFora_AConversaContinuaEPodeParar()
    {
        _connected = false;
        Assert.DoesNotContain("ver_aplicacao", Service().Names);
        Assert.Contains("parar_sem_dizer", Service().Names);
        Assert.True((await Run(Service(), "ver_espionagem")).Ok);
    }

    private static AgentSession Talk(AgentToolbox tools, List<string> shown, string text, params string[] calls)
    {
        var session = new AgentSession(tools, (_, _, _) => Task.FromResult(new AgentTurn(true, text,
            calls.Select((name, i) => new AgentCall("c" + i, name, new JsonObject { ["resumo"] = text })).ToList(), "senha")), []);
        session.Said += shown.Add;
        session.Working += call => shown.Add(call.Name);
        return session;
    }

    [Fact]
    public async Task OQueSeEscreveNaConversaSaiSemOsNomes()
    {
        var sent = "";
        var session = new AgentSession(Service(), (messages, _, _) =>
        {
            sent = messages.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            return Task.FromResult(new AgentTurn(true, "certo", [], "senha"));
        }, []);
        await session.RunAsync("ela diz que o Hoverwatch e o com.ispyoo não são dela", default);
        Assert.Contains("o [app 2] e o [app 1] não são dela", sent);
        NoNames(sent);
    }

    [Theory]
    [InlineData("parar_sem_dizer")]
    [InlineData("ver_espionagem", "parar_sem_dizer")]
    [InlineData("concluir", "parar_sem_dizer")]
    public async Task ParaSemDizerNada(params string[] calls)
    {
        List<string> shown = [];
        Assert.Equal(AgentEnd.Hushed, await Talk(Service(), shown, "Parei porque chegou o marido.", calls).RunAsync("chegou alguém", default));
        Assert.Empty(shown);
        Assert.Empty(_commands);
    }

    [Fact]
    public async Task ForaDesteServico_AParagemSilenciosaNaoExiste()
    {
        List<string> shown = [];
        var normal = new AgentToolbox((_, _, _, _) => throw new InvalidOperationException());
        Assert.Equal(AgentEnd.Finished, await Talk(normal, shown, "olá", "parar_sem_dizer", "concluir").RunAsync("olá", default));
        Assert.Contains("olá", shown);
    }

    [Fact]
    public void FicaEscondidoAteEstarCompleto() => Assert.False(WatchService.Available);
}
