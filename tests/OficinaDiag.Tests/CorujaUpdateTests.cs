using System.Net;
using System.Net.Http;
using System.Text.Json;
using OficinaDiag.Cloud;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Atualizar a Coruja: sem código, e só conta como feito o que se lê no telemóvel.</summary>
public sealed class CorujaUpdateTests
{
    private const string Owner = "Device Owner:\n    admin=ComponentInfo{pt.oficinaos.coruja/org.abueloos.os.AbueloDeviceAdminReceiver}\n";
    private static readonly string Installed = new('a', 64);
    private static readonly AppUpdate Next = new("https://exemplo.test/updates/1/apk?t=x", new string('b', 64), 12);

    private sealed class Phone
    {
        public int Code = 11;
        public bool HasCoruja = true;
        public bool Accepts = true;
        public bool LosesOwner;
        public string Hash = Installed;
        public readonly List<string> Commands = [];

        public Task<DeviceExecResult> Execute(DeviceCommand command, int ms, CancellationToken ct)
        {
            var line = string.Join(' ', command.Arguments);
            Commands.Add(line);
            if (line.StartsWith("install", StringComparison.Ordinal))
            {
                if (Accepts) Code = Next.VersionCode;
                return Task.FromResult(Out(Accepts ? "Success" : "Failure", Accepts ? 0 : 1));
            }
            if (line.Contains("sha256sum")) return Task.FromResult(Out(Hash + "  /data/app/base.apk"));
            if (line.Contains("device_policy")) return Task.FromResult(Out(LosesOwner && Code == 12 ? "" : Owner));
            return Task.FromResult(Out(!HasCoruja ? "" :
                $"  Package [pt.oficinaos.coruja] (1):\n    versionCode={Code} minSdk=28\n    versionName=3.{Code}.0\n"));
        }

        private static DeviceExecResult Out(string text, int exit = 0) =>
            new() { Started = true, Completed = true, ExitCode = exit, StandardOutput = text };
    }

    private static Task<CorujaUpdateResult> Run(Phone phone, AppUpdateCheck? check = null,
        Func<AppUpdate, CancellationToken, Task<string>>? download = null, Func<CancellationToken, Task<bool>>? confirm = null) =>
        CorujaUpdate.RunAsync(phone.Execute,
            (sha, _) => Task.FromResult(sha == Installed ? check ?? new(true, Next) : new(true, null)),
            download ?? ((_, _) => Task.FromResult(Path.Combine(Path.GetTempPath(), "coruja.apk"))), _ => { }, confirm, default);

    [Fact]
    public async Task VersaoNova_InstalaPorCima_ESoContaDepoisDeLida()
    {
        var phone = new Phone();
        var result = await Run(phone);
        Assert.Equal(new CorujaUpdateResult(CorujaUpdateOutcome.Updated, "3.12.0"), result);
        Assert.Contains(phone.Commands, c => c.StartsWith("install -r ", StringComparison.Ordinal));
        Assert.DoesNotContain(phone.Commands, c => c.Contains("uninstall"));
    }

    [Fact]
    public async Task NumaPergunta_SoInstalaComOSim_ESoPerguntaSeHouverVersaoNova()
    {
        var phone = new Phone();
        Assert.Equal(CorujaUpdateOutcome.Declined, (await Run(phone, confirm: _ => Task.FromResult(false))).Outcome);
        Assert.DoesNotContain(phone.Commands, c => c.StartsWith("install", StringComparison.Ordinal));
        Assert.Equal(CorujaUpdateOutcome.Updated, (await Run(phone, confirm: _ => Task.FromResult(true))).Outcome);
        Assert.Equal(CorujaUpdateOutcome.UpToDate, (await Run(new(), new(true, null),
            confirm: _ => throw new InvalidOperationException("não há nada para perguntar"))).Outcome);
    }

