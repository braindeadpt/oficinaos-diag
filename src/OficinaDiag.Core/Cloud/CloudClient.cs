using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using OficinaDiag.Devices;

namespace OficinaDiag.Cloud;

/// <summary>
/// Talks to oficinaos-cloud. Everything here is opt-in (Pro): the free scan
/// path never touches the network.
/// </summary>
public sealed partial class CloudClient
{
    // 150s: AI reports carry crash logs and the LLM needs thinking time —
    // 30s was hit in the field. The other calls answer in ms anyway.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(150) };

    private readonly HttpMessageInvoker _http;
    private readonly TimeSpan _fastAttempt;
    private readonly TimeSpan _aiAttempt;

    public Uri BaseUri { get; set; }

    // Espera entre tentativas. Injetável para os testes poderem provar que
    // um caminho NÃO repete sem depender de relógio (ver
    // CloudClientCancellationTests): um retry chamaria este hook.
    private readonly Func<CancellationToken, Task> _retryDelay;

    public CloudClient(DiagConfig config, Func<CancellationToken, Task>? retryDelay = null)
        : this(config, null, null, null, retryDelay) { }

    /// <summary>Timeouts efetivos — o teste lê os valores por defeito.</summary>
    internal TimeSpan FastTimeout => _fastAttempt;
    internal TimeSpan AiTimeout => _aiAttempt;

    /// <summary>
    /// Único sítio onde o cliente é montado: o público passa nulos (transporte
    /// partilhado e timeouts reais); o teste passa um handler falso e valores
    /// acelerados. Os parâmetros não são opcionais para não competirem com o
    /// construtor público na resolução de overload.
    /// </summary>
    internal CloudClient(
        DiagConfig config, HttpMessageInvoker? http, TimeSpan? fastAttempt, TimeSpan? aiAttempt,
        Func<CancellationToken, Task>? retryDelay)
    {
        BaseUri = new Uri(config.CloudUrl.TrimEnd('/') + "/");
        _retryDelay = retryDelay ?? (ct => Task.Delay(1500, ct));
        // 20 s chega aos endpoints que respondem em ms; a IA leva 150 s porque
        // recebe crash logs e o LLM pensa (30 s era curto no terreno).
        _http = http ?? Http;
        _fastAttempt = fastAttempt ?? TimeSpan.FromSeconds(20);
        _aiAttempt = aiAttempt ?? TimeSpan.FromSeconds(150);
    }

