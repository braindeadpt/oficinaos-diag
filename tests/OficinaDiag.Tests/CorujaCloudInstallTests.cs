using System.Net;
using System.Text;
using System.Text.Json;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Install;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>DG-6b: o contrato HTTP exato de claim/complete/abort/compat da Cloud.</summary>
public sealed class CorujaCloudInstallTests
{
    [Fact]
    public async Task ClaimComTokenDaLoja_EnviaBearerContratoEParsaReceitaEArtefactos()
    {
        var handler = new CaptureHandler(ClaimJson);
        var cloud = Client(handler);
        var deviceKey = new string('a', 64);

        var result = await cloud.ClaimInstallAsync("coruja", deviceKey, "1.2.3", "token-da-loja", null);

        Assert.True(result.Ok, result.Message);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/installs/claim", request.Path);
        Assert.Equal("Bearer", request.Scheme);
        Assert.Equal("token-da-loja", request.Token);
        using var sent = JsonDocument.Parse(request.Body);
        Assert.Equal("coruja", sent.RootElement.GetProperty("product").GetString());
        Assert.Equal(deviceKey, sent.RootElement.GetProperty("deviceKey").GetString());
        Assert.Equal("1.2.3", sent.RootElement.GetProperty("diagVersion").GetString());
        Assert.Equal(JsonValueKind.Null, sent.RootElement.GetProperty("voucher").ValueKind);

        Assert.NotNull(result.Claim);
        var claim = result.Claim!;
        Assert.Equal("install-1", claim.License.InstallId);
        Assert.True(claim.Free);
        Assert.Equal("catalog-1", claim.License.RecipeEnvelope?.KeyId);
        var artifact = Assert.Single(claim.License.Artifacts);
        Assert.Equal("coruja-apk", artifact.Id);
        Assert.Equal("3.4.2", artifact.Version);
        Assert.Equal(64, artifact.Sha256.Length);
        Assert.Equal(64, artifact.ApkCertSha256.Length);
        Assert.Contains("/installs/install-1/artifacts/coruja-apk?t=", artifact.Url);
    }

    [Fact]
    public async Task ClaimECompleteComVale_NuncaMisturamBearerNoPedido()
    {
        var handler = new CaptureHandler(ClaimJson, "{\"ok\":true,\"state\":\"completed\"}");
        var cloud = Client(handler);
        var deviceKey = new string('b', 64);

        var claim = await cloud.ClaimInstallAsync("coruja", deviceKey, "1.2.3", "token-da-loja", "VALE-1234");
        Assert.True(claim.Ok);
        var complete = await cloud.CompleteInstallAsync("install-1", "3.4.2", new { produto = "coruja" },
            "token-da-loja", "VALE-1234");

        Assert.True(complete.Ok, complete.Message);
        Assert.Equal(2, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            Assert.Null(request.Scheme);
            using var body = JsonDocument.Parse(request.Body);
            Assert.Equal("VALE-1234", body.RootElement.GetProperty("voucher").GetString());
        }
        using var completed = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal("ok", completed.RootElement.GetProperty("result").GetString());
        Assert.Equal("3.4.2", completed.RootElement.GetProperty("installedVersion").GetString());
        Assert.Equal("coruja", completed.RootElement.GetProperty("compat").GetProperty("produto").GetString());
    }

    [Fact]
    public async Task ErrosDaCloud_ExpoeOCodigoSemTransformarEmRede()
    {
        var handler = new CaptureHandler("{\"error\":{\"code\":\"no_credits\"}}", status: HttpStatusCode.PaymentRequired);
        var cloud = Client(handler);

        var result = await cloud.ClaimInstallAsync("coruja", new string('c', 64), "1.2.3", "token", null);

        Assert.False(result.Ok);
        Assert.Equal("no_credits", result.ErrorCode);
        Assert.Equal(402, result.StatusCode);
    }

    [Theory]
    [InlineData("voucher_invalid")]
    [InlineData("voucher_expired")]
    [InlineData("voucher_used")]
    [InlineData("voucher_limit")]
    [InlineData("voucher_conflict")]
    public async Task ValeRejeitadoPelaCloud_ExpoeOCodigoDeValidacao(string code)
    {
        var handler = new CaptureHandler("{\"error\":{\"code\":\"" + code + "\"}}", status: HttpStatusCode.Forbidden);
        var cloud = Client(handler);

        var result = await cloud.ClaimInstallAsync("coruja", new string('c', 64), "1.2.3", null, "OD-ABCD-1234");

        Assert.False(result.Ok);
        Assert.Equal(code, result.ErrorCode);
        Assert.Equal(403, result.StatusCode);
        var request = Assert.Single(handler.Requests);
        using var sent = JsonDocument.Parse(request.Body);
        Assert.Equal("OD-ABCD-1234", sent.RootElement.GetProperty("voucher").GetString());
    }

