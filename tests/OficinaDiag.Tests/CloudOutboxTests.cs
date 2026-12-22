using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using OficinaDiag.Cloud;
using OficinaDiag.Devices;
using OficinaDiag.Security;
using Xunit;

namespace OficinaDiag.Tests;

public class CloudOutboxTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oficinaos-outbox-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private CloudOutbox Fila(CloudOutbox.Enviador enviar, Func<DateTimeOffset>? agora = null)
        => new(_dir, enviar, agora);

    /// <summary>Cliente cuja rede falha antes de o pedido sair.</summary>
    private static CloudClient SemRede() => new(
        new DiagConfig { CloudUrl = "http://127.0.0.1:1" },
        new HttpMessageInvoker(new HandlerQueRebenta()),
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), _ => Task.CompletedTask);

    private static CloudOutbox.Enviador Falha => (_, _, _, _) =>
        Task.FromResult((false, "sem rede"));

    private static CloudOutbox.Enviador Sucesso => (_, _, _, _) =>
        Task.FromResult((true, "ok"));

    [Fact]
    public async Task RepeticaoNaFilaPreservaChaveEIntencoesDiferentes()
    {
        var fila = Fila(Falha);
        await fila.GuardarAsync("LOJA1", "{\"purpose\":\"repair\"}", "original", cloudDestino: "https://a/");
        await fila.GuardarAsync(" loja1 ", "{\"purpose\":\"repair\"}", "repetida", cloudDestino: "https://a/");
        await fila.GuardarAsync("LOJA1", "{\"purpose\":\"sale\"}", "venda", cloudDestino: "https://a/");
        await fila.GuardarAsync("LOJA2", "{\"purpose\":\"repair\"}", "outra-loja", cloudDestino: "https://a/");
        await fila.GuardarAsync("LOJA1", "{\"purpose\":\"repair\"}", "outra-cloud", cloudDestino: "https://b/");
        Assert.Equal(4, fila.Pendentes);
        Assert.Equal("original", (await fila.ProcurarAsync("LOJA1", "{\"purpose\":\"repair\"}", "https://a/"))?.Chave);
    }

    [Fact]
    public async Task ClienteNaoRepetePostSeJaEstaEmFila()
    {
        var report = new DeviceReport();
        var fila = Fila(Falha);
        var cloud = SemRede();
        await cloud.SendToShopAsync("LOJA1", report, "Cliente", "912345678", null, null, "repair", fila);
        await cloud.SendToShopAsync("LOJA1", report, "Cliente", "912345678", null, null, "repair", fila);
        Assert.Equal(1, fila.Pendentes);
        await cloud.SendToShopAsync("LOJA1", report, "Cliente", "912345678", null, null, "sale", fila);
        Assert.Equal(2, fila.Pendentes);
    }

    [Fact]
    public async Task DrenagemRespeitaOrigemECompativelComHistoricos()
    {
        var enviados = new List<string>();
        var fila = Fila((_, _, chave, _) =>
        {
            enviados.Add(chave);
            return Task.FromResult((true, "ok"));
        });
        await fila.GuardarAsync("LOJA", "a", "a", cloudDestino: "https://a/");
        await fila.GuardarAsync("LOJA", "b", "b", cloudDestino: "https://b/");
        await fila.GuardarAsync("LOJA", "antigo", "antigo");
        Assert.Equal(2, await fila.DrenarAsync(cloudDestino: "https://a/"));
        Assert.Contains("a", enviados);
        Assert.Contains("antigo", enviados);
        Assert.DoesNotContain("b", enviados);
        Assert.Equal(1, fila.Pendentes);
        Assert.Equal(1, await fila.DrenarAsync(cloudDestino: "https://b/"));
        Assert.Contains("b", enviados);
    }

    [Fact]
    public async Task SemRedeORelatorioFicaEmFilaEOTecnicoSabe()
    {
        var report = new DeviceReport
        {
            Platform = "android",
            Device = new DeviceIdentity { Brand = "Samsung", Model = "SM-G991B", Serial = "R5X" },
        };
        var cloud = SemRede();
        var fila = Fila(Falha);

        var (ok, msg) = await cloud.SendToShopAsync(
            "LOJA1", report, "Cliente", "912345678", null, null, null, fila);

        Assert.False(ok);
        Assert.Equal(L10n.T("cloud.send.queued"), msg);
        Assert.Equal(1, fila.Pendentes);
    }

    [Fact]
    public async Task ADrenagemUsaAMesmaChaveDeIdempotencia()
    {
        var chaves = new List<string>();
        var gravar = Fila(Falha);
        await gravar.GuardarAsync("LOJA1", "{\"a\":1}", "chave-1");

        CloudOutbox.Enviador registar = (_, _, chave, _) =>
        {
            chaves.Add(chave);
            return Task.FromResult((true, "ok"));
        };
        var enviados = await Fila(registar).DrenarAsync();

        Assert.Equal(1, enviados);
        Assert.Equal("chave-1", Assert.Single(chaves));
        Assert.Equal(0, gravar.Pendentes);
    }

    [Fact]
    public async Task DrenarParaNoPrimeiroFalhancoEPreservaOsRestantes()
    {
        var gravar = Fila(Falha);
        await gravar.GuardarAsync("LOJA1", "{\"a\":1}", "k1");
        await Task.Delay(2); // nome do ficheiro tem milissegundos
        await gravar.GuardarAsync("LOJA1", "{\"a\":2}", "k2");
        Assert.Equal(2, gravar.Pendentes);

        var enviados = await Fila(Falha).DrenarAsync();

        Assert.Equal(0, enviados);
        Assert.Equal(2, gravar.Pendentes);
    }

    [Fact]
    public async Task FicheiroEstragadoNaoTravaAFila()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "20200101000000000-aaaaaaaa.json"), "{ isto não é json");
        var gravar = Fila(Falha);
        await gravar.GuardarAsync("LOJA1", "{\"a\":1}", "k1");

        var enviados = await Fila(Sucesso).DrenarAsync();

        Assert.Equal(1, enviados);
        Assert.Equal(0, gravar.Pendentes);
        Assert.True(Directory.Exists(Path.Combine(_dir, "erro")));
    }

    [Fact]
    public async Task PastaDeErroNaoCresceSemTeto()
    {
        // A quarentena é para diagnóstico: mais de 10 ficheiros corrompidos
        // acumulados começam a ser apagados — não enchem o disco ao longo
        // de anos de uso.
        Directory.CreateDirectory(_dir);
        for (var i = 0; i < 15; i++)
        {
            var f = Path.Combine(_dir, $"202001010000000{i:d2}-bbbbbbbb.json");
            await File.WriteAllTextAsync(f, "{ corrompido");
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-i));
        }

        await Fila(Sucesso).DrenarAsync();

        var erro = Path.Combine(_dir, "erro");
        Assert.True(Directory.Exists(erro));
        Assert.True(Directory.GetFiles(erro, "*.json").Length <= 10);
    }

    [Fact]
    public async Task QuarentenaExpiraPorIdadeMesmoDentroDoTeto()
    {
        // RGPD: PII de clientes não fica em disco para sempre — mesmo dentro
        // do teto de 10, ficheiros de erro mais velhos que IdadeMaximaDias
        // expiram na próxima quarentena.
        var erro = Path.Combine(_dir, "erro");
        Directory.CreateDirectory(erro);
        var nomeAntigo = DateTime.UtcNow.AddDays(-(CloudOutbox.IdadeMaximaDias + 1))
            .ToString("yyyyMMddHHmmssfff") + "-cccccccc.json";
        var antigo = Path.Combine(erro, nomeAntigo);
        await File.WriteAllTextAsync(antigo, "{ velho");
        var nomeRecente = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-dddddddd.json";
        var recente = Path.Combine(erro, nomeRecente);
        await File.WriteAllTextAsync(recente, "{ recente");
        // Provoca uma quarentena nova para disparar a limpeza.
        await File.WriteAllTextAsync(Path.Combine(_dir, "20200101000000000-eeeeeeee.json"), "{ corrompido");

        await Fila(Sucesso).DrenarAsync();

        Assert.False(File.Exists(antigo));
        Assert.True(File.Exists(recente));
    }

    [Fact]
    public async Task ErroIlegivelNaoImpedeArranqueNemDrenagem()
    {
        // Regressão da review: a migração DPAPI enumerava `erro` fora de
        // qualquer try. Uma quarentena com ACL estragada fazia o construtor
        // falhar e bloqueava envios válidos que nem sequer dependem dela.
        Directory.CreateDirectory(_dir);
        var envio = new CloudOutbox.Envio(
            "LOJA1", "{\"a\":1}", "k1", DateTimeOffset.UtcNow, 0);
        await File.WriteAllTextAsync(
            Path.Combine(_dir, "20200101000000000-aaaaaaaa.json"),
            JsonSerializer.Serialize(envio));
        var erro = Path.Combine(_dir, "erro");
        Directory.CreateDirectory(erro);
        var repor = TornarIlegivel(erro);
        try
        {
            Assert.ThrowsAny<Exception>(() => Directory.GetFiles(erro));

            var fila = Fila(Sucesso);
            Assert.Equal(1, await fila.DrenarAsync());
            Assert.Equal(0, fila.Pendentes);
        }
        finally { repor(); }
    }

    private static Action TornarIlegivel(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new DirectoryInfo(dir);
            var original = info.GetAccessControl();
            var user = WindowsIdentity.GetCurrent().User!;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags herdar = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.FullControl, herdar, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.ListDirectory, herdar, PropagationFlags.None, AccessControlType.Deny));
            info.SetAccessControl(security);
            return () =>
            {
                if (OperatingSystem.IsWindows()) info.SetAccessControl(original);
            };
        }

        var anterior = File.GetUnixFileMode(dir);
        File.SetUnixFileMode(dir, 0);
        return () =>
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, anterior);
        };
    }

    [Fact]
    public async Task EnvioVelhoNaoSaiEDesaparece()
    {
        var agora = new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
        var velho = Fila(Falha, () => agora.AddDays(-40));
        await velho.GuardarAsync("LOJA1", "{\"a\":1}", "k1");

        var enviados = await Fila(Sucesso, () => agora).DrenarAsync();

        // Um relatório com 40 dias de um cliente não deve sair agora (RGPD):
        // expira em vez de ir para a loja.
        Assert.Equal(0, enviados);
        Assert.Equal(0, velho.Pendentes);
    }

    [Fact]
    public async Task AFilaTemTeto()
    {
        var fila = Fila(Falha);
        for (var i = 0; i < CloudOutbox.Maximo + 5; i++)
            await fila.GuardarAsync("LOJA1", $"{{\"n\":{i}}}", $"k{i}");

        Assert.Equal(CloudOutbox.Maximo, fila.Pendentes);
    }

    [Fact]
    public async Task OCorpoGuardadoEORelatorioInteiro()
    {
        var report = new DeviceReport
        {
            Platform = "android",
            Device = new DeviceIdentity { Brand = "Samsung", Model = "SM-G991B", Serial = "R5X" },
        };
        var cloud = SemRede();
        var fila = Fila(Falha);
        await cloud.SendToShopAsync("LOJA1", report, "Ana", "912345678", "ana@exemplo.pt", null, null, fila);

        var corpo = await File.ReadAllTextAsync(Directory.GetFiles(_dir, "*.json").Single());
        corpo = LocalProtectedText.Unprotect(corpo);
        Assert.NotNull(corpo);
        using var doc = JsonDocument.Parse(corpo);
        var envio = doc.RootElement;
        Assert.Equal("LOJA1", envio.GetProperty("ShopCode").GetString());
        // O que o técnico escreveu no diálogo viaja com o envio — não se perde
        // por a app ter sido fechada a seguir.
        Assert.Contains("Ana", envio.GetProperty("Corpo").GetString());
        Assert.Contains("ana@exemplo.pt", envio.GetProperty("Corpo").GetString());
    }

    [Fact]
    public async Task RecusaDefinitivaVaiParaQuarentenaENaoTravaOsRestantes()
    {
        var gravar = Fila(Falha);
        await gravar.GuardarAsync("BADCODE", "{\"a\":1}", "k-bad");
        await Task.Delay(2);
        await gravar.GuardarAsync("LOJA1", "{\"a\":2}", "k-ok");
        Assert.Equal(2, gravar.Pendentes);

        var entregues = new List<string>();
        var fila = new CloudOutbox(_dir, (shop, _, chave, _) =>
        {
            if (shop == "BADCODE")
                return Task.FromResult(OutboxDeliveryStatus.PermanentFailure);
            entregues.Add(chave);
            return Task.FromResult(OutboxDeliveryStatus.Sent);
        });

        var enviados = await fila.DrenarAsync();

        Assert.Equal(1, enviados);
        Assert.Equal("k-ok", Assert.Single(entregues));
        Assert.Equal(0, fila.Pendentes);
        Assert.True(Directory.Exists(Path.Combine(_dir, "erro")));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "erro"), "*.json"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, OutboxDeliveryStatus.PermanentFailure)]
    [InlineData(HttpStatusCode.PaymentRequired, OutboxDeliveryStatus.PermanentFailure)]
    [InlineData(HttpStatusCode.NotFound, OutboxDeliveryStatus.PermanentFailure)]
    [InlineData(HttpStatusCode.TooManyRequests, OutboxDeliveryStatus.RetryLater)]
    [InlineData(HttpStatusCode.ServiceUnavailable, OutboxDeliveryStatus.RetryLater)]
    [InlineData(HttpStatusCode.OK, OutboxDeliveryStatus.Sent)]
    public async Task SendIntakeForOutboxAsyncClassificaCodigosHttp(
        HttpStatusCode httpStatus, OutboxDeliveryStatus esperado)
    {
        var cloud = new CloudClient(
            new DiagConfig { CloudUrl = "http://127.0.0.1:1" },
            new HttpMessageInvoker(new HandlerComEstado(httpStatus)),
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), _ => Task.CompletedTask);

        var resultado = await cloud.SendIntakeForOutboxAsync("LOJA1", "{}", "chave-1");

        Assert.Equal(esperado, resultado);
    }

    /// <summary>Handler que falha como uma rede em baixo (antes de sair o pedido).</summary>
    private sealed class HandlerQueRebenta : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("sem ligação");
    }

    private sealed class HandlerComEstado(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("{}"),
            });
    }
}