    /// <summary>
    /// Um retry com espera curta para falhas transitórias (rede/5xx/timeout).
    /// Atenção: a primeira tentativa pode ter chegado à Cloud mesmo quando
    /// vemos timeout/5xx. <paramref name="build"/> é chamado em cada tentativa,
    /// por isso quem precisa de deduplicação tem de pôr no pedido uma chave
    /// estável gerada UMA vez por envio (ver <see cref="IntakeRules.WithIdempotencyKey"/>):
    /// o POST /intake envia <c>Idempotency-Key</c> e a Cloud responde ao
    /// duplicado sem criar outro pedido. Os diag-logs não levam chave — um log
    /// duplicado é inofensivo.
    /// </summary>
    /// <summary>
    /// <c>Idempotent</c>: repetir é seguro (intake tem Idempotency-Key, logs
    /// duplicados são inofensivos). <c>PaidOnce</c>: cada tentativa pode custar
    /// uma geração de IA — só repete quando o pedido não chegou a sair.
    /// </summary>
    private enum RetryMode { Idempotent, PaidOnce }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> build, TimeSpan attemptTimeout,
        RetryMode mode = RetryMode.Idempotent, CancellationToken ct = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage res;
            using (var req = build())
            using (var timeout = new CancellationTokenSource(attemptTimeout))
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct))
            {
                // HttpMessageInvoker.SendAsync não faz LoadIntoBufferAsync
                // (isso é do overload HttpClient.SendAsync): o corpo chega
                // como stream vivo e o cap do ReadBodyAsync corta o download.
                try { res = await _http.SendAsync(req, cts.Token); }
                // Cancelamento do chamador (utilizador fechou a janela) não é
                // timeout: propaga-se e não vale uma segunda tentativa.
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (attempt == 0
                    && mode == RetryMode.Idempotent)
                {
                    // Timeout num endpoint rápido vale uma segunda tentativa;
                    // nos 150 s da IA não — a geração já pode ter sido cobrada.
                    await _retryDelay(ct);
                    continue;
                }
                catch (HttpRequestException ex) when (attempt == 0 && IsPreSendFailure(ex, mode))
                {
                    await _retryDelay(ct);
                    continue;
                }
            }
            // 5xx → tenta outra vez só em endpoints idempotentes; o resto (4xx)
            // é definitivo. Na IA um 5xx pode vir depois da geração.
            if ((int)res.StatusCode >= 500 && attempt == 0 && mode == RetryMode.Idempotent)
            {
                res.Dispose();
                await _retryDelay(ct);
                continue;
            }
            return res;
        }
    }

    /// <summary>
    /// A falha aconteceu antes de algum byte do pedido ser enviado? Resolver o
    /// nome, abrir a ligação ou o handshake TLS acontecem antes do POST — esses
    /// casos podem repetir com segurança. Resposta cortada a meio, protocolo
    /// inválido ou 5xx já podem ter gerado (e cobrado) do lado da Cloud.
    /// </summary>
    private static bool IsPreSendFailure(HttpRequestException ex, RetryMode mode) =>
        mode == RetryMode.Idempotent
        || ex.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError;

    /// <summary>
    /// Customer-facing: POST a report to a shop by its public shop code.
    /// Needs the /intake/:shopCode endpoint on the cloud (unauthenticated,
    /// gated by the shop's diag-intake module).
    /// </summary>
    public async Task<(bool ok, string message)> SendToShopAsync(
        string shopCode, DeviceReport report, string name, string phone, string? email, string? aiReport,
        string? purpose, CloudOutbox? fila = null)
    {
        // Validação local espelhada da Cloud — erro legível em vez de 400 em bruto.
        if (email is not null && !IntakeRules.IsValidEmail(email))
            return (false, L10n.T("send.err.email"));
        if (!IntakeRules.NotesWithinLimit(report.Notes))
            return (false, L10n.F("err.notes.long", IntakeRules.NotesMaxLength));
        var json = Reports.ReportBuilder.ToIntakeJson(report, name, phone, email?.Trim(), aiReport, purpose);
        var destinoUri = BaseUri;
        var destino = destinoUri.AbsoluteUri;
        // A fila conserva a chave original se a resposta do primeiro POST se perdeu.
        // O corpo completo distingue alterações ao cliente, propósito e relatório.
        if (fila is not null && await fila.ProcurarAsync(shopCode, json, destino) is not null)
            return (false, L10n.T("cloud.send.queued"));
        var idempotencyKey = IntakeRules.NewIdempotencyKey();
        var (ok, message, falhaDeRede, _) = await PostIntakeAsync(shopCode, json, idempotencyKey, destino: destinoUri);
        if (!ok && falhaDeRede && fila is not null)
        {
            // Sem rede: guarda-se o corpo já construído (com a chave) para
            // sair sozinho quando a ligação voltar. O relatório do cliente não
            // se perde por o Wi-Fi da loja ter caído no segundo do envio.
            await fila.GuardarAsync(shopCode.Trim().ToUpperInvariant(), json, idempotencyKey,
                cloudDestino: destino);
            return (false, L10n.T("cloud.send.queued"));
        }
        return (ok, message);
    }

    /// <summary>
    /// Reenvia um corpo de /intake já construído (o que está na fila), com a
    /// chave original: a Cloud reconhece o duplicado em vez de criar outro
    /// pedido na loja.
    /// </summary>
    public async Task<(bool ok, string message)> SendIntakePayloadAsync(
        string shopCode, string json, string idempotencyKey, CancellationToken ct = default,
        Uri? destino = null)
    {
        var (ok, message, _, _) = await PostIntakeAsync(shopCode, json, idempotencyKey, ct, destino);
        return (ok, message);
    }

    /// <summary>
    /// Variante para a <see cref="CloudOutbox"/>: distingue sucesso, falha
    /// transitória (rede/timeout/408/429/5xx) e recusa definitiva (restantes 4xx)
    /// para evitar que um envio rejeitado bloqueie a fila inteira.
    /// </summary>
    public async Task<OutboxDeliveryStatus> SendIntakeForOutboxAsync(
        string shopCode, string json, string idempotencyKey, CancellationToken ct = default,
        Uri? destino = null)
    {
        var (_, _, _, status) = await PostIntakeAsync(shopCode, json, idempotencyKey, ct, destino);
        return status;
    }

    // Bodies de erro/sucesso da Cloud são pequenos — um servidor errado ou
    // comprometido não pode encher-nos a heap com uma resposta infinita.
    private const int MaxResponseBytes = 256 * 1024;

    private static async Task<string> ReadBodyAsync(
        HttpResponseMessage res, CancellationToken ct = default)
    {
        // O attempt-timeout só cobriu os headers (ResponseHeadersRead) —
        // sem teto próprio, um servidor a escorregar o corpo prendia a
        // chamada para sempre. 60 s chega com folga para ≤256 KB.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
        var read = linked.Token;
        await using var s = await res.Content.ReadAsStreamAsync(read);
        var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await s.ReadAsync(buf, read)) > 0)
        {
            if (ms.Length + n > MaxResponseBytes)
                throw new InvalidDataException("resposta da Cloud excede o limite");
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private async Task<(bool ok, string message, bool falhaDeRede, OutboxDeliveryStatus status)> PostIntakeAsync(
        string shopCode, string json, string idempotencyKey, CancellationToken ct = default,
        Uri? destino = null)
    {
        var baseUri = destino ?? BaseUri;
        try
        {
            using var res = await SendWithRetryAsync(() => new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(baseUri, $"intake/{Uri.EscapeDataString(shopCode.Trim().ToUpperInvariant())}"))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }.WithIdempotencyKey(idempotencyKey), _fastAttempt, ct: ct);
            if (res.IsSuccessStatusCode)
                return (true, L10n.T("cloud.send.ok"), false, OutboxDeliveryStatus.Sent);
            var code = (int)res.StatusCode;
            var body = await ReadBodyAsync(res, ct);
            if (code == 402)
                return (false, L10n.T("cloud.send.nomodule"), false, OutboxDeliveryStatus.PermanentFailure);
            if (code == 404)
                return (false, L10n.T("cloud.send.badcode"), false, OutboxDeliveryStatus.PermanentFailure);
            var transientHttp = code >= 500 || code is 408 or 429;
            return (false, L10n.F("cloud.status", code, body), transientHttp,
                transientHttp ? OutboxDeliveryStatus.RetryLater : OutboxDeliveryStatus.PermanentFailure);
        }
        // Fechar a app a meio não é falta de rede: não vai para a fila.
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return (false, L10n.T("cloud.timeout"), true, OutboxDeliveryStatus.RetryLater);
        }
        catch (HttpRequestException)
        {
            return (false, L10n.T("cloud.offline"), true, OutboxDeliveryStatus.RetryLater);
        }
        // Exceção inesperada classifica-se como transitória: vai para a fila.
        // Se for um erro permanente (bug de serialização), a quarentena nova
        // apanha-o ao fim das tentativas — já não há perda silenciosa nem veneno.
        catch (Exception ex) { return (false, ex.Message, true, OutboxDeliveryStatus.RetryLater); }
    }

    /// <summary>
    /// Opt-in support upload: sends the tail of the local diag.log so we can
    /// debug customer issues. Anonymous (no auth) — the server caps size and
    /// stores it only for our analysis.
    /// </summary>
    public async Task<(bool ok, string message)> SendLogAsync(
        string logTail, string appVersion, string? deviceHint)
    {
        // A Cloud recusa log vazio ou acima de 200k — preparar aqui também
        // protege qualquer chamador que não tenha cortado o ficheiro antes.
        var log = IntakeRules.PrepareLogForUpload(logTail);
        if (log is null) return (false, L10n.T("log.log.none"));
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                appVersion,
                deviceHint,
                log,
            });
            using var res = await SendWithRetryAsync(() => new HttpRequestMessage(
                HttpMethod.Post, new Uri(BaseUri, "diag-logs"))
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            }, _fastAttempt);
            if (res.IsSuccessStatusCode)
                return (true, L10n.T("cloud.log.ok"));
            var body = await ReadBodyAsync(res);
            return (false, L10n.F("cloud.status", (int)res.StatusCode, body));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>
    /// Troca um código de emparelhamento por um token com scope "diag" — o
    /// PC de bancada fica com um token que só serve relatórios IA; se for
    /// comprometido não pode publicar a montra nem mexer no WhatsApp da loja.
    /// </summary>
    public async Task<(bool ok, string token, string shopName, string error)> RedeemPairingAsync(
        string code, CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                code = code.Trim().ToUpperInvariant(),
                scope = "diag",
                label = "oficinaos-diag",
            });
            using var res = await SendWithRetryAsync(() => new HttpRequestMessage(
                HttpMethod.Post, new Uri(BaseUri, "pairing/redeem"))
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            }, _fastAttempt, ct: ct);
            var body = await ReadBodyAsync(res, ct);
            if (!res.IsSuccessStatusCode)
            {
                if (body.Contains("INVALID_OR_EXPIRED_CODE"))
                    return (false, "", "", L10n.T("cloud.pair.badcode"));
                if (body.Contains("RATE_LIMITED"))
                    return (false, "", "", L10n.T("cloud.pair.rate"));
                return (false, "", "", L10n.F("cloud.status", (int)res.StatusCode, body));
            }
            using var doc = JsonDocument.Parse(body);
            // Defesa em profundidade: scope declarado na resposta tem de
            // ser "diag". Ausente (cloud antiga) aceitamos — ver IntakeRules.
            if (doc.RootElement.TryGetProperty("scope", out var sc))
            {
                var scope = sc.ValueKind == JsonValueKind.String ? sc.GetString() : "";
                if (IntakeRules.RedeemScopeError(scope) is { } bad)
                    return (false, "", "", L10n.F("cloud.pair.scope", bad));
            }
            var token = doc.RootElement.GetProperty("shopToken").GetString() ?? "";
            var shopName = doc.RootElement.TryGetProperty("shopName", out var s) ? s.GetString() ?? "" : "";
            return (true, token, shopName, "");
        }
        // Cancelado pelo chamador: sem mensagem de erro — quem fechou a janela
        // não precisa de ler que "a operação foi cancelada".
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, "", "", "");
        }
        catch (Exception ex) { return (false, "", "", ex.Message); }
    }

    /// <summary>
    /// Technician-facing: AI report via the shop's cloud token (Pro module
    /// ai-reports). O token vem das Opções (guardado cifrado) ou é pedido
    /// mascarado à vez — nunca fica em claro em ficheiros.
    /// </summary>
    public async Task<(bool ok, string reportOrError)> GenerateAiReportAsync(
        string shopToken, DeviceReport report, string lang = "pt", string? purpose = null)
    {
        var reply = await RequestAiReportAsync(shopToken, null, report, lang, purpose);
        return (reply.Ok, reply.Text);
    }

    /// <summary>Resposta a um pedido de análise. <c>Code</c> é o código de recusa da Cloud, se houve.</summary>
    public sealed record AiReply(bool Ok, string Text, string? Code = null);

    public enum AiOfferStatus { Active, Ended, Unreachable }

    /// <summary>Pergunta à Cloud se a oferta de Natal está aberta. Não envia dados nenhuns.</summary>
    public async Task<AiOfferStatus> GetAiOfferStatusAsync()
    {
        try
        {
            using var res = await SendWithRetryAsync(
                () => new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, "reports/diagnostic/offer")),
                _fastAttempt);
            // Só a própria Cloud pode dizer que acabou: um 403 de um proxy não é
            // resposta. 404 é uma Cloud sem oferta.
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return AiOfferStatus.Ended;
            if (!res.IsSuccessStatusCode) return AiOfferStatus.Unreachable;
            using var doc = JsonDocument.Parse(await ReadBodyAsync(res));
            return doc.RootElement.GetProperty("active").GetBoolean() ? AiOfferStatus.Active : AiOfferStatus.Ended;
        }
        catch (Exception) { return AiOfferStatus.Unreachable; }
    }

    /// <summary>Análise da oferta de Natal: sem conta nem código, só com o número aleatório da instalação.</summary>
    public Task<AiReply> GenerateOfferReportAsync(
        string installId, DeviceReport report, string lang = "pt", string? purpose = null) =>
        RequestAiReportAsync(null, installId, report, lang, purpose);

    /// <summary>Com token de loja vai pelo módulo Pro; sem ele, pela oferta.</summary>
    public async Task<AiReply> RequestAiReportAsync(
        string? shopToken, string? installId, DeviceReport report, string lang, string? purpose)
    {
        if (!IntakeRules.NotesWithinLimit(report.Notes))
            return new(false, L10n.F("err.notes.long", IntakeRules.NotesMaxLength));
        try
        {
            var json = Reports.ReportBuilder.ToCloudJson(report, lang, purpose);
            if (shopToken is null)
            {
                // Depois da redação: ela tomava o número por um identificador e mascarava-o.
                var payload = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
                payload["installId"] = installId;
                json = payload.ToJsonString();
            }
            // Cada chamada gasta uma geração paga: PaidOnce só repete quando o
            // pedido não chegou a sair (DNS/ligação/TLS).
            using var res = await SendWithRetryAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post,
                    new Uri(BaseUri, shopToken is null ? "reports/diagnostic/offer" : "reports/diagnostic"))
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                if (shopToken is not null)
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", shopToken);
                return req;
            }, _aiAttempt, RetryMode.PaidOnce);
            var body = await ReadBodyAsync(res);
            if (!res.IsSuccessStatusCode)
            {
                var code = ErrorCode(body);
                var key = code switch
                {
                    "OFFER_ENDED" => "cloud.offer.ended",
                    "OFFER_DAILY_LIMIT" => "cloud.offer.limit",
                    "OFFER_CROWDED" => "cloud.offer.crowded",
                    "AI_BUSY" => "cloud.ai.busy",
                    "AI_QUOTA" => "cloud.ai.quota",
                    _ => null,
                };
                return new(false, key is null ? L10n.F("cloud.ai.refused", code ?? $"{(int)res.StatusCode}") : L10n.T(key), code);
            }
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("report", out var text)
                && text.ValueKind == JsonValueKind.String
                    ? new(true, text.GetString()!)
                    : new(false, L10n.T("cloud.ai.busy"));
        }
        catch (TaskCanceledException)
        {
            return new(false, L10n.T("cloud.ai.timeout"));
        }
        catch (HttpRequestException) { return new(false, L10n.T("cloud.offline")); }
        catch (Exception ex) { return new(false, ex.Message); }
    }

    /// <summary>Código em <c>{"error":{"code":"…"}}</c>; null quando a resposta não tem essa forma.</summary>
    private static string? ErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
