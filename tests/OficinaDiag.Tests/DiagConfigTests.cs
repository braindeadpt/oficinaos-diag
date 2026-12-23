using System.Text.Json;
using OficinaDiag.Cloud;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// U3: o diag só aceita o código de emparelhamento — tokens "full" antigos
/// guardados no config são apagados no Load() e nunca voltam a ser usados.
/// DPAPI (ProtectedData) só existe em Windows — os testes aqui não tocam
/// em Protect/Unprotect, por isso correm em Linux/macOS também.
/// </summary>
[Collection(SerialCollection.Name)]
public class DiagConfigTests : IDisposable
{
    // Raiz própria por teste, como o `AppLogTests` faz com o `diag.log`.
    // Antes, o config ia para o bin do projeto — duas suites em paralelo
    // apagavam/liam o mesmo ficheiro e esta classe falhava por causa disso.
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"config-{Guid.NewGuid():N}");
    private readonly string _anterior;

    public DiagConfigTests()
    {
        Directory.CreateDirectory(_dir);
        _anterior = DiagConfig.RedirectTo(_dir);
    }

    private string ConfigPath => Path.Combine(_dir, "oficinaos-diag.config.json");

    public void Dispose()
    {
        DiagConfig.RedirectTo(_anterior);
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private void WriteConfig(object cfg) =>
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg));

    [Theory]
    // Loopback — o servidor Cloud de testes local é permitido em http://
    [InlineData("http://localhost:8080", false)]
    [InlineData("http://127.0.0.1:8080", false)]
    [InlineData("http://127.10.20.30:8080", false)] // todo o 127/8 é loopback
    [InlineData("http://[::1]:8080", false)]        // Uri.Host devolve "[::1]" com parênteses
    // Qualquer destino fora de loopback: token + PII em claro — recusado
    [InlineData("http://192.168.1.50:8080", true)]
    [InlineData("http://10.0.0.9", true)]
    [InlineData("http://cloud.oficinaos.app", true)]
    // https nunca é inseguro para esta verificação
    [InlineData("https://cloud.oficinaos.app", false)]
    public void IsInsecureUrl_LoopbackPermitido_InternetRecusada(string url, bool esperado)
    {
        Assert.Equal(esperado, DiagConfig.IsInsecureUrl(new Uri(url)));
    }

    [Fact]
    public void Load_WipesLegacyTokenWithoutScope()
    {
        // Config de antes dos scopes: token completo da loja em DPAPI.
        WriteConfig(new { CloudUrl = "https://cloud.oficinaos.app", ShopTokenProtected = "Zm9v" });
        var cfg = DiagConfig.Load();
        Assert.Null(cfg.ShopTokenProtected);
        Assert.Null(cfg.ShopTokenScope);
        Assert.True(cfg.LegacyTokenWiped);
    }

    [Fact]
    public void Load_WipesTokenWithForeignScope()
    {
        // Um scope desconhecido não é "diag" — fora com ele.
        WriteConfig(new { CloudUrl = "https://cloud.oficinaos.app", ShopTokenProtected = "Zm9v", ShopTokenScope = "full" });
        var cfg = DiagConfig.Load();
        Assert.Null(cfg.ShopTokenProtected);
        Assert.True(cfg.LegacyTokenWiped);
    }

    [Fact]
    public void Load_KeepsScopedDiagToken()
    {
        WriteConfig(new { CloudUrl = "https://cloud.oficinaos.app", ShopTokenProtected = "Zm9v", ShopTokenScope = "diag" });
        var cfg = DiagConfig.Load();
        Assert.Equal("Zm9v", cfg.ShopTokenProtected);
        Assert.Equal("diag", cfg.ShopTokenScope);
        Assert.False(cfg.LegacyTokenWiped);
    }

    [Fact]
    public void Load_NoToken_NoWipeFlag()
    {
        WriteConfig(new { CloudUrl = "https://cloud.oficinaos.app" });
        var cfg = DiagConfig.Load();
        Assert.Null(cfg.ShopTokenProtected);
        Assert.False(cfg.LegacyTokenWiped);
    }

    [Fact]
    public void AttendantName_SobreviveAoSaveLoad()
    {
        var cfg = new DiagConfig { AttendantName = "Marina" };
        cfg.Save();
        Assert.Equal("Marina", DiagConfig.Load().AttendantName);
    }

    [Fact]
    public void CaixaDaJanela_SobreviveAoSaveLoad()
    {
        var cfg = new DiagConfig
        {
            WindowWidth = 1111.5,
            WindowHeight = 722.25,
            WindowLeft = 120,
            WindowTop = 80,
            WindowMaximized = true,
        };
        cfg.Save();
        var lido = DiagConfig.Load();
        Assert.Equal(1111.5, lido.WindowWidth);
        Assert.Equal(722.25, lido.WindowHeight);
        Assert.Equal(120, lido.WindowLeft);
        Assert.Equal(80, lido.WindowTop);
        Assert.True(lido.WindowMaximized);
    }

    [Theory]
    [InlineData("ABCD-1234", true)]
    [InlineData("5axu-69v4", true)]   // case-insensitive — quem escreve em minúsculas não falha
    [InlineData("abcd -1234", false)]
    [InlineData("ABCD1234", false)]   // sem o hífen
    [InlineData("ABCDE-1234", false)]
    [InlineData("EtvuTth8P2yqRkK9z_RP9orwTbXvcL2WikpVLOpCmKI", false)]  // token completo → recusado
    [InlineData("", false)]
    public void IsPairingCode_OnlyAcceptsCodeShape(string input, bool expected) =>
        Assert.Equal(expected, IntakeRules.IsPairingCode(input));

    [Fact]
    public void Load_PrefereAppDataQuandoPortableEhSoDeLeitura()
    {
        var appDataFile = Path.Combine(_dir, "appdata", "oficinaos-diag.config.json");
        var anteriorAppData = DiagConfig.RedirectAppDataTo(appDataFile);
        try
        {
            WriteConfig(new { CloudUrl = "https://cloud.oficinaos.app", AttendantName = "Antigo" });
            File.SetAttributes(ConfigPath, File.GetAttributes(ConfigPath) | FileAttributes.ReadOnly);

            new DiagConfig { AttendantName = "Novo" }.Save();

            Assert.True(File.Exists(appDataFile));
            Assert.Equal("Novo", DiagConfig.Load().AttendantName);
        }
        finally
        {
            if (File.Exists(ConfigPath))
                File.SetAttributes(ConfigPath, FileAttributes.Normal);
            DiagConfig.RedirectAppDataTo(anteriorAppData);
        }
    }

    [Fact]
    public void PerfilSobreviveAoMudarDePastaDeBuild()
    {
        var buildA = Path.Combine(_dir, "build-a");
        var buildB = Path.Combine(_dir, "build-b");
        var appDataFile = Path.Combine(_dir, "appdata", "oficinaos-diag.config.json");
        Directory.CreateDirectory(buildA);
        Directory.CreateDirectory(buildB);

        new DiagConfig { Profile = "tecnico", Language = "en" }
            .SaveTo(buildA, appDataFile, forcePortableRoot: false);

        Assert.True(File.Exists(appDataFile));
        Assert.False(File.Exists(Path.Combine(buildA, "oficinaos-diag.config.json")));

        var loaded = DiagConfig.LoadFrom(buildB, appDataFile, forcePortableRoot: false);
        Assert.Equal("tecnico", loaded.Profile);
        Assert.Equal("en", loaded.Language);
    }

    [Fact]
    public void ConfigPortatilExistenteContinuaEmModoPortatil()
    {
        var penDir = Path.Combine(_dir, "pen");
        var appDataFile = Path.Combine(_dir, "appdata", "oficinaos-diag.config.json");
        Directory.CreateDirectory(penDir);
        var portableFile = Path.Combine(penDir, "oficinaos-diag.config.json");
        File.WriteAllText(portableFile, "{}");

        new DiagConfig { Profile = "balcao", ShopName = "Loja Pen" }
            .SaveTo(penDir, appDataFile, forcePortableRoot: false);

        Assert.False(File.Exists(appDataFile));
        var loaded = DiagConfig.LoadFrom(penDir, appDataFile, forcePortableRoot: false);
        Assert.Equal("balcao", loaded.Profile);
        Assert.Equal("Loja Pen", loaded.ShopName);
    }

    [Fact]
    public void RootPorOmissao_NaoContaComoRedirecionado()
    {
        var prevEnv = Environment.GetEnvironmentVariable("OFICINAOS_CONFIG_DIR");
        var prevRoot = DiagConfig.RedirectTo(AppContext.BaseDirectory);
        try
        {
            Environment.SetEnvironmentVariable("OFICINAOS_CONFIG_DIR", null);
            Assert.False(DiagConfig.IsRootRedirected);

            // Mesmo diretório sem separador final também não conta como redirecionado.
            var semBarra = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            DiagConfig.RedirectTo(semBarra);
            Assert.False(DiagConfig.IsRootRedirected);

            // Com diretório distinto, já conta como redirecionado.
            DiagConfig.RedirectTo(_dir);
            Assert.True(DiagConfig.IsRootRedirected);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OFICINAOS_CONFIG_DIR", prevEnv);
            DiagConfig.RedirectTo(prevRoot);
        }
    }
}
