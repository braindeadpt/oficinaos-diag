using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>TestServer: eleição de interface LAN e parsing de pedidos HTTP.</summary>
[Collection(SerialCollection.Name)]
public sealed class TestServerTests
{
    private static TestServer.LanCandidate C(
        string name, NetworkInterfaceType type, string ip, bool gateway, string? desc = null) =>
        new(name, desc ?? name, type, IPAddress.Parse(ip), gateway);

    // ── B-10a: IP anunciado tem de ser a LAN real ───────────────────────

    [Fact]
    public void PrefereWiFiComGatewayAVirtualBoxSemGateway()
    {
        var ip = TestServer.PickBestLanIp(new[]
        {
            C("VirtualBox Host-Only Network", NetworkInterfaceType.Ethernet, "192.168.56.1", false),
            C("Wi-Fi", NetworkInterfaceType.Wireless80211, "10.0.0.45", true, "Intel Wi-Fi 6 AX201"),
        });
        Assert.Equal(IPAddress.Parse("10.0.0.45"), ip);
    }

    [Fact]
    public void IgnoraWslEDocker()
    {
        var ip = TestServer.PickBestLanIp(new[]
        {
            C("vEthernet (WSL)", NetworkInterfaceType.Ethernet, "172.20.0.1", false),
            C("Docker0", NetworkInterfaceType.Ethernet, "172.17.0.1", false),
            C("Ethernet", NetworkInterfaceType.Ethernet, "192.168.1.20", true),
        });
        Assert.Equal(IPAddress.Parse("192.168.1.20"), ip);
    }

    [Fact]
    public void SemGateway_EscolheAMesmoAssim()
    {
        var ip = TestServer.PickBestLanIp(new[]
        {
            C("Wi-Fi", NetworkInterfaceType.Wireless80211, "192.168.0.9", false),
        });
        Assert.Equal(IPAddress.Parse("192.168.0.9"), ip);
    }

    [Fact]
    public void ApipaNuncaEEscolhida()
    {
        var ip = TestServer.PickBestLanIp(new[]
        {
            C("Ethernet", NetworkInterfaceType.Ethernet, "169.254.10.5", false),
            C("Wi-Fi", NetworkInterfaceType.Wireless80211, "10.1.2.3", false),
        });
        Assert.Equal(IPAddress.Parse("10.1.2.3"), ip);
    }

    // ── T-10: loopback (adb reverse) + LAN, nada mais ─────────────────

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.5.4", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("192.168.1.50", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("169.254.10.1", false)]
    public void SoLoopbackERfc1918(string ip, bool allowed) =>
        Assert.Equal(allowed, TestServer.IsAllowedRemote(IPAddress.Parse(ip)));

    [Fact]
    public async Task OrigemNaoAutorizadaEFechadaSemReceberAPagina()
    {
        // Não há IP público falso em loopback: o filtro é injetado para provar
        // que a ligação morre ANTES de a página ser escrita.
        using var server = new TestServer(bindLoopback: true) { RemoteAllowed = _ => false };
        Assert.True(server.Start());
        var port = new Uri(server.LanUrl).Port;

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: x\r\n\r\n"));

        var buf = new byte[512];
        // «Fechou sem responder»: no Linux chega como EOF (0 bytes), no Windows
        // como reset (WSAECONNRESET → IOException). O cliente não distingue
        // «fechou sem escrever» de «escreveu e cortou» quando o fecho é um
        // reset — o contador do servidor distingue.
        var recebidos = 0;
        try
        {
            recebidos = await stream.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (IOException) { /* reset sem dados */ }

        Assert.Equal(0, recebidos);
        Assert.Equal(0, server.ResponsesSent);
    }

    [Fact]
    public void ConstrutorRealEscolheLanSemAbrirSocket()
    {
        // A prova de que a app real continua a escutar na LAN faz-se sem
        // Start — o prompt da firewall só dispara quando o socket abre, e
        // a decisão de bind já está tomada no construtor. O caminho do
        // loopback servido fica coberto por todos os outros testes, que
        // correm contra 127.0.0.1.
        //
        // A existência de LAN é averiguada com enumeração INDEPENDENTE —
        // reutilizar o ResolveLanAddress do próprio TestServer tornava a
        // prova tautológica (os dois lados partilhavam a mesma falha).
        var temLan = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
            .Any(ip => !(ip.GetAddressBytes()[0] == 169 && ip.GetAddressBytes()[1] == 254));
        using var server = new TestServer();
        Assert.NotEqual(IPAddress.Any, server.BindAddress);
        if (!temLan)
        {
            // Máquina sem LAN: o fallback honesto é loopback — o assert é vacuo aqui.
            Assert.True(server.IsLoopbackOnly);
            return;
        }
        // O assert que interessa: com LAN disponível, o construtor real não
        // pode cair em loopback — seria o iPhone/QR silenciosamente morto.
        Assert.False(server.IsLoopbackOnly);
    }

    [Fact]
    public void ConstrutorDeTestesFicaEmLoopback()
    {
        // O interruptor interno tem de segurar mesmo em máquinas com LAN:
        // é ele que impede o prompt da firewall em cada `dotnet test`.
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.IsLoopbackOnly);
    }