    [Fact]
    public async Task Compat_UsaQueryContratualEFabricanteEmMinusculas()
    {
        var handler = new CaptureHandler("{\"nivel\":\"confirmado\",\"confirmadosOk\":3,\"instalados\":4,\"problemasConhecidos\":[\"outro\"]}");
        var cloud = Client(handler);

        var (ok, lookup, error) = await cloud.GetCompatAsync("coruja", "SaMsung", "SM-A105FN", 29);

        Assert.True(ok, error);
        Assert.NotNull(lookup);
        Assert.Equal("confirmado", lookup!.Nivel);
        Assert.Equal(3, lookup.ConfirmadosOk);
        Assert.Equal(4, lookup.Instalados);
        Assert.Equal(["outro"], lookup.ProblemasConhecidos);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/compat?produto=coruja&fabricante=samsung&modelo=SM-A105FN&sdk=29", request.Path);
    }

    [Fact]
    public async Task PreclaimedGate_LiquidaUmaVezComPayloadRecolhidoENaoAbortaDepois()
    {
        var recipe = RecipeLoader.Load(MinimalManifest);
        var key = new string('d', 64);
        var license = new LicenseClaim("install-1", null, []);
        var collected = 0;
        var completed = 0;
        var aborted = 0;
        CorujaCompletionPayload? sent = null;
        var gate = new PreclaimedLicenseGate(license,
            _ => { collected++; return Task.FromResult(new CorujaCompletionPayload("3.4.2", new { produto = "coruja" })); },
            (payload, _) => { completed++; sent = payload; return Task.CompletedTask; },
            _ => { aborted++; return Task.CompletedTask; },
            recipe, key);

        var claim = await gate.ClaimAsync(recipe, key);
        Assert.Same(license, claim);
        await Assert.ThrowsAsync<RecipeValidationException>(() => gate.ClaimAsync(recipe, key));
        await gate.CompleteAsync(license);
        await gate.CompleteAsync(license);
        await gate.AbortAsync(license);

        Assert.Equal(1, collected);
        Assert.Equal(1, completed);
        Assert.Equal(0, aborted);
        Assert.Equal("3.4.2", sent?.InstalledVersion);
    }

    [Fact]
    public async Task PreclaimedGate_RecusaOutraReceitaOuOutroAparelho()
    {
        var recipe = RecipeLoader.Load(MinimalManifest);
        var key = new string('e', 64);
        var gate = new PreclaimedLicenseGate(new LicenseClaim("install-1", null, []),
            _ => Task.FromResult(new CorujaCompletionPayload("3.4.2", null)),
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            recipe, key);

        await Assert.ThrowsAsync<RecipeValidationException>(() => gate.ClaimAsync(recipe, new string('f', 64)));
        var other = RecipeLoader.Load(MinimalManifest.Replace("test.preclaimed", "test.outra"));
        await Assert.ThrowsAsync<RecipeValidationException>(() => gate.ClaimAsync(other, key));
    }

    private static CloudClient Client(HttpMessageHandler handler) =>
        new(new DiagConfig { CloudUrl = "http://127.0.0.1:1" }, new HttpMessageInvoker(handler),
            TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500), _ => Task.CompletedTask);

    private const string ClaimJson = """
    {
      "installId": "install-1",
      "expiresAt": "2099-01-01T00:00:00.000Z",
      "free": true,
      "recipe": { "keyId": "catalog-1", "manifest": "bWFuaWZlc3Q=", "sig": "c2ln" },
      "artifacts": [
        {
          "id": "coruja-apk",
          "url": "https://cloud.example/installs/install-1/artifacts/coruja-apk?t=token",
          "version": "3.4.2",
          "sha256": "03ff201f8a8358ee6f843abe5169ecf9f95184c08eac9e87f35330148c2d1417",
          "apkCertSha256": "78e8cce088147c406dd89be528bdabef0e7b92f77093f56b21a3482e4089ed7c"
        }
      ]
    }
    """;

    private const string MinimalManifest = """
    {
      "schemaVersion": 1,
      "id": "test.preclaimed",
      "version": "1.0.0",
      "product": "coruja",
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.getprop",
          "params": { "property": "ro.product.manufacturer" },
          "label": "maint.act.saver",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly Queue<(string Body, HttpStatusCode Status)> _responses;

        public CaptureHandler(params string[] bodies) =>
            _responses = new Queue<(string, HttpStatusCode)>(bodies.Select(b => (b, HttpStatusCode.OK)));

        public CaptureHandler(string body, HttpStatusCode status) =>
            _responses = new Queue<(string, HttpStatusCode)>([(body, status)]);

        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri!.PathAndQuery,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter));
            var (body, status) = _responses.Count > 1 ? _responses.Dequeue() : _responses.Peek();
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        string Path,
        string Body,
        string? Scheme,
        string? Token);
}