    [Fact]
    public async Task AoLerOTelemovel_DizQueCorujaLaEsta_SemMexer()
    {
        static Task<CorujaFound?> Find(Phone phone, AppUpdateCheck check) =>
            CorujaUpdate.FindAsync(phone.Execute, (_, _) => Task.FromResult(check), default);

        var phone = new Phone();
        Assert.Equal(new CorujaFound("3.11.0", true, true), await Find(phone, new(true, Next)));
        Assert.Equal(new CorujaFound("3.11.0", true, false), await Find(phone, new(true, null)));
        Assert.Equal(new CorujaFound("3.11.0", true, null), await Find(phone, new(false, null, "network")));
        Assert.Null(await Find(new Phone { HasCoruja = false }, new(true, Next)));
        // Sem conseguir ler o ficheiro, a versão instalada continua a ser verdade.
        Assert.Equal(new CorujaFound("3.11.0", true, null), await Find(new Phone { Hash = "" }, new(true, Next)));
        Assert.DoesNotContain(phone.Commands, c => c.StartsWith("install", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SemNadaMaisNovo_NaoMexe()
    {
        var phone = new Phone();
        Assert.Equal(new CorujaUpdateResult(CorujaUpdateOutcome.UpToDate, "3.11.0"), await Run(phone, new(true, null)));
        Assert.DoesNotContain(phone.Commands, c => c.StartsWith("install", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("network", CorujaUpdateOutcome.NoNetwork)]
    [InlineData("http_404", CorujaUpdateOutcome.ServerFailed)]
    [InlineData("rate_limited", CorujaUpdateOutcome.ServerFailed)]
    public async Task ServidorSemResposta_NaoPassaPorEstarEmDia(string code, CorujaUpdateOutcome expected)
    {
        var phone = new Phone();
        Assert.Equal(expected, (await Run(phone, new(false, null, code))).Outcome);
        Assert.DoesNotContain(phone.Commands, c => c.StartsWith("install", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CadaFalha_DizOQueFoi()
    {
        Assert.Equal(CorujaUpdateOutcome.NotInstalled, (await Run(new() { HasCoruja = false })).Outcome);
        Assert.Equal(CorujaUpdateOutcome.Unreadable, (await Run(new() { Hash = "sha256sum: not found" })).Outcome);
        Assert.Equal(CorujaUpdateOutcome.InstallFailed, (await Run(new() { Accepts = false })).Outcome);
        Assert.Equal(CorujaUpdateOutcome.NotConfirmed, (await Run(new() { LosesOwner = true })).Outcome);
        var phone = new Phone();
        Assert.Equal(CorujaUpdateOutcome.DownloadFailed, (await Run(phone, download: (_, _) =>
            throw new ArtifactStoreException("certificate-mismatch", "outro autor"))).Outcome);
        Assert.DoesNotContain(phone.Commands, c => c.StartsWith("install", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OPedido_LevaSoOFicheiroInstalado_EALigacaoFicaNoNossoServidor()
    {
        var server = new Server(JsonSerializer.Serialize(new
        {
            update = new { path = "/updates/abc/apk?t=x%3D", sha256 = Next.Sha256, size = 5, versionCode = 12 },
        }));
        var check = await Client(server).CheckAppUpdateAsync("coruja", Installed);
        Assert.Equal("http://127.0.0.1:1/updates/abc/apk?t=x%3D", check.Update?.Url);
        Assert.Equal(12, check.Update?.VersionCode);
        using var sent = JsonDocument.Parse(server.Sent);
        Assert.Equal(["product", "installed", "group"], sent.RootElement.EnumerateObject().Select(p => p.Name));

        Assert.Equal(new AppUpdateCheck(true, null), await Client(new Server("{\"update\":null}")).CheckAppUpdateAsync("coruja", Installed));
        foreach (var path in new[] { "//outro.test/apk", "https://outro.test/apk" })
            Assert.False((await Client(new Server(JsonSerializer.Serialize(new
            {
                update = new { path, sha256 = Next.Sha256, size = 5, versionCode = 12 },
            }))).CheckAppUpdateAsync("coruja", Installed)).Ok);
    }

    private sealed class Server(string body) : HttpMessageHandler
    {
        public string Sent = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private static CloudClient Client(HttpMessageHandler handler) =>
        new(new DiagConfig { CloudUrl = "http://127.0.0.1:1" }, new HttpMessageInvoker(handler),
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), _ => Task.CompletedTask);
}