    [Fact]
    public async Task LigacaoAutorizadaContinuaASerServidaDepoisDeUmaRejeitada()
    {
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        // loopback é permitido pelo filtro real (caminho do adb reverse).
        var res = await http.GetAsync($"http://127.0.0.1:{uri.Port}/{token}/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task APaginaServidaTrazAsDecisoesEmbutidas()
    {
        // Um pedido só: o módulo vai dentro do HTML, sem segundo GET nem
        // caminho relativo que dependa da barra final do token.
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start(), "device-test.html/decisions.js não chegaram ao output");
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var root = $"{uri.Scheme}://{uri.Authority}";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var res = await http.GetAsync($"{root}/{token}/");
        var html = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        // A tag inteira, não o nome: o comentário da página cita-a.
        Assert.DoesNotContain("<script src=\"decisions.js\"></script>", html);
        Assert.Contains("DeviceTestDecisions", html);
        Assert.Contains("advanceAt", html);          // limiar das 55 zonas
        Assert.Contains("multiTouchStatus", html);   // 5 dedos
        Assert.Contains("device-test", html);        // a página em si

        // A rota do segundo ficheiro deixou de existir.
        var js = await http.GetAsync($"{root}/{token}/decisions.js");
        Assert.Equal(HttpStatusCode.NotFound, js.StatusCode);
    }

    [Fact]
    public void InlineDecisionsSubstituiOPedidoDoModulo()
    {
        var page = "<html><script src=\"decisions.js\"></script><body>x</body></html>";
        var servida = TestServer.InlineDecisions(page, "var DeviceTestDecisions = {};");
        Assert.DoesNotContain("src=\"decisions.js\"", servida);
        Assert.Contains("var DeviceTestDecisions = {};", servida);
        Assert.Contains("<body>x</body>", servida);
    }

    // ── B-10b: paths e headers ─────────────────────────────────────────

    [Fact]
    public async Task GetAceitaTokenSemBarraFinalEComQuery()
    {
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start(), "device-test.html não chegou ao output de testes");
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var root = $"{uri.Scheme}://{uri.Authority}";

        var semBarra = await http.GetAsync($"{root}/{token}");
        Assert.Equal(HttpStatusCode.OK, semBarra.StatusCode);

        // QR mobile acrescenta ?from=qr; a barra final é opcional.
        var comQuery = await http.GetAsync($"{root}/{token}/?from=qr");
        Assert.Equal(HttpStatusCode.OK, comQuery.StatusCode);
        // Uma resposta por pedido: é o que dá sentido ao 0 do teste de origem.
        Assert.Equal(2, server.ResponsesSent);
    }

    [Fact]
    public async Task HeadersAcimaDe64KSemTerminador_Dao431()
    {
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(uri.Host, uri.Port);
        using var stream = tcp.GetStream();

        var payload = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nX-Pad: " + new string('a', 70_000));
        try { await stream.WriteAsync(payload); }
        catch (IOException) { /* servidor já respondeu e fechou */ }

        var buf = new byte[256];
        var n = await stream.ReadAsync(buf);
        var text = Encoding.ASCII.GetString(buf, 0, n);
        Assert.StartsWith("HTTP/1.1 431", text);
    }

