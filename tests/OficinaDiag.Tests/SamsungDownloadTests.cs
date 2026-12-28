using System.Net;
using System.Net.Http;
using OficinaDiag.Devices;
using OficinaDiag.Firmware;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>A descarga do sistema oficial: só com o sim, só as partes oficiais, e só vale depois de verificada.</summary>
public sealed class SamsungDownloadTests : IDisposable
{
    private const string Model = "SM-A105FN";
    private const string Version = "A105FNXXS9CWB1/A105FNOXM9CWB1/A105FNXXS9CWB1/A105FNXXS9CWB1";
    private const long Bytes = 3582635440;

    private readonly string _dir = Directory.CreateTempSubdirectory("diag-sistema-").FullName;
    private readonly List<string[]> _runs = [];
    private readonly List<int?> _progress = [];

    public SamsungDownloadTests()
    {
        var exe = Path.Combine(_dir, PackagePaths.SamsungToolRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Folder => Path.Combine(_dir, "systems", Version.Replace('/', '_') + "_TPH");

    private static ToolProcessResult Exit(int code, string error = "") => new("", error, code, false, false, true);

    private void WriteFiles()
    {
        Directory.CreateDirectory(Folder);
        foreach (var part in SamsungDownload.Parts) File.WriteAllText(Path.Combine(Folder, part + "_X.tar.md5"), "x");
    }

    private SamsungDownload Download(Func<string[], ToolProcessResult>? run = null, long free = 100_000_000_000, string? answer = null) =>
        new(_dir, Path.Combine(_dir, "systems"))
        {
            FreeSpace = () => free,
            Http = () => new Server(answer ?? $"<FUSMsg><FUSBody><Results><Status>S00</Status></Results><Put><BINARY_BYTE_SIZE><Data>{Bytes}</Data></BINARY_BYTE_SIZE></Put></FUSBody></FUSMsg>"),
            Run = (arguments, _, _) =>
            {
                _runs.Add([.. arguments]);
                if (run is not null) return run([.. arguments]);
                if (arguments[0] == "download") WriteFiles();
                return Exit(0);
            },
        };

    private Task<SamsungDownloadOutcome> Go(SamsungDownload download, bool yes = true, Action<long>? asked = null, CancellationToken ct = default) =>
        download.RunAsync(Model, "TPH", Version, (size, _) => { asked?.Invoke(size); return Task.FromResult(yes); }, _progress.Add, ct);

    [Fact]
    public async Task DizOTamanho_Descarrega_EVerificaOsFicheirosTodos()
    {
        long size = 0;
        Assert.Equal(SamsungDownloadOutcome.Ready, await Go(Download(), asked: s => size = s));
        Assert.Equal(Bytes, size);
        Assert.Equal(["download", "verify-md5"], _runs.Select(r => r[0]));
        Assert.Equal(6, _runs[1].Length);
        Assert.Null(_progress[^1]);
    }

    [Fact]
    public async Task SemOSim_NaoCorreNada()
    {
        Assert.Equal(SamsungDownloadOutcome.Declined, await Go(Download(), yes: false));
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task SemEspaco_NemPergunta()
    {
        Assert.Equal(SamsungDownloadOutcome.NoSpace, await Go(Download(free: Bytes), asked: _ => Assert.Fail("não havia espaço")));
        Assert.Empty(_runs);
    }

    [Theory]
    [InlineData("<Status>F01</Status><BINARY_BYTE_SIZE><Data>10</Data></BINARY_BYTE_SIZE>")]
    [InlineData("<Status>S00</Status>")]
    [InlineData("")]
    public async Task SemTamanho_NaoDescarregaAsCegas(string answer)
    {
        Assert.Equal(SamsungDownloadOutcome.Failed, await Go(Download(answer: answer)));
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task JaDescarregado_SoVerifica_ENaoPerguntaOutraVez()
    {
        WriteFiles();
        Assert.Equal(SamsungDownloadOutcome.Ready, await Go(Download(), asked: _ => Assert.Fail("já cá estava")));
        Assert.Equal("verify-md5", Assert.Single(_runs)[0]);
    }

    [Fact]
    public async Task FicheiroEstragado_ApagaSoEsse_ENaoFicaPronto()
    {
        WriteFiles();
        var bad = Path.Combine(Folder, "AP_X.tar.md5");
        Assert.Equal(SamsungDownloadOutcome.Damaged,
            await Go(Download(_ => Exit(1, $"ERROR: MD5 verification failed for \"{bad}\": mismatch"))));
        Assert.False(File.Exists(bad));
        Assert.Equal(4, Directory.GetFiles(Folder).Length);
    }

    [Theory]
    [InlineData("Component 'cp' not found in firmware archive (available: ap)", SamsungDownloadOutcome.Unsupported)]
    [InlineData("There is not enough space on the disk. (os error 112)", SamsungDownloadOutcome.NoSpace)]
    [InlineData("Download failed: connection reset", SamsungDownloadOutcome.Failed)]
    public async Task DescargaFalhada_DizPorque(string error, SamsungDownloadOutcome expected) =>
        Assert.Equal(expected, await Go(Download(_ => Exit(1, error))));

    [Fact]
    public async Task Parar_NaoApagaOQueJaVeio()
    {
        using var stop = new CancellationTokenSource();
        var download = Download(_ =>
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "AP_X.tar.md5.part"), "meio");
            stop.Cancel();
            return new("", "", null, false, true, true);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Go(download, ct: stop.Token));
        Assert.True(File.Exists(Path.Combine(Folder, "AP_X.tar.md5.part")));
        Assert.Null(SamsungDownload.Files(Folder));
    }

    [Fact]
    public void SoPedeAsPartesOficiais_ENadaQueSalteVerificacoes()
    {
        var arguments = SamsungDownload.Arguments(Model, "TPH", Version, "pasta")!;
        Assert.Equal("bl,ap,cp,home_csc,csc", arguments[Array.IndexOf(arguments, "--select") + 1]);
        Assert.DoesNotContain(arguments, a => a is "--force" or "-f" or "--no-extract" || a.Contains("userdata") || a.Contains("erase"));
        Assert.Null(SamsungDownload.Arguments("--force", "TPH", Version, "pasta"));
        Assert.Null(SamsungDownload.Arguments(Model, "-f1", Version, "pasta"));
        Assert.Null(SamsungDownload.Arguments(Model, "TPH", "../../fora/x", "pasta"));
    }

    [Fact]
    public void Progresso_SomaOQueEstaNoDisco_ECalaSeSemTotal()
    {
        Directory.CreateDirectory(Folder);
        void Part(string part, int length, long? total)
        {
            var name = Path.Combine(Folder, part + "_X.tar.md5");
            if (total is not { } all) { File.WriteAllBytes(name, new byte[length]); return; }
            File.WriteAllBytes(name + ".part", new byte[length]);
            File.WriteAllBytes(name + ".part.meta", [.. new byte[28], .. BitConverter.GetBytes(all), 1]);
        }
        Part("BL", 100, null);
        Part("CP", 100, null);
        Part("AP", 200, 700);
        Part("CSC", 0, null);
        Assert.Null(SamsungDownload.Percent(Folder, []));
        Part("HOME_CSC", 50, 100);
        Assert.Equal(45, SamsungDownload.Percent(Folder, []));
        File.Delete(Path.Combine(Folder, "AP_X.tar.md5.part.meta"));
        Assert.Null(SamsungDownload.Percent(Folder, []));
    }

    [Fact]
    public void PedidoDoTamanho_AssinaENaoLevaMaisNada()
    {
        Assert.Equal("9159257d74aa2c8f8992be382ea41063", SamsungDownload.Sign("NONCE12345678900"));
        Assert.Contains($"<LOGIC_CHECK><Data>{Version[0]}{Version[1]}{Version[15]}</Data>",
            SamsungDownload.SizeRequest(Model, "TPH", Version, "01O"));
    }

    private sealed class Server(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            reply.Headers.Add("nonce", "NONCE12345678900");
            return Task.FromResult(reply);
        }
    }
}
