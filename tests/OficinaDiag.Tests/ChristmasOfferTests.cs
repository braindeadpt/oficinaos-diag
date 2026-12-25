using System.Net;
using System.Net.Http;
using System.Text.Json;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class ChristmasOfferTests
{
    private const string InstallId = "0123456789abcdef0123456789abcdef";

    private sealed class Servidor(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Path;
        public string? Body;
        public bool HasAuth;
        public int Requests;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Path = request.RequestUri!.AbsolutePath;
            HasAuth = request.Headers.Authorization is not null;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static CloudClient Cliente(HttpMessageHandler handler) =>
        new(new DiagConfig { CloudUrl = "http://127.0.0.1:1" }, new HttpMessageInvoker(handler),
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), _ => Task.CompletedTask);

    [Fact]
    public void Prazo_IncluiODiaDezasseisInteiro()
    {
        Assert.True(ChristmasOffer.WithinDates(new DateTime(2027, 1, 16, 23, 59, 0, DateTimeKind.Utc)));
        Assert.False(ChristmasOffer.WithinDates(new DateTime(2027, 1, 17, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public async Task Oferta_VaiSemTokenComONumeroInteiroESemSerial()
    {
        var servidor = new Servidor(HttpStatusCode.OK, "{\"report\":\"texto\"}");
        var report = new DeviceReport { Platform = "android" };
        report.Device.Serial = "R5TESTE0001";
        report.Set("identity.serial", "info", "R5TESTE0001");

        var reply = await Cliente(servidor).GenerateOfferReportAsync(InstallId, report, "fr", "maintenance");

        Assert.True(reply.Ok);
        Assert.Equal("texto", reply.Text);
        Assert.Equal("/reports/diagnostic/offer", servidor.Path);
        Assert.False(servidor.HasAuth);
        Assert.DoesNotContain("R5TESTE0001", servidor.Body);
        using var doc = JsonDocument.Parse(servidor.Body!);
        Assert.Equal(InstallId, doc.RootElement.GetProperty("installId").GetString());
        Assert.Equal("fr", doc.RootElement.GetProperty("lang").GetString());
        Assert.Equal("maintenance", doc.RootElement.GetProperty("purpose").GetString());
    }

    [Fact]
    public async Task ComToken_NaoEnviaONumeroDaOferta()
    {
        var servidor = new Servidor(HttpStatusCode.OK, "{\"report\":\"texto\"}");
        await Cliente(servidor).RequestAiReportAsync("token", null, new DeviceReport(), "pt", null);
        Assert.Equal("/reports/diagnostic", servidor.Path);
        Assert.True(servidor.HasAuth);
        Assert.DoesNotContain("installId", servidor.Body);
    }

    [Theory]
    [InlineData(410, "OFFER_ENDED", "cloud.offer.ended")]
    [InlineData(429, "OFFER_DAILY_LIMIT", "cloud.offer.limit")]
    [InlineData(429, "OFFER_CROWDED", "cloud.offer.crowded")]
    [InlineData(503, "AI_BUSY", "cloud.ai.busy")]
    [InlineData(429, "AI_QUOTA", "cloud.ai.quota")]
    public async Task Recusas_SaemEmFrasesENaoRepetem(int status, string code, string key)
    {
        var servidor = new Servidor((HttpStatusCode)status,
            $"{{\"error\":{{\"code\":\"{code}\",\"message\":\"interno\"}}}}");
        var reply = await Cliente(servidor).GenerateOfferReportAsync(InstallId, new DeviceReport());
        Assert.False(reply.Ok);
        Assert.Equal(code, reply.Code);
        Assert.Equal(L10n.T(key), reply.Text);
        Assert.Equal(1, servidor.Requests);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"report\":7}")]
    public async Task RespostaSemTexto_EFalhaComFraseClara(string body)
    {
        var reply = await Cliente(new Servidor(HttpStatusCode.OK, body))
            .GenerateOfferReportAsync(InstallId, new DeviceReport());
        Assert.False(reply.Ok);
        Assert.Equal(L10n.T("cloud.ai.busy"), reply.Text);
    }

    [Theory]
    [InlineData(200, "{\"active\":true}", CloudClient.AiOfferStatus.Active)]
    [InlineData(200, "{\"active\":false}", CloudClient.AiOfferStatus.Ended)]
    [InlineData(404, "{}", CloudClient.AiOfferStatus.Ended)]
    [InlineData(403, "{}", CloudClient.AiOfferStatus.Unreachable)]
    [InlineData(429, "{}", CloudClient.AiOfferStatus.Unreachable)]
    [InlineData(503, "{}", CloudClient.AiOfferStatus.Unreachable)]
    [InlineData(200, "<html>", CloudClient.AiOfferStatus.Unreachable)]
    public async Task Estado_SoTerminaQuandoOServidorODiz(int status, string body, CloudClient.AiOfferStatus expected)
    {
        var servidor = new Servidor((HttpStatusCode)status, body);
        Assert.Equal(expected, await Cliente(servidor).GetAiOfferStatusAsync());
        Assert.Null(servidor.Body);
    }

    [Fact]
    public void Numero_ValidoMantemSe()
    {
        // Um número válido não grava nada: o teste não toca no disco.
        var config = new DiagConfig { AiOfferInstallId = InstallId };
        Assert.Equal(InstallId, config.GetOrCreateAiOfferInstallId());
    }
}
