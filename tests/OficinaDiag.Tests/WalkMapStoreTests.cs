using System.Net;
using OficinaDiag.Install;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class WalkMapStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mapas-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private sealed class Server(Func<string, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(reply(Path.GetFileName(request.RequestUri.AbsolutePath)));
        }
    }

    private static HttpResponseMessage File3() => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };

    [Theory]
    [InlineData(38.71, -9.14, "W10_N35.rd5")]                 // Lisboa
    [InlineData(48.85, 2.35, "E0_N45.rd5")]                   // Paris
    [InlineData(-23.55, -46.63, "W50_S25.rd5")]               // São Paulo
    [InlineData(39.99, -8.5, "W10_N35.rd5,W10_N40.rd5")]      // ao pé da linha: os dois
    [InlineData(40.01, -5.01, "W10_N40.rd5,W10_N35.rd5,W5_N35.rd5,W5_N40.rd5")] // no canto: os quatro
    public void Quadrados_OdaCasaPrimeiro_EOsVizinhosAPe(double lat, double lon, string expected) =>
        Assert.Equal(expected.Split(',').Order(), WalkMapStore.Squares(lat, lon).Order());

    [Fact]
    public async Task Descarrega_UmaSoVez_ESoDizOQuadrado()
    {
        var server = new Server(_ => File3());
        var store = new WalkMapStore(_root, server);
        var map = Assert.Single(await store.GetAsync(38.7123, -9.1432, null, CancellationToken.None));
        Assert.Equal("039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81", map.Sha256);
        await store.GetAsync(38.75, -9.2, null, CancellationToken.None);
        Assert.Equal("https://brouter.de/brouter/segments4/W10_N35.rd5", Assert.Single(server.Asked));
    }

    [Fact]
    public async Task VizinhoQueEMar_NaoFazFalta_MasOMapaDaCasaFaz()
    {
        var store = new WalkMapStore(_root, new Server(n => n == "W10_N35.rd5" ? File3() : new(HttpStatusCode.NotFound)));
        Assert.Single(await store.GetAsync(39.99, -8.5, null, CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => store.GetAsync(50.1, 14.4, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task MapaCortado_NaoFicaNoComputador_EUmAntigoServeSemInternet()
    {
        HttpResponseMessage Cut()
        {
            var reply = File3();
            reply.Content.Headers.ContentLength = 10;
            return reply;
        }
        var store = new WalkMapStore(_root, new Server(_ => Cut()));
        await Assert.ThrowsAnyAsync<Exception>(() => store.GetAsync(38.7, -9.1, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_root));

        var old = Path.Combine(_root, "W10_N35.rd5");
        File.WriteAllBytes(old, [1, 2, 3]);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-90));
        var offline = new WalkMapStore(_root, new Server(_ => throw new HttpRequestException("sem rede")));
        Assert.Single(await offline.GetAsync(38.7, -9.1, null, CancellationToken.None));
    }
}
