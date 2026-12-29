using System.Globalization;
using System.Net;
using System.Security.Cryptography;

namespace OficinaDiag.Install;

/// <summary>Um quadrado do mapa das ruas, já no computador.</summary>
public sealed record WalkMap(string Name, string LocalPath, string Sha256);

/// <summary>
/// Os mapas com que a Coruja mostra o caminho para casa sem internet: quadrados de 5 graus, com
/// dados do OpenStreetMap. Descarregam-se uma vez para o computador e servem para todos os
/// telemóveis da mesma zona. O pedido só diz o quadrado, nunca a morada nem o sítio da casa.
/// </summary>
public sealed class WalkMapStore(string? root = null, HttpMessageHandler? handler = null)
{
    /// <summary>A Coruja não manda ninguém a pé para mais longe do que isto.</summary>
    private const double ReachMeters = 5_000;
    private const long MaxBytes = 400L * 1024 * 1024;
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(60);
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string _root = root ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OficinaDiag", "maps");
    private readonly HttpClient _http = handler is null ? SharedHttp : new HttpClient(handler);

    /// <summary>O quadrado da casa primeiro, e os vizinhos a que se chega a pé.</summary>
    public static IReadOnlyList<string> Squares(double latitude, double longitude)
    {
        var up = ReachMeters / 111_000;
        var side = up / Math.Max(0.01, Math.Cos(latitude * Math.PI / 180));
        List<string> names = [Square(latitude, longitude)];
        foreach (var lat in new[] { latitude - up, latitude + up })
            foreach (var lon in new[] { longitude - side, longitude + side })
                if (Square(lat, lon) is var name && !names.Contains(name)) names.Add(name);
        return names;
    }

    private static string Square(double latitude, double longitude)
    {
        var x = (int)Math.Floor(longitude / 5) * 5;
        var y = (int)Math.Floor(latitude / 5) * 5;
        return string.Create(CultureInfo.InvariantCulture, $"{(x < 0 ? 'W' : 'E')}{Math.Abs(x)}_{(y < 0 ? 'S' : 'N')}{Math.Abs(y)}.rd5");
    }

    /// <summary>
    /// Os mapas para uma casa, descarregando o que faltar. Um vizinho que não existe é mar.
    /// Lança <see cref="HttpRequestException"/> ou <see cref="IOException"/> se o mapa da casa não vier.
    /// </summary>
    public async Task<IReadOnlyList<WalkMap>> GetAsync(double latitude, double longitude,
        Action<int?>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        List<WalkMap> maps = [];
        foreach (var (i, name) in Squares(latitude, longitude).Index())
        {
            var path = Path.Combine(_root, name);
            if (!File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > Fresh)
            {
                try
                {
                    if (!await DownloadAsync(name, path, progress, ct).ConfigureAwait(false))
                    {
                        if (i == 0) throw new HttpRequestException("não há mapa desta zona");
                        continue;
                    }
                }
                // Um mapa com meses serve melhor do que nenhum.
                catch (Exception ex) when (ex is HttpRequestException or IOException && File.Exists(path)) { }
            }
            await using var file = File.OpenRead(path);
            maps.Add(new(name, path, Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false))));
        }
        return maps;
    }

    private async Task<bool> DownloadAsync(string name, string path, Action<int?>? progress, CancellationToken ct)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var response = await _http.GetAsync("https://brouter.de/brouter/segments4/" + name,
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return false;
            response.EnsureSuccessStatusCode();
            // Sem o tamanho não se sabe se chegou inteiro.
            if (response.Content.Headers.ContentLength is not { } size || size is <= 0 or > MaxBytes)
                throw new IOException("tamanho do mapa inesperado");
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[128 * 1024];
                long done = 0;
                var shown = -1;
                while (true)
                {
                    // Uma ligação que morre a meio não pode prender a conversa para sempre.
                    using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stalled.CancelAfter(TimeSpan.FromSeconds(60));
                    int read;
                    try { read = await source.ReadAsync(buffer, stalled.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("a descarga do mapa parou"); }
                    if (read == 0) break;
                    done += read;
                    if (done > size) throw new IOException("mapa maior do que o anunciado");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if ((int)(done * 100 / size) is var percent && percent != shown) progress?.Invoke(shown = percent);
                }
                if (done != size) throw new IOException("o mapa não chegou inteiro");
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        finally
        {
            try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
