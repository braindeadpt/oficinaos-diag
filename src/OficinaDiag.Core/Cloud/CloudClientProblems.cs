using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace OficinaDiag.Cloud;

public sealed partial class CloudClient
{
    /// <summary>
    /// Entrega um relato. Um relato repetido não faz mal: o servidor junta os iguais.
    /// Só se desiste quando o servidor diz que o próprio relato não serve.
    /// </summary>
    public async Task<OutboxDeliveryStatus> SendProblemAsync(
        ProblemReport report, string computerId, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["appVersion"] = report.AppVersion,
            ["code"] = report.Code,
            ["computerId"] = computerId,
            ["detail"] = report.Detail,
            ["kind"] = report.Kind,
            ["program"] = report.Program,
        };
        if (report.Device is not null) payload["device"] = report.Device;
        var json = payload.ToJsonString();
        try
        {
            using var res = await SendWithRetryAsync(() => new HttpRequestMessage(
                HttpMethod.Post, new Uri(BaseUri, "diag/problems"))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }, _fastAttempt, RetryMode.Idempotent, ct);
            return res.IsSuccessStatusCode ? OutboxDeliveryStatus.Sent
                : (int)res.StatusCode is 400 or 413 ? OutboxDeliveryStatus.PermanentFailure
                : OutboxDeliveryStatus.RetryLater;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return OutboxDeliveryStatus.RetryLater;
        }
    }
}
