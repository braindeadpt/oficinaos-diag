using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O fixture é um ZIP mínimo assinado com uma chave descartável criada só para
/// estes testes. Não é a chave da Coruja nem da TV; o teste prova a leitura do
/// certificado no APK Signing Block e a falha fechada da cache/descarga.
/// </summary>
public sealed class ArtifactStoreTests
{
    private const string Url = "https://cloud.example.test/installs/install-teste/artifacts/coruja-apk?t=token-teste";
    private const string Sha256 = "03ff201f8a8358ee6f843abe5169ecf9f95184c08eac9e87f35330148c2d1417";
    private const string CertSha256 = "78e8cce088147c406dd89be528bdabef0e7b92f77093f56b21a3482e4089ed7c";

    [Fact]
    public async Task ArtefactoValido_EVerificadoAntesDoRenameEUsaCache()
    {
        using var dir = new TempDir();
        var bytes = FixtureBytes();
        var handler = new FakeHandler(bytes);
        using var store = new ArtifactStore(dir.FullName, handler);

        var path = await store.ResolveAsync(Entry());
        var cached = await store.ResolveAsync(Entry());

        Assert.Equal(path, cached);
        Assert.True(File.Exists(path));
        Assert.EndsWith(".apk", path, StringComparison.Ordinal);
        Assert.Equal(1, handler.Calls);
        Assert.Empty(Directory.GetFiles(dir.FullName, "*.tmp"));
    }

    [Fact]
    public async Task UrlNaoHttps_ERecusadaAntesDaDescarga()
    {
        using var dir = new TempDir();
        var handler = new FakeHandler(FixtureBytes());
        using var store = new ArtifactStore(dir.FullName, handler);
        var entry = Entry() with { Url = "http://cloud.example.test/app.apk" };

        var ex = await Assert.ThrowsAsync<ArtifactStoreException>(() => store.ResolveAsync(entry));
        Assert.Equal("url-not-https", ex.Reason);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task HashDiferente_ERecusadoENaoFicaEmCache()
    {
        using var dir = new TempDir();
        var handler = new FakeHandler(FixtureBytes());
        using var store = new ArtifactStore(dir.FullName, handler);
        var entry = Entry() with { Sha256 = new string('0', 64) };

        var ex = await Assert.ThrowsAsync<ArtifactStoreException>(() => store.ResolveAsync(entry));
        Assert.Equal("hash-mismatch", ex.Reason);
        Assert.Empty(Directory.GetFiles(dir.FullName, "*.apk"));
        Assert.Empty(Directory.GetFiles(dir.FullName, "*.tmp"));
    }

    [Fact]
    public async Task CertificadoDiferente_ERecusado()
    {
        using var dir = new TempDir();
        var handler = new FakeHandler(FixtureBytes());
        using var store = new ArtifactStore(dir.FullName, handler);
        var entry = Entry() with { ApkCertSha256 = new string('0', 64) };

        var ex = await Assert.ThrowsAsync<ArtifactStoreException>(() => store.ResolveAsync(entry));
        Assert.Equal("certificate-mismatch", ex.Reason);
        Assert.Empty(Directory.GetFiles(dir.FullName, "*.apk"));
    }

    [Fact]
    public async Task ApkSemBlocoV2OuV3_ERecusado()
    {
        using var dir = new TempDir();
        var unsigned = CreateUnsignedZip();
        var handler = new FakeHandler(unsigned);
        using var store = new ArtifactStore(dir.FullName, handler);
        var entry = Entry() with
        {
            Sha256 = Convert.ToHexString(SHA256.HashData(unsigned)).ToLowerInvariant(),
        };

        var ex = await Assert.ThrowsAsync<ArtifactStoreException>(() => store.ResolveAsync(entry));
        Assert.Equal("signing-block-missing", ex.Reason);
    }

    [Fact]
    public async Task ApkTruncado_ERecusadoSemExcecaoSolta()
    {
        using var dir = new TempDir();
        var truncated = FixtureBytes()[..200];
        var handler = new FakeHandler(truncated);
        using var store = new ArtifactStore(dir.FullName, handler);
        var entry = Entry() with
        {
            Sha256 = Convert.ToHexString(SHA256.HashData(truncated)).ToLowerInvariant(),
        };

        var ex = await Assert.ThrowsAsync<ArtifactStoreException>(() => store.ResolveAsync(entry));
        Assert.Equal("signing-block-missing", ex.Reason);
    }

    [Fact]
    public async Task CacheCorrompida_EApagadaEDescarregadaDeNovo()
    {
        using var dir = new TempDir();
        var bytes = FixtureBytes();
        var handler = new FakeHandler(bytes);
        using var store = new ArtifactStore(dir.FullName, handler);
        var entry = Entry();

        var path = await store.ResolveAsync(entry);
        Assert.Equal(1, handler.Calls);

        // Simula corrupção em disco na cache — a resolução seguinte tem de
        // recuperar descarregando de novo em vez de ficar presa em hash-mismatch.
        await File.WriteAllTextAsync(path, "ficheiro-corrompido");

        var recovered = await store.ResolveAsync(entry);
        Assert.Equal(path, recovered);
        Assert.Equal(2, handler.Calls);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(recovered));
    }

