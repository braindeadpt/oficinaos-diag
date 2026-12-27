using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OficinaDiag.Cloud;

public sealed record AppUpdate(string Url, string Sha256, int VersionCode);

/// <summary><see cref="Update"/> null com <see cref="Ok"/> verdadeiro quer dizer que não há nada mais novo.</summary>
public sealed record AppUpdateCheck(bool Ok, AppUpdate? Update, string? ErrorCode = null);

public sealed partial class CloudClient
{
    /// <summary>
    /// Pergunta se há versão mais nova para o ficheiro instalado. Não gasta
    /// código nem IA e não leva nada que identifique o telemóvel.
    /// </summary>
    public async Task<AppUpdateCheck> CheckAppUpdateAsync(string product, string installedSha256, CancellationToken ct = default)
    {
        try
        {
            // Grupo 0: quem pede à mão recebe qualquer versão que já esteja a sair.
            var payload = JsonSerializer.Serialize(new { product, installed = installedSha256, group = 0 });
            using var res = await SendWithRetryAsync(() => new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "updates/check"))
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            }, _fastAttempt, RetryMode.Idempotent, ct);
            var body = await ReadBodyAsync(res, ct);
            if (!res.IsSuccessStatusCode) return new(false, null, ErrorCode(body) ?? "http_" + (int)res.StatusCode);
            using var doc = JsonDocument.Parse(body);
            var update = doc.RootElement.GetProperty("update");
            if (update.ValueKind == JsonValueKind.Null) return new(true, null);
            var sha = update.GetProperty("sha256").GetString() ?? "";
            var path = update.GetProperty("path").GetString() ?? "";
            if (!Regex.IsMatch(sha, @"\A[0-9a-f]{64}\z") || !path.StartsWith("/updates/", StringComparison.Ordinal))
                return new(false, null, "bad_response");
            return new(true, new(new Uri(BaseUri, path).AbsoluteUri, sha, update.GetProperty("versionCode").GetInt32()));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return new(false, null, "network");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return new(false, null, "bad_response");
        }
    }
}
