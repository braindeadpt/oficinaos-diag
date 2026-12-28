using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;

namespace OficinaDiag.Firmware;

public enum SamsungDownloadOutcome
{
    /// <summary>Os ficheiros estão no computador e passaram a verificação.</summary>
    Ready,
    Declined,
    NoSpace,
    /// <summary>Um ficheiro chegou estragado e foi apagado: a próxima tentativa volta a trazê-lo.</summary>
    Damaged,
    /// <summary>Parou a meio. O que já veio fica guardado e a próxima tentativa continua daí.</summary>
    Failed,
    /// <summary>O pacote oficial deste modelo não tem as partes que sabemos usar.</summary>
    Unsupported,
    Missing,
}

/// <summary>
/// Traz para o computador o sistema oficial de um Samsung e verifica-o. Não toca
/// no telemóvel. Vêm as duas versões da última parte, a que mantém os dados e a
/// que os apaga: qual se usa decide-se ao instalar, com o sim da pessoa.
/// </summary>
public sealed class SamsungDownload
{
    internal static readonly string[] Parts = ["BL", "AP", "CP", "HOME_CSC", "CSC"];

    // Uma ligação lenta leva horas; quem quiser desistir tem o botão Parar.
    private const int DownloadMs = 12 * 60 * 60 * 1000;
    private const int VerifyMs = 30 * 60 * 1000;

    // O tamanho total vem no ficheiro de controlo, depois da marca, da versão e da impressão digital.
    private const int TotalOffset = 8 + 4 + 16;

    private static readonly Regex Size = new(@"<BINARY_BYTE_SIZE>\s*<Data>(\d{1,12})</Data>", RegexOptions.CultureInvariant);
    private static readonly Regex Accepted = new(@"<Status>(S00|200)</Status>", RegexOptions.CultureInvariant);

    // Chave pública do protocolo oficial, a mesma da ferramenta que descarrega (ver a licença em tools/samloader).
    private static readonly byte[] RequestKey =
        [0x42, 0x2e, 0x73, 0x73, 0x36, 0x17, 0xae, 0x2b, 0x19, 0x89, 0x40, 0xfd, 0x4e, 0x32, 0xb0, 0xa5];

    private readonly string _exe;
    private readonly string _root;

