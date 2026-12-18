using System.Net.Http;
using System.Text;
using System.Text.Json;
using OficinaDiag.Install;
using OficinaDiag.Recipes;

namespace OficinaDiag.Cloud;

public sealed partial class CloudClient
{
    public async Task<CloudInstallClaimResult> ClaimInstallAsync(
        string product,
        string deviceKey,
        string diagVersion,
        string? shopToken,
        string? voucher,
        CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                product,
                deviceKey,
                voucher = string.IsNullOrWhiteSpace(voucher) ? null : voucher,
                diagVersion,
            });
            using var res = await SendWithRetryAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "installs/claim"))
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                if (string.IsNullOrWhiteSpace(voucher) && !string.IsNullOrWhiteSpace(shopToken))
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", shopToken);
                return req;
            }, _fastAttempt, RetryMode.PaidOnce, ct);
            var body = await ReadBodyAsync(res, ct);
            if (!res.IsSuccessStatusCode)
                return new CloudInstallClaimResult(false, null, ParseCloudErrorCode(body), (int)res.StatusCode, body);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var recipeElement = root.GetProperty("recipe");
            var envelope = new SignedRecipeEnvelope(
                recipeElement.GetProperty("keyId").GetString() ?? "",
                recipeElement.GetProperty("manifest").GetString() ?? "",
                recipeElement.GetProperty("sig").GetString() ?? "");
            var artifacts = new List<RecipeArtifactEntry>();
            foreach (var artifact in root.GetProperty("artifacts").EnumerateArray())
            {
                artifacts.Add(new RecipeArtifactEntry(
                    artifact.GetProperty("id").GetString() ?? "",
                    artifact.GetProperty("url").GetString() ?? "",
                    artifact.GetProperty("version").GetString() ?? "",
                    artifact.GetProperty("sha256").GetString() ?? "",
                    artifact.GetProperty("apkCertSha256").GetString() ?? ""));
            }
            var installId = root.GetProperty("installId").GetString() ?? "";
            var expiresText = root.GetProperty("expiresAt").GetString() ?? "";
            var expires = DateTimeOffset.TryParse(expiresText, out var parsed)
                ? parsed
                : DateTimeOffset.UtcNow.AddMinutes(30);
            var free = root.TryGetProperty("free", out var freeElement) && freeElement.GetBoolean();
            var license = new LicenseClaim(installId, envelope, artifacts, free);
            return new CloudInstallClaimResult(true,
                new CorujaInstallClaim(license, expires, free, shopToken, voucher), null,
                (int)res.StatusCode, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CloudInstallClaimResult(false, null, "network", 0, ex.Message);
        }
    }

    public async Task<CloudInstallOperationResult> CompleteInstallAsync(
        string installId,
        string installedVersion,
        object? compat,
        string? shopToken,
        string? voucher,
        CancellationToken ct = default) =>
        await PostInstallOperationAsync(installId, "complete", new
        {
            result = "ok",
            installedVersion,
            voucher = string.IsNullOrWhiteSpace(voucher) ? null : voucher,
            compat,
        }, shopToken, voucher, ct).ConfigureAwait(false);

    public async Task<CloudInstallOperationResult> AbortInstallAsync(
        string installId,
        string? shopToken,
        string? voucher,
        CancellationToken ct = default) =>
        await PostInstallOperationAsync(installId, "abort", new
        {
            voucher = string.IsNullOrWhiteSpace(voucher) ? null : voucher,
        }, shopToken, voucher, ct).ConfigureAwait(false);

    private async Task<CloudInstallOperationResult> PostInstallOperationAsync(
        string installId,
        string operation,
        object bodyObject,
        string? shopToken,
        string? voucher,
        CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Serialize(bodyObject);
            using var res = await SendWithRetryAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post,
                    new Uri(BaseUri, $"installs/{Uri.EscapeDataString(installId)}/{operation}"))
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                if (string.IsNullOrWhiteSpace(voucher) && !string.IsNullOrWhiteSpace(shopToken))
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", shopToken);
                return req;
            }, _fastAttempt, operation == "abort" ? RetryMode.Idempotent : RetryMode.PaidOnce, ct);
            var body = await ReadBodyAsync(res, ct);
            return res.IsSuccessStatusCode
                ? new CloudInstallOperationResult(true, null, (int)res.StatusCode, "")
                : new CloudInstallOperationResult(false, ParseCloudErrorCode(body), (int)res.StatusCode, body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CloudInstallOperationResult(false, "network", 0, ex.Message);
        }
    }

    public async Task<(bool ok, CompatLookup? lookup, string error)> GetCompatAsync(
        string produto, string fabricante, string modelo, int sdk, CancellationToken ct = default)
    {
        try
        {
            var query = $"compat?produto={Uri.EscapeDataString(produto)}&fabricante={Uri.EscapeDataString(fabricante.ToLowerInvariant())}&modelo={Uri.EscapeDataString(modelo)}&sdk={sdk}";
            using var res = await SendWithRetryAsync(
                () => new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, query)),
                _fastAttempt, RetryMode.Idempotent, ct);
            var body = await ReadBodyAsync(res, ct);
            if (!res.IsSuccessStatusCode) return (false, null, body);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var problemas = root.TryGetProperty("problemasConhecidos", out var list)
                ? list.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : [];
            return (true, new CompatLookup(
                root.GetProperty("nivel").GetString() ?? "sem_dados",
                root.GetProperty("confirmadosOk").GetInt32(),
                root.GetProperty("instalados").GetInt32(),
                problemas), "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private static string? ParseCloudErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("code", out var code)
                ? code.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