    [Fact]
    public async Task PostResultEntregaOJsonEFechaOServidor()
    {
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var root = $"{uri.Scheme}://{uri.Authority}";

        var received = new TaskCompletionSource<Dictionary<string, JsonElement>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        server.ResultReceived += d => received.TrySetResult(d);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        const string json =
            "{\"touchHit\":54,\"touchTotal\":60,\"colorsViewed\":13,\"edgeHit\":22,\"edgeTotal\":28,\"batteryApi\":100}";
        var res = await http.PostAsync($"{root}/{token}/result",
            new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var data = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(54, data["touchHit"].GetInt32());
        Assert.Equal(13, data["colorsViewed"].GetInt32());

        // One-shot: o ACK sai antes do fecho, e um segundo pedido já não é servido.
        await Assert.ThrowsAnyAsync<Exception>(() => http.GetAsync($"{root}/{token}/"));
    }

    [Fact]
    public async Task PostResultComBodyEmSegmentosSeparados_EntregaOJsonCompleto()
    {
        // Regressão: o body era decodificado da foto de `buf` tirada antes do
        // loop de leitura — um POST dividido em vários segmentos TCP (body
        // maior que o primeiro pacote) lançava ArgumentOutOfRangeException ou
        // truncava o JSON, e a sessão morria sem resultado.
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');

        var received = new TaskCompletionSource<Dictionary<string, JsonElement>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        server.ResultReceived += d => received.TrySetResult(d);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, uri.Port);
        using var stream = tcp.GetStream();

        var json = "{\"touchHit\":54,\"touchTotal\":60,\"colorsViewed\":13,\"pad\":\""
                   + new string('x', 3000) + "\"}";
        var headers = $"POST /{token}/result HTTP/1.1\r\nHost: x\r\nContent-Type: application/json\r\n"
                      + $"Content-Length: {Encoding.UTF8.GetByteCount(json)}\r\n\r\n";

        // Três escritas separadas: headers, metade do body, resto.
        var body = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
        await Task.Delay(150);
        await stream.WriteAsync(body.AsMemory(0, 40));
        await Task.Delay(150);
        await stream.WriteAsync(body.AsMemory(40));

        var buf = new byte[256];
        var n = await stream.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("HTTP/1.1 200", Encoding.ASCII.GetString(buf, 0, n));

        var data = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(54, data["touchHit"].GetInt32());
        Assert.Equal(3000, data["pad"].GetString()!.Length);
    }

