using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace OficinaDiag.Tests;

/// <summary>
/// Que sessão a página serve — o teste de ecrã/toque ou o perfil de
/// desempenho [PERFIL]. Cada modo tem a sua página, a sua rota de resultado
/// e o seu shape mínimo; a segurança (token, bind, rate, origem) é a mesma.
/// </summary>
public enum TestSession { DeviceTest, PerfProfile, StaticPage }

/// <summary>
/// Tiny HTTP server on the LAN that serves the on-device test page
/// (screen colours + touch grid) and receives its results back.
/// Pure LAN — no cloud, no account.
/// Raw TcpListener: HttpListener com prefixo "+" precisaria de reserva
/// urlacl/admin — socket simples basta aceitar a regra da firewall.
///
/// Porta aleatória + token por sessão no path — sem ele, qualquer um na LAN
/// podia POSTar resultados falsos para um relatório que vai à seguradora.
/// </summary>
public sealed class TestServer : IDisposable
{
    private TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..12];
    private Task? _loop;
    private bool _disposed;
    private volatile bool _done;
    private int _activeClients;

    // A página faz ~2 pedidos no total (GET + POST). 60/min por IP é folgado
    // para reloads e trava um flood de um peer na LAN. 16 handlers em
    // simultâneo chegam para telemóvel + browser de conferência.
    private const int MaxRequestsPerMinutePerIp = 60;
    private const int MaxConcurrentClients = 16;
    private readonly Dictionary<IPAddress, (DateTimeOffset windowStart, int count)> _rate = new();
    private readonly object _rateLock = new();

    private readonly IPAddress _bindAddress;
    // Quando o IP escolhido é LAN (não loopback), um segundo listener serve
    // 127.0.0.1 no mesmo porto — o caminho do `adb reverse`. Criado no Start.
    private TcpListener? _loopbackListener;

    public int Port =>
        _listener.LocalEndpoint is IPEndPoint ep ? ep.Port : 0;

    /// <summary>Results posted back by the on-device test page.</summary>
    public event Action<Dictionary<string, JsonElement>>? ResultReceived;

    /// <summary>
    /// Só no modo PerfProfile: a página fez GET em /perf-started — o stress
    /// on-device está a correr AGORA. O host usa-o para alinhar a janela de
    /// amostragem (no iOS o QR pode demorar a ser lido; sem o sinal as
    /// medições saíam de um telemóvel em idle).
    /// </summary>
    public event Action? PerfStarted;

    /// <summary>
    /// Porta consultada ANTES do 200: devolver false → 409 e a página mostra
    /// falha real em vez de «resultado entregue». A sessão fica viva — depois
    /// de corrigida a condição (ex.: relatório aberto de outro aparelho) um
    /// novo POST pode ser aceite.
    /// </summary>
    public Func<Dictionary<string, JsonElement>, bool>? AcceptResult { get; set; }

    private int _responsesSent;

    /// <summary>
    /// Quantas respostas HTTP já saíram. O cliente não distingue «fechou sem
    /// escrever» de «escreveu e cortou» quando o fecho é um reset — este conta.
    /// </summary>
    internal int ResponsesSent => Volatile.Read(ref _responsesSent);

    /// <summary>
    /// True quando não havia IP de LAN e o servidor ficou em loopback — a UI
    /// avisa que o QR não vai abrir no telemóvel.
    /// </summary>
    public bool IsLoopbackOnly => _bindAddress.Equals(IPAddress.Loopback);

    /// <summary>
    /// True quando existe um listener ativo em 127.0.0.1 no mesmo porto —
    /// pré-condição para abrir o túnel <c>adb reverse</c> em Android.
    /// </summary>
    public bool HasLoopbackListener => IsLoopbackOnly || _loopbackListener is not null;

    /// <summary>Endereço do bind real do socket — nunca Any: prova de que a porta não está aberta noutras NICs.</summary>
    internal IPAddress BindAddress =>
        _listener.LocalEndpoint is IPEndPoint ep ? ep.Address : _bindAddress;

    /// <summary>URL do túnel USB (`adb reverse tcp:<port>`) — sem Wi-Fi nenhum.</summary>
    public string LoopbackUrl => $"http://127.0.0.1:{Port}/{_token}/";

    /// <summary>
    /// Só loopback e RFC1918 (10/8, 172.16/12, 192.168/16). VPNs e NIC
    /// públicas ficam de fora: a página devolve resultados de hardware de um
    /// cliente e não pode andar na rede aberta.
    /// </summary>
    /// <summary>
    /// Filtro de origem aplicado antes de ler um único byte do pedido.
    /// Injetável porque não há IP público falso em localhost: os testes
    /// provam assim que a ligação é fechada sem receber a página.
    /// </summary>
    internal Func<IPAddress, bool> RemoteAllowed { get; set; } = IsAllowedRemote;

    internal static bool IsAllowedRemote(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>Uma interface candidata a servir a página — dados puros para o ranking.</summary>
    public readonly record struct LanCandidate(
        string Name, string Description, NetworkInterfaceType Type, IPAddress Address, bool HasGateway);

    /// <summary>
    /// Nomes de adaptadores que parecem LAN mas não chegam à rede da loja:
    /// VirtualBox (192.168.56.1), VMware, Hyper-V, WSL2, Docker, VPNs. Sem esta
    /// lista, a interface virtual ganhava a eleição e o QR do telemóvel abria
    /// no vazio.
    /// </summary>
    private static readonly string[] VirtualHints =
    [
        "virtual", "vethernet", "wsl", "vmware", "vbox", "virtualbox", "hyper-v",
        "docker", "loopback", "tap", "tun", "tailscale", "zerotier", "wireguard",
    ];

    private static bool IsVirtual(LanCandidate c)
    {
        var text = $"{c.Name} {c.Description}".ToLowerInvariant();
        return VirtualHints.Any(text.Contains);
    }

    private static IPAddress? ResolveLanAddress() =>
        PickBestLanIp(NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n =>
            {
                var props = n.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork
                    && !g.Address.Equals(IPAddress.Any));
                return props.UnicastAddresses.Select(a => new LanCandidate(
                    n.Name, n.Description, n.NetworkInterfaceType, a.Address, hasGateway));
            }));

    /// <summary>
    /// Interfaces com gateway têm rota real para a rede; Wi-Fi antes de
    /// Ethernet; sem gateway só como último recurso. Se todas forem virtuais,
    /// ainda escolhe uma (loopback é o último recurso do construtor).
    /// </summary>
    internal static IPAddress? PickBestLanIp(IEnumerable<LanCandidate> candidates)
    {
        var list = candidates.ToList();
        return Rank(list.Where(c => !IsVirtual(c))) ?? Rank(list);

        static IPAddress? Rank(IEnumerable<LanCandidate> source) =>
            source
                .Where(c => c.Address.AddressFamily == AddressFamily.InterNetwork)
                .Where(c => !c.Address.ToString().StartsWith("169.254.")) // APIPA — sem rede
                .OrderByDescending(c => c.HasGateway)
                .ThenBy(c => c.Type switch
                {
                    NetworkInterfaceType.Wireless80211 => 0,
                    NetworkInterfaceType.Ethernet => 1,
                    _ => 2,
                })
                .ThenBy(c => c.Address.ToString().StartsWith("192.168.") ? 0
                    : c.Address.ToString().StartsWith("10.") ? 1 : 2)
                .Select(c => c.Address)
                .FirstOrDefault();
    }

    /// <summary>URL com o IP do bind real — se a NIC mudar depois do Start o QR não aponta para um IP que já não escuta.</summary>
    public string LanUrl =>
        $"http://{_bindAddress}:{Port}/{_token}/";

    /// <summary>
    /// Esquema+host+porta da sessão, SEM o token — seguro para o log, que
    /// pode ser enviado à cloud (o token é a autorização ativa da página).
    /// </summary>
    public string SafeUrl => $"http://{_bindAddress}:{Port}/";

    /// <summary>Página servida ao telemóvel; no pacote é uma entrada de tools/package-files.txt.</summary>
    private static readonly string PagePath =
        Path.Combine(AppContext.BaseDirectory, PackagePaths.DeviceTestPageRelativePath);

    /// <summary>Página de stress do perfil de desempenho — mesmo pacote.</summary>
    private static readonly string PerfPagePath =
        Path.Combine(AppContext.BaseDirectory, PackagePaths.PerfPageRelativePath);

    /// <summary>Decisões da página (cores, grelha, limiares) — mesmo pacote.</summary>
    private static readonly string DecisionsPath =
        Path.Combine(AppContext.BaseDirectory, PackagePaths.DeviceTestDecisionsRelativePath);

    private readonly TestSession _session;
    private readonly string _pagePath;
    private readonly string? _decisionsPath;
    private readonly string _resultRoute;
    private readonly Func<Dictionary<string, JsonElement>, bool> _shapeOk;
    private readonly string? _staticPage;
    private readonly string _language;
    private readonly string _theme;

    /// <summary>Marca da página onde o módulo de decisões é injetado.</summary>
    private const string DecisionsTag = "<script src=\"decisions.js\"></script>";

    private static readonly System.Text.RegularExpressions.Regex HtmlOpenTag = new(
        "<html\\b[^>]*>",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase
        | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Troca o pedido do módulo pelo próprio módulo, inline.</summary>
    internal static string InlineDecisions(string page, string decisions) =>
        page.Replace(DecisionsTag, $"<script>\n{decisions}\n</script>");

    /// <summary>Normaliza o idioma da página on-device para pt/en/es/fr (omisso ou pseudo-locale cai em pt).</summary>
    internal static string NormalizeLanguage(string? language)
    {
        var raw = (language ?? "").Trim().ToLowerInvariant();
        if (raw.StartsWith("en", StringComparison.Ordinal)) return "en";
        if (raw.StartsWith("es", StringComparison.Ordinal)) return "es";
        if (raw.StartsWith("fr", StringComparison.Ordinal)) return "fr";
        return "pt";
    }

    /// <summary>Normaliza o tema visual da página on-device para claro ou escuro.</summary>
    internal static string NormalizeTheme(string? theme) => (theme ?? "").Trim().ToLowerInvariant() switch
    {
        "claro" or "light" => "claro",
        _ => "escuro",
    };

    /// <summary>
    /// Injeta idioma e tema na tag &lt;html&gt; da página servida ao telemóvel,
    /// sem alterar a estrutura dos scripts (mantém compatibilidade com jsdom).
    /// </summary>
    internal static string ApplyPageOptions(string page, string? language, string? theme)
    {
        var lang = NormalizeLanguage(language);
        var htmlLang = lang == "pt" ? "pt-PT" : lang;
        var resolvedTheme = NormalizeTheme(theme);
        return HtmlOpenTag.Replace(page,
            $"<html lang=\"{htmlLang}\" data-lang=\"{lang}\" data-theme=\"{resolvedTheme}\">", 1);
    }

    /// <summary>Returns false se a página ou as decisões não estiverem junto ao exe.</summary>
    public TestServer(
        TestSession session = TestSession.DeviceTest,
        string? staticPage = null,
        string? language = null,
        string? theme = null)
        : this(false, session, staticPage, language, theme)
    {
    }

    /// <summary>
    /// <paramref name="bindLoopback"/> = true é só para testes: o bind LAN é
    /// o que dispara o prompt da firewall do Windows em cada `dotnet test`
    /// (as regras são por caminho do exe — um prompt por clone×configuração,
    /// para sempre, quando ninguém responde). Os testes correm em loopback
    /// dentro do próprio processo e não precisam de rede nenhuma. Interno +
    /// InternalsVisibleTo — um parâmetro, não uma variável de ambiente, para
    /// ninguém o ligar por engano na app real (que ficava sem o caminho do
    /// QR/Wi-Fi do iPhone sem aviso).
    /// </summary>
    internal TestServer(
        bool bindLoopback,
        TestSession session = TestSession.DeviceTest,
        string? staticPage = null,
        string? language = null,
        string? theme = null)
    {
        _session = session;
        _staticPage = staticPage;
        _language = NormalizeLanguage(language ?? L10n.Current);
        _theme = NormalizeTheme(theme);
        // A página de perfil é autocontida (sem módulo de decisões) — o
        // shape mínimo e a rota de resultado são os do modo perf. O modo
        // StaticPage serve HTML já gerado (relatório do cliente) e não tem
        // rota de resultado: é leitura, não sessão de teste.
        if (session == TestSession.StaticPage)
        {
            _pagePath = "";
            _decisionsPath = null;
            _resultRoute = "/__sem_resultado__";
            _shapeOk = static _ => false;
        }
        else if (session == TestSession.PerfProfile)
        {
            _pagePath = PerfPagePath;
            _decisionsPath = null;
            _resultRoute = "/perf-result";
            _shapeOk = IsPerfResultShape;
        }
        else
        {
            _pagePath = PagePath;
            _decisionsPath = DecisionsPath;
            _resultRoute = "/result";
            _shapeOk = IsResultShape;
        }
        // Liga só aos dois endpoints que servem a sessão — o IP LAN do QR
        // (iPhone/Wi-Fi) e o loopback do `adb reverse` (Secure Context para
        // o microfone) — nunca em Any: enquanto o filtro de origem não corre,
        // uma NIC pública ou VPN ficava com a porta aberta.
        _bindAddress = bindLoopback
            ? IPAddress.Loopback
            : ResolveLanAddress() ?? IPAddress.Loopback;
        _listener = new TcpListener(_bindAddress, 0);
    }

    /// <summary>Returns false se a página (e as decisões, no modo teste) não estiverem junto ao exe.</summary>
    public bool Start()
    {
        if (_staticPage is null
            && (!File.Exists(_pagePath)
                || (_decisionsPath is { } dp && !File.Exists(dp))))
            return false;
        if (_session == TestSession.StaticPage && string.IsNullOrWhiteSpace(_staticPage))
            return false;
        _listener.Start();
        // Loopback noutro listener, mesmo porto: se o porto escolhido na LAN já
        // estiver ocupado em 127.0.0.1, pede-se um novo porto efémero em vez de
        // insistir no mesmo. Se continuar a falhar, a LAN mantém o QR e
        // HasLoopbackListener = false evita montar um `adb reverse` para o vazio.
        if (!_bindAddress.Equals(IPAddress.Loopback))
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, Port);
                    l.Start();
                    _loopbackListener = l;
                    break;
                }
                catch (SocketException)
                {
                    if (attempt == 4) break;
                    try { _listener.Stop(); } catch { }
                    _listener = new TcpListener(_bindAddress, 0);
                    _listener.Start();
                }
            }
        }
        _loop = Task.Run(LoopAsync);
        return true;
    }

    private async Task LoopAsync()
    {
        // As decisões entram na página servida: um único pedido, e a página
        // não depende de resolver um caminho relativo (que muda quando o
        // browser corta a barra final do token). O idioma e o tema ativos da
        // app entram no <html> para alinhar o visual e os textos no telemóvel.
        var page = _staticPage;
        if (page is null)
        {
            var pageText = ApplyPageOptions(File.ReadAllText(_pagePath), _language, _theme);
            page = _decisionsPath is { } dp
                ? InlineDecisions(pageText, File.ReadAllText(dp))
                : pageText;
        }
        var loops = new List<Task> { AcceptLoopAsync(_listener, page) };
        if (_loopbackListener is not null)
            loops.Add(AcceptLoopAsync(_loopbackListener, page));
        await Task.WhenAll(loops);
    }

    private async Task AcceptLoopAsync(TcpListener listener, string page)
    {
        while (!_cts.IsCancellationRequested && !_done)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }

            _ = Task.Run(() => HandleClient(client, page));
        }
    }

    /// <summary>Cap de concorrência + rate por IP — a LAN não é sempre amigável.</summary>
    private bool AllowClient(TcpClient client)
    {
        if (Interlocked.Increment(ref _activeClients) > MaxConcurrentClients)
        {
            Interlocked.Decrement(ref _activeClients);
            return false;
        }
        if (client.Client.RemoteEndPoint is not IPEndPoint ep) return true;
        if (!RemoteAllowed(ep.Address))
        {
            // O slot foi reservado acima — sem o decrement cada rejeição
            // queimava 1 dos 16 slots e a sessão morria com scans na LAN.
            Interlocked.Decrement(ref _activeClients);
            return false;
        }
        lock (_rateLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (_rate.Count > 256)
            {
                // Poda: IPs que já não vêem tráfego não podem crescer sem
                // bound (uma sessão one-shot, mas ainda assim barato).
                foreach (var k in _rate.Keys.ToArray())
                    if (now - _rate[k].windowStart >= TimeSpan.FromMinutes(1))
                        _rate.Remove(k);
            }
            if (_rate.TryGetValue(ep.Address, out var r)
                && now - r.windowStart < TimeSpan.FromMinutes(1))
            {
                if (r.count >= MaxRequestsPerMinutePerIp)
                {
                    Interlocked.Decrement(ref _activeClients);
                    return false;
                }
                _rate[ep.Address] = (r.windowStart, r.count + 1);
            }
            else
            {
                _rate[ep.Address] = (now, 1);
            }
        }
        return true;
    }

    /// <summary>
    /// O teste é one-shot: depois do primeiro resultado válido a sessão
    /// morreu — fecha o listener para não ficar uma porta aberta na LAN.
    /// </summary>
    private void Complete()
    {
        if (_done) return;
        _done = true;
        try { _listener.Stop(); } catch { }
        try { _loopbackListener?.Stop(); } catch { }
        // Dispose() pode já ter feito dispose do _cts — a corrida é benigna.
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    // O JSON de resultado da página tem ~1–2 KB — 256 KB chega com folga e
    // impede um cliente da LAN de declarar um Content-Length gigante e
    // encher a memória (o body ia parar a uma lista sem teto).
    private const int MaxBodyBytes = 256 * 1024;

    private void HandleClient(TcpClient client, string page)
    {
        if (!AllowClient(client)) { try { client.Close(); } catch { } return; }
        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                // Sem isto um socket que liga e nunca envia nada prendia uma
                // thread para sempre (scanner de portas, peers curiosos na LAN).
                client.ReceiveTimeout = 20_000;
                client.SendTimeout = 20_000;

                // Lê o pedido até ao fim dos headers (\r\n\r\n)
                var buf = new List<byte>();
                var b = new byte[4096];
                int headerEnd = -1;
                while (headerEnd < 0 && buf.Count < 64 * 1024)
                {
                    var n = stream.Read(b, 0, b.Length);
                    if (n <= 0) return;
                    for (var i = 0; i < n; i++) buf.Add(b[i]);
                    var text = Encoding.Latin1.GetString(buf.ToArray());
                    headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (headerEnd >= 0) break;
                }
                if (buf.Count == 0) return;

                // 64 KB sem \r\n\r\n: rejeita de imediato. Antes seguia com
                // headerEnd = -1 e bodyStart = 3, a processar headers como JSON.
                if (headerEnd < 0)
                {
                    Respond(stream, "431 Request Header Fields Too Large",
                        "headers too large", "text/plain");
                    return;
                }

                var raw = buf.ToArray();
                // Só headers: o regex do Content-Length não pode ver o body.
                var request = Encoding.Latin1.GetString(raw, 0, headerEnd);
                var firstLineEnd = request.IndexOf("\r\n", StringComparison.Ordinal);
                var firstLine = firstLineEnd > 0 ? request[..firstLineEnd] : request;
                var parts = firstLine.Split(' ');
                var method = parts.Length > 0 ? parts[0] : "";
                var rawPath = parts.Length > 1 ? parts[1] : "/";
                // Leitores de QR acrescentam ?from=qr e alguns browsers cortam
                // a barra final — os dois servem a mesma página.
                var cleanPath = rawPath.Split('?')[0].TrimEnd('/');

                if (method == "POST" && cleanPath == $"/{_token}{_resultRoute}")
                {
                    // lê o corpo conforme Content-Length (com teto — ver const acima)
                    var lenMatch = System.Text.RegularExpressions.Regex.Match(
                        request, "Content-Length:\\s*(\\d+)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!lenMatch.Success
                        || !int.TryParse(lenMatch.Groups[1].Value, out var contentLen)
                        || contentLen > MaxBodyBytes)
                    {
                        Respond(stream, "413 Content Too Large", "too large", "text/plain");
                        return;
                    }
                    var bodyStart = headerEnd + 4;
                    // O body pode chegar em segmentos TCP separados dos
                    // headers (comum em Wi-Fi real) — ler até Content-Length.
                    while (buf.Count - bodyStart < contentLen)
                    {
                        var n = stream.Read(b, 0, b.Length);
                        if (n <= 0) break;
                        for (var i = 0; i < n; i++) buf.Add(b[i]);
                    }
                    if (buf.Count - bodyStart < contentLen)
                    {
                        // Cliente desligou a meio do body — responder em vez
                        // de o deixar a fazer timeout para sempre.
                        Respond(stream, "400 Bad Request", "incomplete body", "text/plain");
                        return;
                    }
                    var body = Encoding.UTF8.GetString(
                        buf.ToArray(), bodyStart, contentLen);
                    Dictionary<string, JsonElement>? data;
                    try
                    {
                        data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body);
                    }
                    catch (JsonException)
                    {
                        data = null;
                    }
                    // Shape check antes de fechar: a página de teste envia
                    // sempre touchHit/touchTotal/colorsViewed e a de perfil
                    // perfFrames/perfSecs. Um JSON qualquer de um peer da
                    // LAN (scanner, curl curioso) não pode matar a sessão
                    // antes de o telemóvel entregar o resultado.
                    if (data is null || !_shapeOk(data))
                    {
                        Respond(stream, "400 Bad Request", "unexpected payload", "text/plain");
                        return;
                    }
                    // O JSON ser válido não chega: a app só pode aceitar o
                    // resultado se houver um relatório deste aparelho. Sem o
                    // gate, o telemóvel mostrava «entregue» e o técnico
                    // descobria depois que nada foi gravado.
                    if (AcceptResult is { } gate && !gate(data))
                    {
                        Respond(stream, "409 Conflict", "result refused", "text/plain");
                        return;
                    }
                    Respond(stream, "200 OK", "ok", "text/plain");
                    // 200 primeiro — o cliente tem de ver o ACK; só depois se
                    // dispara o evento e se fecha o servidor (one-shot).
                    ResultReceived?.Invoke(data!);
                    Complete();
                }
                else if (_session == TestSession.PerfProfile
                    && method == "GET" && cleanPath == $"/{_token}/perf-started")
                {
                    // Sinal de alinhamento do perfil: a página acabou de
                    // arrancar o stress on-device. Não fecha a sessão —
                    // é só um aviso; o resultado continua a vir por POST.
                    Respond(stream, "200 OK", "ok", "text/plain");
                    PerfStarted?.Invoke();
                }
                else if (method == "GET" && cleanPath == $"/{_token}")
                {
                    Respond(stream, "200 OK", page, "text/html; charset=utf-8");
                }
                else
                {
                    Respond(stream, "404 Not Found", "not found", "text/plain");
                }
            }
        }
        catch { }
        finally { Interlocked.Decrement(ref _activeClients); }
    }

    /// <summary>
    /// A página de teste define sempre estes três campos numéricos — o mínimo
    /// que distingue um resultado real de ruído JSON de outro peer da LAN.
    /// </summary>
    private static bool IsResultShape(Dictionary<string, JsonElement>? data) =>
        data is not null
        && data.TryGetValue("touchHit", out var th) && th.ValueKind == JsonValueKind.Number
        && data.TryGetValue("touchTotal", out var tt) && tt.ValueKind == JsonValueKind.Number
        && data.TryGetValue("colorsViewed", out var cv) && cv.ValueKind == JsonValueKind.Number;

    /// <summary>
    /// A página de perfil define sempre estes dois campos numéricos — o
    /// mínimo que distingue um resultado real de ruído JSON de outro peer.
    /// </summary>
    private static bool IsPerfResultShape(Dictionary<string, JsonElement>? data) =>
        data is not null
        && data.TryGetValue("perfFrames", out var pf) && pf.ValueKind == JsonValueKind.Number
        && data.TryGetValue("perfSecs", out var ps) && ps.ValueKind == JsonValueKind.Number;

    private void Respond(NetworkStream stream, string status, string body, string contentType)
    {
        Interlocked.Increment(ref _responsesSent);
        var payload = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
        stream.Write(header);
        stream.Write(payload);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _loopbackListener?.Stop(); } catch { }
        _cts.Dispose();
    }
}