    [Fact]
    public void ApkSigningBlockComTamanhoExcessivo_DevolveNullSemOverflow()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.FullName, "oversized.apk");
        // Footer válido de APK Sig Block 42 declarando int.MaxValue bytes + EOCD a apontar para ele.
        var footer = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(footer, int.MaxValue);
        "APK Sig Block 42"u8.CopyTo(footer.AsSpan(8));
        var eocd = new byte[22];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(0, 4), 0x06054b50);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(16, 4), (uint)footer.Length);
        byte[] payload = [.. footer, .. eocd];
        File.WriteAllBytes(path, payload);

        Assert.Null(ApkSigningBlockReader.TryReadFirstSignerCertificate(path));
    }

    [Fact]
    public async Task AndroidInstall_NoMotor_ResolveArtefactoPeloArtifactStore()
    {
        using var artifactDir = new TempDir();
        using var execDir = new TempDir();
        var adb = Path.Combine(execDir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        string? installPath = null;
        var exec = new DeviceExec(adb, null, (_, args, _, _, _) =>
        {
            var line = string.Join(' ', args);
            if (line.Contains(" install ", StringComparison.Ordinal) || line.Contains(" install -r ", StringComparison.Ordinal))
                installPath = args[^1];
            return new ToolProcessResult("Success", "", 0, false, false, true);
        });
        var handler = new FakeHandler(FixtureBytes());
        using var store = new ArtifactStore(artifactDir.FullName, handler);
        var gate = new GateWithArtifact(Entry());
        var journal = new RecipeRunJournal(Path.Combine(execDir.FullName, "runs.jsonl"));
        var engine = new RecipeEngine(exec, gate, journal, new PresentProbe());
        var recipe = RecipeLoader.Load(InstallManifest);
        var request = new RecipeRunRequest
        {
            TargetSerial = "SERIALTESTE1",
            Model = "PixelTeste",
            Platform = RecipePlatform.Android,
            ArtifactResolver = store,
        };

        var result = await engine.RunAsync(recipe, request, new AlwaysConfirm());

        Assert.True(result.Success, result.Error);
        Assert.NotNull(installPath);
        Assert.True(File.Exists(installPath));
        Assert.Equal(1, handler.Calls);
    }

    private static RecipeArtifactEntry Entry() => new(
        "coruja-apk",
        Url,
        "1.0.0",
        Sha256,
        CertSha256);

    private static byte[] FixtureBytes() =>
        File.ReadAllBytes(Repo.Path("tests", "OficinaDiag.Tests", "Fixtures", "artifacts", "coruja-teste-assinado.apk"));

    private static byte[] CreateUnsignedZip()
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("classes.dex");
            using var writer = new BinaryWriter(entry.Open());
            writer.Write((byte)1);
        }
        return memory.ToArray();
    }

    private const string InstallManifest = """
    {
      "schemaVersion": 1,
      "id": "test.artifact.install",
      "version": "1.0.0",
      "product": "coruja",
      "platforms": ["android"],
      "profiles": [],
      "inputs": [],
      "prechecks": [],
      "steps": [
        {
          "action": "android.install",
          "params": { "artifactId": "coruja-apk" },
          "label": "maint.act.trim",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private sealed class TempDir : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("oficinadiag-artifacts-");
        public string FullName => _dir.FullName;
        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }

    private sealed class FakeHandler(byte[] bytes) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }
    }

    private sealed class GateWithArtifact(RecipeArtifactEntry entry) : ILicenseGate
    {
        public Task<LicenseClaim> ClaimAsync(Recipe recipe, string deviceKey, CancellationToken ct = default) =>
            Task.FromResult(new LicenseClaim("install-teste", null, [entry]));

        public Task CompleteAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
        public Task AbortAsync(LicenseClaim claim, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class PresentProbe : IRecipeDeviceProbe
    {
        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default) =>
            Task.FromResult<string?>(expectedTarget);
    }

    private sealed class AlwaysConfirm : IRecipeConfirmer
    {
        public Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

}
