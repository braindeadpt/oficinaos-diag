using System.Net;
using System.Text.Json.Nodes;
using OficinaDiag.Cloud;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class ProblemReporterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oficinaos-relatos-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<ProblemReport> _sent = [];
    private OutboxDeliveryStatus _answer = OutboxDeliveryStatus.Sent;
    private bool _allowed = true;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private ProblemReporter Reporter() => new(_dir, (report, _) =>
    {
        _sent.Add(report);
        return Task.FromResult(_answer);
    }, () => _allowed);

    private static ProblemReport Report(string code = "falha", string kind = "crash", string detail = "pormenor") =>
        new(kind, "diag", code, detail, "Samsung SM-A105FN, Android 11", "0.4.0");

    private int Waiting => Directory.Exists(_dir) ? Directory.GetFiles(_dir).Length : 0;

    [Fact]
    public async Task SemOSim_NadaSeGuardaNemEnvia_MasOQueAPessoaEscreveSegue()
    {
        _allowed = false;
        var reporter = Reporter();
        Assert.False(reporter.Save(Report(), []));
        Assert.Equal(0, Waiting);
        Assert.True(reporter.Save(Report(kind: ProblemReporter.Feedback), []));
        Assert.Equal(OutboxDeliveryStatus.Sent, await reporter.FlushAsync());
        Assert.Equal(ProblemReporter.Feedback, Assert.Single(_sent).Kind);
        Assert.Equal(0, Waiting);
    }

    [Fact]
    public async Task SemInternet_FicaGuardadoESegueNoArranqueSeguinte()
    {
        _answer = OutboxDeliveryStatus.RetryLater;
        var reporter = Reporter();
        Assert.True(reporter.Save(Report("a"), []));
        Assert.True(reporter.Save(Report("b"), []));
        Assert.Equal(OutboxDeliveryStatus.RetryLater, await reporter.FlushAsync());
        Assert.Single(_sent);
        Assert.Equal(2, Waiting);

        _sent.Clear();
        _answer = OutboxDeliveryStatus.Sent;
        Assert.Equal(OutboxDeliveryStatus.Sent, await Reporter().FlushAsync());
        Assert.Equal(["a", "b"], _sent.Select(r => r.Code).Order());
        Assert.Equal(0, Waiting);
    }

    [Fact]
    public async Task MudarParaNao_ApagaOQueEstavaAEspera()
    {
        Assert.True(Reporter().Save(Report(), []));
        _allowed = false;
        Assert.Equal(OutboxDeliveryStatus.Sent, await Reporter().FlushAsync());
        Assert.Empty(_sent);
        Assert.Equal(0, Waiting);
    }

    [Fact]
    public async Task RecusadoDeVezOuEstragado_NaoTravaOsOutros()
    {
        _answer = OutboxDeliveryStatus.PermanentFailure;
        var reporter = Reporter();
        reporter.Save(Report("a"), []);
        reporter.Save(Report("b"), []);
        File.WriteAllText(Path.Combine(_dir, "0.json"), "{meio");
        Assert.Equal(OutboxDeliveryStatus.Sent, await reporter.FlushAsync());
        Assert.Equal(2, _sent.Count);
        Assert.Equal(0, Waiting);
    }

    [Fact]
    public async Task OQueAPessoaEscreveuERecusado_NaoSeDizEnviado()
    {
        _answer = OutboxDeliveryStatus.PermanentFailure;
        var reporter = Reporter();
        reporter.Save(Report(kind: ProblemReporter.Feedback), []);
        Assert.Equal(OutboxDeliveryStatus.PermanentFailure, await reporter.FlushAsync());
        Assert.Equal(0, Waiting);
    }

    [Fact]
    public void AMesmaFalha_ContaSeUmaVezPorArranque_ENaoEncheODisco()
    {
        var reporter = Reporter();
        Assert.True(reporter.Save(Report("igual", detail: "primeira"), []));
        Assert.False(reporter.Save(Report("igual", detail: "segunda"), []));
        for (var i = 0; i < 40; i++) reporter.Save(Report("falha " + (char)('a' + i % 26) + i / 26), []);
        Assert.Equal(ProblemReporter.MaxPending, Waiting);
        // Cheia de erros automáticos, a pasta ainda aceita o que a pessoa escreve.
        Assert.True(reporter.Save(Report(kind: ProblemReporter.Feedback), []));
    }

    [Fact]
    public void ORelato_NaoLevaNadaQueIdentifique_EMantemOModelo()
    {
        var clean = ProblemReporter.Clean(new("crash", "diag", "Leitura ios: erro 123456",
            "C:\\Users\\Ana Teste\\Documents\\x.txt de ana@example.com, IMEI 490154203237518, série R58N00TESTE\0",
            "Oppo CPH2211, Android 13", "0.4.0"), ["R58N00TESTE"]);
        Assert.Equal("Leitura ios: erro N", clean.Code);
        Assert.DoesNotContain("Ana Teste", clean.Detail);
        Assert.Contains(@"C:\Users\utilizador\Documents\x.txt", clean.Detail);
        Assert.DoesNotContain("ana@example.com", clean.Detail);
        Assert.DoesNotContain("490154203237518", clean.Detail);
        Assert.DoesNotContain("R58N00TESTE", clean.Detail);
        Assert.DoesNotContain('\0', clean.Detail);
        Assert.Equal("Oppo CPH2211, Android 13", clean.Device);

        var serialAsName = ProblemReporter.Clean(Report() with { Device = "R58N00TESTE" }, ["R58N00TESTE"]);
        Assert.DoesNotContain("R58N00TESTE", serialAsName.Device);

        var huge = ProblemReporter.Clean(Report(new string('x', 500), detail: new string('y', 9000)), []);
        Assert.Equal(ProblemReporter.MaxCode, huge.Code.Length);
        Assert.Equal(ProblemReporter.MaxDetail, huge.Detail.Length);
    }

    private static async Task RebentaAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("texto que muda");
    }

    [Fact]
    public async Task OCodigoDeUmErro_DizOndeRebentou_SemONomeGerado()
    {
        const string here = "InvalidOperationException em " + nameof(ProblemReporterTests) + ".";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(RebentaAsync);
        Assert.Equal(here + nameof(RebentaAsync), ProblemReporter.CodeOf(ex));
        Assert.Equal(here + nameof(RebentaAsync), ProblemReporter.CodeOf(new AggregateException(ex)));

        Action lambda = () => throw new InvalidOperationException();
        Assert.Equal(here + nameof(OCodigoDeUmErro_DizOndeRebentou_SemONomeGerado),
            ProblemReporter.CodeOf(Assert.Throws<InvalidOperationException>(lambda)));
        Assert.Equal("FormatException", ProblemReporter.CodeOf(new FormatException()));
    }

    [Fact]
    public void FaltaDeRedeEParagens_NaoSaoFalhasDoPrograma()
    {
        Assert.False(ProblemReporter.IsProgramFault(new AggregateException(new HttpRequestException())));
        Assert.False(ProblemReporter.IsProgramFault(new TaskCanceledException()));
        Assert.True(ProblemReporter.IsProgramFault(new NullReferenceException()));
    }

    private sealed class Server(HttpStatusCode code) : HttpMessageHandler
    {
        public string Path = "", Body = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.AbsolutePath;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code) { Content = new StringContent("{}") };
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, OutboxDeliveryStatus.Sent)]
    [InlineData(HttpStatusCode.BadRequest, OutboxDeliveryStatus.PermanentFailure)]
    [InlineData(HttpStatusCode.TooManyRequests, OutboxDeliveryStatus.RetryLater)]
    // Um servidor ainda sem esta função não pode fazer perder o relato.
    [InlineData(HttpStatusCode.NotFound, OutboxDeliveryStatus.RetryLater)]
    [InlineData(HttpStatusCode.InternalServerError, OutboxDeliveryStatus.RetryLater)]
    public async Task OEnvio_LevaSoOQueOServidorAceita(HttpStatusCode code, OutboxDeliveryStatus expected)
    {
        var server = new Server(code);
        var cloud = new CloudClient(new DiagConfig { CloudUrl = "http://127.0.0.1:1" }, new HttpMessageInvoker(server),
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), _ => Task.CompletedTask);
        Assert.Equal(expected, await cloud.SendProblemAsync(Report() with { Device = null }, new string('a', 32)));
        Assert.Equal("/diag/problems", server.Path);
        Assert.Equal(["appVersion", "code", "computerId", "detail", "kind", "program"],
            JsonNode.Parse(server.Body)!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
    }
}