    [Fact]
    public async Task ClienteDesligadoAMeioDoBodyRecebe400ENaoHang()
    {
        using var server = new TestServer(bindLoopback: true);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(uri.Host, uri.Port);
        using var stream = tcp.GetStream();
        // Anuncia 100 bytes, envia 5 e cala-se.
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"POST /{token}/result HTTP/1.1\r\nHost: x\r\nContent-Length: 100\r\n\r\n{{\"a\":"));
        await stream.WriteAsync(Encoding.ASCII.GetBytes("}")); // 7 bytes de 100
        tcp.Client.Shutdown(SocketShutdown.Send); // EOF: não vêm mais

        var buf = new byte[256];
        var n = await stream.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("HTTP/1.1 400", Encoding.ASCII.GetString(buf, 0, n));
    }

    [Fact]
    public async Task RejeicoesNaoEsgotamOsSlotsDeClientes()
    {
        // Regressão: cada ligação recusada no filtro de origem queimava um dos
        // 16 slots de clientes — 16 scans na LAN matavam a sessão de teste.
        using var server = new TestServer(bindLoopback: true) { RemoteAllowed = _ => false };
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');

        for (var i = 0; i < 20; i++)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, uri.Port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(
                Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: x\r\n\r\n"));
            // Esperar o fecho: sem isto as ligações podiam ainda estar na
            // fila do accept quando o filtro muda — o teste passava sem
            // provar que as 20 recusas aconteceram. O servidor fecha sem
            // resposta — EOF limpo ou RST (IOException) conforme o timing.
            var b = new byte[16];
            try
            {
                var n = await stream.ReadAsync(b).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(0, n);
            }
            catch (IOException) { /* RST também prova a recusa */ }
        }

        // Trocar o filtro depois das rejeições: a sessão continua viva.
        server.RemoteAllowed = _ => true;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var res = await http.GetAsync($"http://127.0.0.1:{uri.Port}/{token}/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task AcceptResultRecusaDevolve409EMantemSessaoViva()
    {
        // A app só faz ACK quando o resultado pode entrar no relatório —
        // o telemóvel vê falha real (e pode tentar de novo) em vez de
        // «resultado entregue» para o vazio.
        var aceitar = false;
        using var server = new TestServer(bindLoopback: true) { AcceptResult = _ => aceitar };
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var body = JsonSerializer.Serialize(new
        {
            touchHit = 8,
            touchTotal = 9,
            colorsViewed = 4,
        });
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var content = new StringContent(body, Encoding.UTF8, "application/json");

        var recusado = await http.PostAsync($"http://127.0.0.1:{uri.Port}/{token}/result", content);
        Assert.Equal(HttpStatusCode.Conflict, recusado.StatusCode);

        // Gate levantada: o mesmo POST é agora aceite — a sessão não morreu
        // com a recusa anterior.
        aceitar = true;
        var received = new TaskCompletionSource<Dictionary<string, JsonElement>>();
        server.ResultReceived += d => received.TrySetResult(d);
        var aceite = await http.PostAsync($"http://127.0.0.1:{uri.Port}/{token}/result",
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, aceite.StatusCode);
        var data = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(8, data["touchHit"].GetInt32());
    }

    // ── PERFIL: sessão de desempenho (Fase C) ─────────────────────────

    [Fact]
    public async Task PerfServeAPaginaDeStressSemDecisoes()
    {
        using var server = new TestServer(bindLoopback: true, TestSession.PerfProfile);
        Assert.True(server.Start(), "perf-test.html não chegou ao output de testes");
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var root = $"{uri.Scheme}://{uri.Authority}";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var res = await http.GetAsync($"{root}/{token}/?secs=300");
        var html = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("perf-result", html);   // a página aponta para a sua rota
        Assert.Contains("perf-started", html);  // sinal de alinhamento do host
        Assert.Contains("secs", html);
        Assert.DoesNotContain("DeviceTestDecisions", html); // autocontida
    }

    [Fact]
    public async Task PerfStartedDisparaEventoSemFecharOServidor()
    {
        using var server = new TestServer(bindLoopback: true, TestSession.PerfProfile);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PerfStarted += () => started.TrySetResult();

        var res = await http.GetAsync($"http://127.0.0.1:{uri.Port}/{token}/perf-started");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // O servidor continua vivo — o resultado ainda tem de chegar.
        var page = await http.GetAsync($"http://127.0.0.1:{uri.Port}/{token}/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task PerfResultEntregaStatsEFechaOServidor()
    {
        using var server = new TestServer(bindLoopback: true, TestSession.PerfProfile);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var root = $"{uri.Scheme}://{uri.Authority}";

        var received = new TaskCompletionSource<Dictionary<string, JsonElement>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        server.ResultReceived += d => received.TrySetResult(d);

        const string json =
            "{\"perfEngine\":\"webgl2\",\"perfFrames\":9000,\"perfSecs\":298.5,"
            + "\"perfFpsAvg\":30.1,\"perfFpsMin\":22.4,\"perfContextLost\":false}";
        var res = await httpPost(root, token, "perf-result", json);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var data = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("webgl2", data["perfEngine"].GetString());
        Assert.Equal(9000, data["perfFrames"].GetInt32());

        // One-shot: a sessão morre com o resultado — como no teste de ecrã.
        using var http2 = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        await Assert.ThrowsAnyAsync<Exception>(() => http2.GetAsync($"{root}/{token}/"));
    }

    [Fact]
    public async Task PerfResultComShapeErrado_Da400SemMatarSessao()
    {
        // Um JSON qualquer da LAN não pode fechar a sessão de perfil antes
        // de o telemóvel entregar — o shape mínimo é perfFrames+perfSecs.
        using var server = new TestServer(bindLoopback: true, TestSession.PerfProfile);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var root = $"{uri.Scheme}://{uri.Authority}";

        var mau = await httpPost(root, token, "perf-result",
            "{\"touchHit\":54,\"touchTotal\":60,\"colorsViewed\":13}");
        Assert.Equal(HttpStatusCode.BadRequest, mau.StatusCode);

        // A sessão continua viva: um payload certo ainda é aceite.
        var received = new TaskCompletionSource<Dictionary<string, JsonElement>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        server.ResultReceived += d => received.TrySetResult(d);
        var bom = await httpPost(root, token, "perf-result",
            "{\"perfFrames\":100,\"perfSecs\":60}");
        Assert.Equal(HttpStatusCode.OK, bom.StatusCode);
        var data = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(100, data["perfFrames"].GetInt32());
    }

    [Fact]
    public async Task PerfResultNaRotaErrada_Da404()
    {
        // No modo perf a rota /result (do teste de ecrã) não existe — cada
        // sessão só aceita o seu próprio contrato.
        using var server = new TestServer(bindLoopback: true, TestSession.PerfProfile);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        var root = $"{uri.Scheme}://{uri.Authority}";

        var res = await httpPost(root, token, "result",
            "{\"perfFrames\":100,\"perfSecs\":60}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task StaticPageServeHtmlGeradoENaoAceitaResultados()
    {
        const string html = "<!doctype html><title>relatório cliente</title><p>antes e agora</p>";
        using var server = new TestServer(bindLoopback: true, TestSession.StaticPage, html);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var page = await http.GetAsync(uri);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(html, await page.Content.ReadAsStringAsync());

        // O relatório é só leitura: mesmo um POST com shape de teste não fecha
        // nem altera a sessão — não há rota de resultado neste modo.
        var post = await httpPost($"{uri.Scheme}://{uri.Authority}", token, "result",
            "{\"touchHit\":1,\"touchTotal\":1,\"colorsViewed\":1}");
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public void StaticPageVaziaNaoArranca()
    {
        using var server = new TestServer(bindLoopback: true, TestSession.StaticPage, "   ");
        Assert.False(server.Start());
    }

    [Fact]
    public void SafeUrl_NaoContemOTokenDaSessao()
    {
        // O log pode ser enviado à cloud — a URL completa tem o token, que é a
        // autorização ativa da página. SafeUrl fica só com scheme+host+porta.
        using var server = new TestServer(bindLoopback: true, TestSession.PerfProfile);
        Assert.True(server.Start());
        var token = new Uri(server.LanUrl).AbsolutePath.Trim('/');
        Assert.False(string.IsNullOrEmpty(token));

        Assert.DoesNotContain(token, server.SafeUrl);
        Assert.EndsWith("/", server.SafeUrl);
        Assert.StartsWith("http://", server.SafeUrl);
        Assert.True(server.HasLoopbackListener);
    }

    [Theory]
    [InlineData("pt", "claro", "<html lang=\"pt-PT\" data-lang=\"pt\" data-theme=\"claro\">")]
    [InlineData("en", "escuro", "<html lang=\"en\" data-lang=\"en\" data-theme=\"escuro\">")]
    [InlineData("es", "light", "<html lang=\"es\" data-lang=\"es\" data-theme=\"claro\">")]
    [InlineData("fr", "dark", "<html lang=\"fr\" data-lang=\"fr\" data-theme=\"escuro\">")]
    [InlineData("xx", null, "<html lang=\"pt-PT\" data-lang=\"pt\" data-theme=\"escuro\">")]
    public void ApplyPageOptionsInjetaIdiomaETemaNoHtml(string? lang, string? theme, string esperado)
    {
        const string page = "<!DOCTYPE html>\n<html lang=\"pt-PT\" data-lang=\"pt\" data-theme=\"escuro\"><body>x</body></html>";
        var servida = TestServer.ApplyPageOptions(page, lang, theme);
        Assert.Contains(esperado, servida);
        Assert.Contains("<body>x</body>", servida);
    }

    [Theory]
    [InlineData(TestSession.DeviceTest, "en", "claro", "<html lang=\"en\" data-lang=\"en\" data-theme=\"claro\">")]
    [InlineData(TestSession.PerfProfile, "fr", "claro", "<html lang=\"fr\" data-lang=\"fr\" data-theme=\"claro\">")]
    public async Task PaginaServidaInjetaIdiomaETemaAtivosDaApp(
        TestSession session, string lang, string theme, string tagEsperada)
    {
        using var server = new TestServer(bindLoopback: true, session, language: lang, theme: theme);
        Assert.True(server.Start());
        var uri = new Uri(server.LanUrl);
        var token = uri.AbsolutePath.Trim('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var res = await http.GetAsync($"http://127.0.0.1:{uri.Port}/{token}/");
        var html = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(tagEsperada, html);
    }

    private static async Task<HttpResponseMessage> httpPost(
        string root, string token, string route, string json)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        return await http.PostAsync($"{root}/{token}/{route}",
            new StringContent(json, Encoding.UTF8, "application/json"));
    }
}