    public SamsungDownload(string baseDir, string? root = null)
    {
        _exe = Path.Combine(baseDir, PackagePaths.SamsungToolRelativePath);
        _root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OficinaDiag", "systems");
        Run = (arguments, ms, ct) => ToolProcess.RunDetailed(_exe, arguments, ms, ct, Encoding.UTF8);
        FreeSpace = () => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_root))!).AvailableFreeSpace;
    }

    internal Func<IReadOnlyList<string>, int, CancellationToken, ToolProcessResult> Run { get; init; }
    internal Func<long> FreeSpace { get; init; }
    internal Func<HttpMessageHandler> Http { get; init; } = () => new HttpClientHandler();
    internal TimeSpan ProgressEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <param name="confirm">Recebe o tamanho em bytes. Sem o sim não se descarrega nada.</param>
    /// <param name="progress">Percentagem descarregada, ou null enquanto se verifica.</param>
    public async Task<SamsungDownloadOutcome> RunAsync(string model, string region, string version,
        Func<long, CancellationToken, Task<bool>> confirm, Action<int?> progress, CancellationToken ct)
    {
        if (Arguments(model, region, version, Folder(version, region)) is not { } arguments)
            return SamsungDownloadOutcome.Unsupported;
        if (!File.Exists(_exe)) return SamsungDownloadOutcome.Missing;

        var folder = Folder(version, region);
        if (Files(folder) is null)
        {
            if (await SizeAsync(model, region, version, ct) is not { } size) return SamsungDownloadOutcome.Failed;
            // Os ficheiros abertos ocupam mais do que o pacote que se descarrega.
            if (FreeSpace() + Stored(folder) < size * 2) return SamsungDownloadOutcome.NoSpace;
            if (!await confirm(size, ct)) return SamsungDownloadOutcome.Declined;

            var run = await WithProgressAsync(arguments, folder, progress, ct);
            if (run.ExitCode != 0)
            {
                var said = run.Stdout + run.Stderr;
                return said.Contains("not found in firmware archive", StringComparison.Ordinal) ? SamsungDownloadOutcome.Unsupported
                    : said.Contains("os error 112", StringComparison.Ordinal) ? SamsungDownloadOutcome.NoSpace
                    : SamsungDownloadOutcome.Failed;
            }
        }
        if (Files(folder) is not { } files) return SamsungDownloadOutcome.Unsupported;

        progress(null);
        var check = await Task.Run(() => Run(["verify-md5", .. files], VerifyMs, ct), CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (check.ExitCode == 0) return SamsungDownloadOutcome.Ready;
        var damaged = files.Where(f => check.Stderr.Contains($"verification failed for \"{f}\"", StringComparison.Ordinal)).ToList();
        foreach (var file in damaged) File.Delete(file);
        return damaged.Count > 0 ? SamsungDownloadOutcome.Damaged : SamsungDownloadOutcome.Failed;
    }

    internal string Folder(string version, string region) => Path.Combine(_root, version.Replace('/', '_') + "_" + region);

    /// <summary>Null quando algum valor não tem a forma certa: um valor estranho virava opção da ferramenta.</summary>
    internal static string[]? Arguments(string model, string region, string version, string folder) =>
        SamsungSystem.IsKnown(model, region, version)
            ? ["download", "--model", model, "--region", region, "--version", version,
                "--select", string.Join(',', Parts).ToLowerInvariant(), "--out-dir", folder]
            : null;

    /// <summary>Os ficheiros completos, pela ordem de <see cref="Parts"/>, ou null se falta algum.</summary>
    internal static string[]? Files(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        var files = Parts.Select(part => Directory.GetFiles(folder, part + "_*.tar.md5")
            .Where(f => f.EndsWith(".tar.md5", StringComparison.OrdinalIgnoreCase) && !File.Exists(f + ".part")).ToArray()).ToList();
        return files.All(f => f.Length == 1) ? files.Select(f => f[0]).ToArray() : null;
    }

    private static long Stored(string folder) =>
        Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles().Sum(f => f.Length) : 0;

    private async Task<ToolProcessResult> WithProgressAsync(
        string[] arguments, string folder, Action<int?> progress, CancellationToken ct)
    {
        var work = Task.Run(() => Run(arguments, DownloadMs, ct), CancellationToken.None);
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var shown = -1;
        while (await Task.WhenAny(work, Task.Delay(ProgressEvery, CancellationToken.None)) != work)
        {
            StayAwake();
            if (Percent(folder, totals) is not { } percent || percent <= shown) continue;
            shown = percent;
            progress(percent);
        }
        var run = await work;
        ct.ThrowIfCancellationRequested();
        return run;
    }

    /// <summary>A ferramenta só mostra o progresso numa consola: aqui mede-se pelo que já está no disco.</summary>
    internal static int? Percent(string folder, Dictionary<string, long> totals)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            long done = 0, total = 0;
            foreach (var part in Parts)
            {
                var name = Directory.GetFiles(folder, part + "_*").Select(f => f.EndsWith(".meta", StringComparison.Ordinal) ? f[..^5] : f)
                    .Select(f => f.EndsWith(".part", StringComparison.Ordinal) ? f[..^5] : f).FirstOrDefault();
                if (name is null) return null;
                var partial = new FileInfo(name + ".part");
                var length = partial.Exists ? partial.Length : new FileInfo(name).Length;
                if (partial.Exists && !totals.ContainsKey(name))
                {
                    if (!File.Exists(name + ".part.meta")) return null;
                    var control = File.ReadAllBytes(name + ".part.meta");
                    if (control.Length < TotalOffset + 8) return null;
                    totals[name] = BinaryPrimitives.ReadInt64LittleEndian(control.AsSpan(TotalOffset));
                }
                done += length;
                total += partial.Exists ? totals[name] : length;
            }
            return total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 99) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Apanhado a meio de uma escrita: mede-se na volta seguinte.
            return null;
        }
    }

    /// <summary>O tamanho do pacote oficial, sem começar a descarregá-lo. Só saem o modelo, o país e a versão.</summary>
    internal async Task<long?> SizeAsync(string model, string region, string version, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(Http()) { BaseAddress = new Uri("https://neofussvr.sslcs.cdngc.net/"), Timeout = TimeSpan.FromSeconds(30) };
            using var opened = await PostAsync(http, "NF_SmartDownloadGenerateNonce.do", "", "", ct);
            if (!opened.IsSuccessStatusCode || !opened.Headers.TryGetValues("nonce", out var values)
                || values.FirstOrDefault() is not { Length: > 0 } nonce) return null;
            using var answer = await PostAsync(http, "NF_SmartDownloadBinaryInform.do", nonce, SizeRequest(model, region, version, nonce), ct);
            if (!answer.IsSuccessStatusCode) return null;
            var text = await answer.Content.ReadAsStringAsync(ct);
            return Accepted.IsMatch(text) && Size.Match(text) is { Success: true } found
                && long.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture) is > 0 and var size ? size : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, string nonce, string body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
        request.Headers.TryAddWithoutValidation("User-Agent", "SMART 2.0");
        request.Headers.TryAddWithoutValidation("Authorization",
            $"FUS nonce=\"{nonce}\", signature=\"{(nonce.Length > 0 ? Sign(nonce) : "")}\", nc=\"\", type=\"\", realm=\"\", newauth=\"1\"");
        return await http.SendAsync(request, ct);
    }

    internal static string Sign(string nonce)
    {
        using var aes = Aes.Create();
        aes.Key = RequestKey;
        var block = Encoding.ASCII.GetBytes(nonce.PadRight(16, '0')[..16]);
        return Convert.ToHexStringLower(aes.EncryptEcb(block, PaddingMode.None));
    }

    internal static string SizeRequest(string model, string region, string version, string nonce)
    {
        var check = string.Concat(nonce.Select(c => version[c & 15]));
        return "<FUSMsg><FUSHdr><ProtoVer>1.0</ProtoVer><SessionID>0</SessionID><MsgID>1</MsgID></FUSHdr><FUSBody><Put><CmdID>1</CmdID>"
            + "<ACCESS_MODE><Data>1</Data></ACCESS_MODE><BINARY_NATURE><Data>1</Data></BINARY_NATURE><REQUEST_TYPE><Data>2</Data></REQUEST_TYPE>"
            + $"<LOGIC_CHECK><Data>{check}</Data></LOGIC_CHECK><BINARY_SW_VERSION><Data>{version}</Data></BINARY_SW_VERSION>"
            + $"<BINARY_LOCAL_CODE><Data>{region}</Data></BINARY_LOCAL_CODE><BINARY_MODEL_NAME><Data>{model}</Data></BINARY_MODEL_NAME></Put>"
            + "<Get><CmdID>2</CmdID><BINARY_SW_VERSION></BINARY_SW_VERSION></Get></FUSBody></FUSMsg>";
    }

    /// <summary>Adia a suspensão do computador: a descarga leva mais do que o tempo de descanso do Windows.</summary>
    internal static void StayAwake()
    {
        if (OperatingSystem.IsWindows()) _ = SetThreadExecutionState(1);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
