using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using OficinaDiag.Cloud;
using Xunit;

namespace OficinaDiag.Tests;

public class UpdateCheckerTests
{
    private const string Tag = "v0.2.0";
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData("https://github.com/braindeadpt/oficinaos-diag/releases/download/v0.2.0/oficinaos-diag-win-x64.zip")]
    [InlineData("https://github.com/braindeadpt/oficinaos-diag/releases/download/v0.2.0/SHA256SUMS.txt")]
    public void AcceptsPinnedPublisher(string url) => Assert.True(UpdateChecker.IsTrustedAssetUrl(url, Tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://github.com/braindeadpt/oficinaos-diag/releases/download/v0.2.0/x.zip")]            // não https
    [InlineData("https://evil.example/braindeadpt/oficinaos-diag/releases/download/v0.2.0/x.zip")]        // outro host
    [InlineData("https://github.com.evil.example/braindeadpt/oficinaos-diag/releases/download/v0.2.0/x.zip")]
    [InlineData("https://github.com/attacker/oficinaos-diag/releases/download/v0.2.0/x.zip")]            // outro owner
    [InlineData("https://github.com/braindeadpt/other/releases/download/v0.2.0/x.zip")]                  // outro repo
    [InlineData("https://github.com/braindeadpt/oficinaos-diag/releases/download/v0.1.0/x.zip")]         // outra tag
    [InlineData("https://github.com:8443/braindeadpt/oficinaos-diag/releases/download/v0.2.0/x.zip")]    // porta
    [InlineData("https://user@github.com/braindeadpt/oficinaos-diag/releases/download/v0.2.0/x.zip")]    // userinfo
    [InlineData("https://github.com/braindeadpt/oficinaos-diag/releases/download/v0.2.0/x.zip?a=b")]     // query
    [InlineData("https://github.com/braindeadpt/oficinaos-diag/raw/main/x.zip")]
    public void RejectsEverythingElse(string? url) => Assert.False(UpdateChecker.IsTrustedAssetUrl(url, Tag));

    // --- Assinatura das releases (EC P-256 sobre o SHA256SUMS) ---

    private static (string pubB64, string sigB64, byte[] sums) SignedFixture(string sumsText = "abc123  oficinaos-diag-win-x64.zip\n")
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sums = Encoding.UTF8.GetBytes(sumsText);
        var sig = ec.SignData(sums, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return (Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()),
                Convert.ToBase64String(sig), sums);
    }

    [Fact]
    public void AcceptsValidSignature()
    {
        var (pub, sig, sums) = SignedFixture();
        Assert.True(UpdateChecker.VerifySumsSignature(sums, sig, pub));
    }

    [Fact]
    public void RejectsTamperedChecksumFile()
    {
        var (pub, sig, _) = SignedFixture();
        var evil = Encoding.UTF8.GetBytes("deadbeef  oficinaos-diag-win-x64.zip\n");
        Assert.False(UpdateChecker.VerifySumsSignature(evil, sig, pub));
    }

    [Fact]
    public void RejectsSignatureFromWrongKey()
    {
        var (_, sig, sums) = SignedFixture();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var otherPub = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo());
        Assert.False(UpdateChecker.VerifySumsSignature(sums, sig, otherPub));
    }

    [Theory]
    [InlineData("not-base64!!!")]
    [InlineData("AAAA")]                 // curto demais para uma assinatura P1363
    [InlineData("")]                      // asset .sig vazio
    public void RejectsGarbageSignature(string sig) =>
        Assert.False(UpdateChecker.VerifySumsSignature(
            Encoding.UTF8.GetBytes("x"), sig, SignedFixture().pubB64));

    // --- Anti-downgrade: a linha "version x.y.z" assinada prende o conteúdo ao tag ---

    private static (string pubB64, string sigB64, byte[] sums) SignedSums(
        string version, string zipName = "oficinaos-diag-v0.3.0-win-x64.zip")
        => SignedFixture($"version {version}\nabc123  {zipName}\n");

    [Fact]
    public void AcceptsSignedSumsWithMatchingNewerVersion()
    {
        var (pub, sig, sums) = SignedSums("0.3.0");
        Assert.Null(UpdateChecker.ValidateSums(sums, sig, "v0.3.0", new Version(0, 2, 0), pub));
    }

    [Fact]
    public void RejectsSignedSumsWithMismatchedTag()
    {
        // SUMS assinado de uma release antiga republicado num tag mais alto —
        // a assinatura é válida, mas a versão assinada não bate no tag.
        var (pub, sig, sums) = SignedSums("0.2.0");
        Assert.NotNull(UpdateChecker.ValidateSums(sums, sig, "v0.9.9", new Version(0, 1, 0), pub));
    }

    [Theory]
    [InlineData("0.2.0")]  // igual à versão local — replay
    [InlineData("0.1.9")]  // mais antiga — downgrade assinado
    public void RejectsSignedSumsNotNewerThanLocal(string version)
    {
        var (pub, sig, sums) = SignedSums(version);
        Assert.NotNull(UpdateChecker.ValidateSums(sums, sig, $"v{version}", new Version(0, 2, 0), pub));
    }

    [Fact]
    public void RejectsSignedSumsWithoutVersionLine()
    {
        // SUMS antigo (pré-version) mesmo bem assinado não pode atualizar —
        // sem a linha assinada não há prova anti-downgrade.
        var (pub, sig, sums) = SignedFixture();
        Assert.NotNull(UpdateChecker.ValidateSums(sums, sig, "v9.9.9", new Version(0, 1, 0), pub));
    }

    [Fact]
    public void AcceptsSignedSumsWithCommitLine()
    {
        // Formato novo: linha "commit <sha-40>" entre version e ficheiros.
        // É metadado assinado — o updater ignora-a e valida na mesma.
        var (pub, sig, sums) = SignedFixture(
            "version 0.3.0\ncommit 0123456789abcdef0123456789abcdef01234567\nabc123  oficinaos-diag-v0.3.0-win-x64.zip\n");
        Assert.Null(UpdateChecker.ValidateSums(sums, sig, "v0.3.0", new Version(0, 2, 0), pub));
    }

    [Fact]
    public void CommitLineIsNotAFileEntry()
    {
        // A linha "commit <sha>" não pode ser confundida com a entrada do
        // zip — o pin do ficheiro continua a vir da linha de hash própria.
        var sums = Encoding.UTF8.GetBytes(
            "version 0.3.0\ncommit 0123456789abcdef0123456789abcdef01234567\nabc123  oficinaos-diag-v0.3.0-win-x64.zip\n");
        Assert.Equal("abc123", UpdateChecker.ExpectedHash(sums,
            "https://github.com/braindeadpt/oficinaos-diag/releases/download/v0.3.0/oficinaos-diag-v0.3.0-win-x64.zip"));
        // E um ficheiro que não consta do SUMS não arranja hash emprestado.
        Assert.Null(UpdateChecker.ExpectedHash(sums,
            "https://github.com/braindeadpt/oficinaos-diag/releases/download/v0.3.0/outro.zip"));
    }

    [Fact]
    public void RejectsValidVersionWithBadSignature()
    {
        // A ordem importa: versão válida + assinatura forjada → recusado.
        var (_, sig, sums) = SignedSums("0.3.0");
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var otherPub = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo());
        Assert.NotNull(UpdateChecker.ValidateSums(sums, sig, "v0.3.0", new Version(0, 2, 0), otherPub));
    }

    [Fact]
    public async Task FailedStagingDeletesWorkspaceButLauncherHandoffPreservesIt()
    {
        var zip = Encoding.UTF8.GetBytes("zip de prova");
        var hash = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        var (pub, sig, sums) = SignedFixture(
            $"version 9.9.9\n{hash}  oficinaos-diag-win-x64.zip\n");
        const string tag = "v9.9.9";
        var baseUrl = $"https://github.com/{UpdateChecker.TrustedOwner}/{UpdateChecker.TrustedRepo}" +
                      $"/releases/download/{tag}/";
        var info = new UpdateChecker.UpdateInfo(new Version(9, 9, 9), tag,
            baseUrl + "oficinaos-diag-win-x64.zip", baseUrl + "SHA256SUMS.txt",
            baseUrl + "SHA256SUMS.sig");
        var root = Path.Combine(Path.GetTempPath(), "oficinaos-updtest-" + Guid.NewGuid().ToString("N"));
        var appDir = Path.Combine(root, "app");
        Directory.CreateDirectory(appDir);
        var workspaces = new List<string>();
        var arranca = false;

        var pubOriginal = UpdateChecker.ChavePublicaDaRelease;
        var lerSumsOriginal = UpdateChecker.LerSums;
        var lerSigOriginal = UpdateChecker.LerSig;
        var abrirZipOriginal = UpdateChecker.AbrirZip;
        var workspaceOriginal = UpdateChecker.CriarWorkspaceAtualizacao;
        var arrancarOriginal = UpdateChecker.ArrancarAtualizador;
        try
        {
            UpdateChecker.ChavePublicaDaRelease = pub;
            UpdateChecker.LerSums = _ => Task.FromResult(sums);
            UpdateChecker.LerSig = _ => Task.FromResult(sig);
            UpdateChecker.AbrirZip = _ => Task.FromResult<Stream>(new MemoryStream(zip));
            UpdateChecker.CriarWorkspaceAtualizacao = () =>
            {
                var path = Path.Combine(root, "workspace-" + workspaces.Count);
                Directory.CreateDirectory(path);
                workspaces.Add(path);
                return path;
            };
            UpdateChecker.ArrancarAtualizador = _ => arranca;

            var (okFalha, msgFalha) = await UpdateChecker.DownloadAndStageAsync(
                info, appDir, new Version(0, 1, 0));
            Assert.False(okFalha);
            Assert.Contains("Não consegui arrancar", msgFalha);
            Assert.False(Directory.Exists(workspaces[0]));

            arranca = true;
            var (okEntregue, msgEntregue) = await UpdateChecker.DownloadAndStageAsync(
                info, appDir, new Version(0, 1, 0));
            Assert.True(okEntregue);
            Assert.Contains("A atualizar", msgEntregue);
            Assert.True(Directory.Exists(workspaces[1]));
            Assert.True(File.Exists(Path.Combine(workspaces[1], "update.ps1")));
        }
        finally
        {
            UpdateChecker.ChavePublicaDaRelease = pubOriginal;
            UpdateChecker.LerSums = lerSumsOriginal;
            UpdateChecker.LerSig = lerSigOriginal;
            UpdateChecker.AbrirZip = abrirZipOriginal;
            UpdateChecker.CriarWorkspaceAtualizacao = workspaceOriginal;
            UpdateChecker.ArrancarAtualizador = arrancarOriginal;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    // --- MSIX/Store e script de atualização atómica ---

    [Fact]
    public void IsPackagedAppIsFalseInUnpackagedRuns()
    {
        // Os testes correm sempre unpackaged (Linux/macOS/Windows CI): o
        // updater só se deve calar dentro de um pacote MSIX.
        Assert.False(UpdateChecker.IsPackagedApp());
    }

    [Fact]
    public void UpdateScriptWaitsForTheRealProcessAndFreesAdb()
    {
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\Apps\Diag", @"C:\Temp\diag-v0.3.0.zip",
            @"C:\Temp\diag-update.log", 4242, Hash);

        // O Sleep fixo deixava o exe bloqueado e o adb segurava os .exe.
        // A espera é pelo HANDLE do processo (WaitForExit, sem timeout): o
        // diálogo «a app reinicia já» pode ficar aberto o tempo que o
        // técnico demorar — um timeout avançava com a app viva, o /MIR
        // falhava nos ficheiros trancados e o relançamento morria no mutex
        // de instância única, deixando a app sem janela nenhuma.
        Assert.Contains("Get-Process -Id 4242", script);
        Assert.Contains("WaitForExit()", script);
        Assert.DoesNotContain("Wait-Process", script);
        Assert.DoesNotContain("Start-Sleep", script);
        Assert.Contains("kill-server", script);
        Assert.Contains("Stop-Process -Name adb,idevicediagnostics,idevicecrashreport", script);
    }

    [Fact]
    public void UpdateScriptExtractsToStagingBeforeTouchingTheAppDirectory()
    {
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\Apps\Diag", @"C:\Temp\diag.zip", @"C:\Temp\upd.log", 1, Hash);

        // Ordem obrigatória: extrair para staging e validar ANTES de copiar
        // para appDir — um tar falhado deixava a instalação híbrida.
        var extract = script.IndexOf("-xf $zip -C $stage", StringComparison.Ordinal);
        var copy = script.IndexOf("$stage $appDir /MIR", StringComparison.Ordinal);
        Assert.True(extract >= 0, "o script tem de extrair o zip para $stage");
        Assert.True(copy > extract, "a aplicação para appDir tem de vir depois da extração");

        // Windows real: com Git\usr\bin à frente de System32 no PATH, `tar` nu
        // é o GNU tar, que lê "C:" como host remoto e falha sempre — app em
        // loop de update silencioso. Só o tar do Windows, por caminho absoluto.
        Assert.Contains(
            @"& ""$env:SystemRoot\System32\tar.exe"" -xf $zip -C $stage", script);
        Assert.DoesNotMatch(@"(^|\s)tar\s", script);
        Assert.Contains("oficinaos-stage-v0.3.0-", script);
        Assert.Contains($"Test-Path (Join-Path $stage '{PackagePaths.AppExeName}')", script);
        Assert.Contains("$extractExit -ne 0", script);

        // TOCTOU: o hash assinado é embutido no script e re-verificado no
        // staged imediatamente antes do tar — mexer no zip entre download e
        // execução aborta antes de qualquer extração.
        var recheck = script.IndexOf("$sha.ComputeHash($fs)", StringComparison.Ordinal);
        Assert.True(recheck >= 0 && recheck < extract,
            "o staged tem de re-verificar o SHA256 antes de extrair");
        Assert.Contains("$actualHash -ne $expectedHash", script);
        Assert.Contains(Hash, script);
    }

    [Fact]
    public void UpdateScriptCopiesWithRobocopySoLongPathsSurvive()
    {
        // Incidente #62: Copy-Item do PS5.1 morre em >260 chars — dev builds
        // em bin\Release e pastas profundas falhavam sempre. Robocopy é a
        // ferramenta que lida com long paths; os exit codes <8 são sucesso.
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\Apps\Diag", @"C:\Temp\diag.zip", @"C:\Temp\upd.log", 1, Hash);

        Assert.DoesNotContain("Copy-Item", script);
        Assert.Contains(@"System32\robocopy.exe", script);
        Assert.Contains("/R:0 /W:0", script);   // sem isto um ficheiro trancado pendura o updater
        Assert.Contains("$LASTEXITCODE -ge 8", script);
        // Backup inteiro, aplicação em espelho e rollback em espelho.
        Assert.Contains("$appDir $bak /E", script);
        Assert.Contains("$stage $appDir /MIR", script);
        Assert.Contains("$bak $appDir /MIR", script);
    }

    [Fact]
    public void UpdateScriptExcludesAndCleansStaleBakLeftovers()
    {
        // O veneno do #62: `.bak-<guid>` dentro de appDir (resto de um updater
        // antigo) nunca era limpo — cada update futuro falhava igual. O
        // script limpa-os antes do backup e exclui-os de todas as cópias.
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\Apps\Diag", @"C:\Temp\diag.zip", @"C:\Temp\upd.log", 1, Hash);

        Assert.Contains("-like '*.bak-*'", script);
        Assert.Contains("/XD '*.bak-*'", script);
        // /XJ: um junction dentro de appDir não pode levar o /MIR a apagar
        // fora da árvore.
        Assert.Contains("/XJ", script);
    }

    [Fact]
    public void UpdateScriptPreservesPortableConfigOutsideTheMirror()
    {
        // Revisão do #62: o config portátil (tema, idioma, token Pro DPAPI,
        // identidade da loja — DiagConfig.cs) vive em appDir mas não vem no
        // zip. Sem /XF o /MIR purgava-o na aplicação e o rollback purgava-o
        // outra vez (é "extra" face ao backup, que também o exclui) — as
        // preferências e o emparelhamento Perdiam-se para sempre. O /XF tem
        // de estar nas TRÊS cópias: backup, aplicação e rollback.
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\Apps\Diag", @"C:\Temp\diag.zip", @"C:\Temp\upd.log", 1, Hash);

        var exclusoes = script.Split(
            "/XF 'oficinaos-diag.config.json'", StringSplitOptions.None).Length - 1;
        Assert.Equal(3, exclusoes);
    }

    [Fact]
    public void UpdateScriptKillsAdbOnlyAfterStagingValidationAndRestartsIt()
    {
        // Ordem revista no #62: matar o adb antes de validar o staging deixava
        // a app religada sem servidor quando a release era envenenada. O kill
        // passa a vir depois da extração+ZipSlip, e o start-server repõe-no
        // antes de cada relançamento que o tenha morto.
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\Apps\Diag", @"C:\Temp\diag.zip", @"C:\Temp\upd.log", 1, Hash);

        var extract = script.IndexOf("-xf $zip -C $stage", StringComparison.Ordinal);
        var kill = script.IndexOf("kill-server", StringComparison.Ordinal);
        Assert.True(extract >= 0 && kill > extract,
            "o adb só pode morrer depois de o staging extrair e validar");
        Assert.Contains("start-server", script);
    }

    [Fact]
    public void UpdateScriptEscapesSingleQuotesInPaths()
    {
        // Uma pasta com apóstrofo não pode fechar o literal nem injetar comandos.
        var script = UpdateChecker.BuildUpdateScript(
            "v0.3.0", @"C:\O'Brien\Diag", @"C:\Temp\z.zip", @"C:\Temp\l.log", 7, Hash);

        Assert.Contains(@"C:\O''Brien\Diag", script);
        Assert.DoesNotContain(@"C:\O'Brien\Diag", script);
    }

    [Fact]
    public void UpdateWorkspaceIsRandomAndPrivate()
    {
        var primeiro = UpdateChecker.CreateSecureUpdateWorkspace();
        var segundo = UpdateChecker.CreateSecureUpdateWorkspace();
        try
        {
            Assert.NotEqual(primeiro, segundo);
            Assert.StartsWith("oficinaos-update-", Path.GetFileName(primeiro));
            Assert.True(Directory.Exists(primeiro));
            Assert.True(Directory.Exists(segundo));
            if (OperatingSystem.IsWindows()) AssertWindowsWorkspaceAcl(primeiro);
        }
        finally
        {
            try { Directory.Delete(primeiro, true); } catch { }
            try { Directory.Delete(segundo, true); } catch { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AssertWindowsWorkspaceAcl(string path)
    {
        var current = WindowsIdentity.GetCurrent().User;
        var rules = new DirectoryInfo(path).GetAccessControl()
            .GetAccessRules(true, false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        var rule = Assert.Single(rules);
        Assert.Equal(current, rule.IdentityReference);
        Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
    }

    [Fact]
    public void EmbeddedPublicKeyIsWellFormed()
    {
        // A chave embutida tem de ser SPKI P-256 válida — uma string estragada
        // deixava o updater permanentemente incapaz de atualizar.
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(UpdateChecker.ReleaseSigningPublicKey), out var read);
        Assert.Equal(ec.ExportSubjectPublicKeyInfo().Length, read);
    }
}
