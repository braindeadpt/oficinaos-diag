using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OficinaDiag.Agent;

namespace OficinaDiag.Cloud;

/// <summary>O que identifica um trabalho do agente em todas as voltas.</summary>
public sealed record AgentJobRequest(
    string Goal,
    string? Product,
    string Profile,
    string Lang,
    IReadOnlyList<string> Tools,
    string? ShopToken = null,
    string? Voucher = null,
    string? InstallId = null,
    string? ComputerId = null);

public sealed partial class CloudClient
{
    /// <summary>
    /// Uma volta do agente. PaidOnce: só repete quando o pedido não chegou a sair.
    /// As mensagens chegam aqui já sem identificadores do aparelho.
    /// </summary>
    public async Task<AgentTurn> AgentTurnAsync(
        AgentJobRequest request, JsonArray messages, string? job, CancellationToken ct = default)
    {
        static AgentTurn Failed(string code) => new(false, "", [], null, code);
        try
        {
            var goal = new JsonObject { ["kind"] = request.Goal };
            if (request.Product is not null) goal["product"] = request.Product;
            var payload = new JsonObject
            {
                ["goal"] = goal,
                ["profile"] = request.Profile,
                ["lang"] = request.Lang,
                ["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)t!).ToArray()),
                ["messages"] = messages,
            };
            if (job is not null) payload["job"] = job;
            if (request.InstallId is not null) payload["installId"] = request.InstallId;
            if (request.Voucher is not null) payload["voucher"] = request.Voucher;
            else if (request.ShopToken is null && request.ComputerId is not null) payload["computerId"] = request.ComputerId;
            var json = payload.ToJsonString();

            using var res = await SendWithRetryAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "diag/agent"))
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                if (request.Voucher is null && request.ShopToken is not null)
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", request.ShopToken);
                return req;
            }, _aiAttempt, RetryMode.PaidOnce, ct);
            var body = await ReadBodyAsync(res, ct);
            if (!res.IsSuccessStatusCode) return Failed(ErrorCode(body) ?? "http_" + (int)res.StatusCode);

            var root = JsonNode.Parse(body)!.AsObject();
            var calls = root["calls"]!.AsArray().Select(c => new AgentCall(
                (string)c!["id"]!, (string)c["name"]!, c["args"]!.DeepClone().AsObject())).ToList();
            return new(true, (string?)root["text"] ?? "", calls, (string?)root["job"]);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return Failed("network");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or FormatException)
        {
            return Failed("AI_BAD_RESPONSE");
        }
    }
}
