using System.Runtime.CompilerServices;
using OficinaDiag.Log;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// Isolamento do log da app na suite (DG-FIX achado 10): antes de qualquer
/// teste carregar, o destino estático do <see cref="AppLog"/> é mudado para
/// uma pasta temporária — nenhum teste, por muito indirecto que seja o
/// caminho até ao <c>AppLog.Write</c>, toca em %APPDATA%\OficinaDiag\diag.log.
/// A pasta é apagada no fim do processo de testes.
/// </summary>
internal static class SuiteLogIsolation
{
    internal static string TempDir = null!;
    internal static string RealFilePath = null!;
    internal static bool RealFileExistedAtStart;
    internal static DateTime RealFileWriteTimeAtStart;
    internal static long RealFileLengthAtStart;
    internal static string? RealFileHashAtStart;

    internal static string HashFile(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    [ModuleInitializer]
    internal static void Initialize()
    {
        TempDir = Directory.CreateTempSubdirectory("oficinadiag-tests-log-").FullName;
        AppLog.RedirectTo(Path.Combine(TempDir, "diag.log"));

        // Estado do ficheiro real no arranque: a prova compara no fim —
        // mexer nele (mesmo apagá-lo) destruía dados do utilizador na máquina
        // de desenvolvimento, por isso a prova é de não-modificação.
        RealFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OficinaDiag", "diag.log");
        RealFileExistedAtStart = File.Exists(RealFilePath);
        if (RealFileExistedAtStart)
        {
            var info = new FileInfo(RealFilePath);
            RealFileWriteTimeAtStart = info.LastWriteTimeUtc;
            RealFileLengthAtStart = info.Length;
            RealFileHashAtStart = HashFile(RealFilePath);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            // A verificação a sério é AQUI, depois de todos os testes: o xUnit
            // corre classes em paralelo e por ordem arbitrária, por isso um
            // [Fact] com a mesma comparação podia passar antes de qualquer
            // escrita acontecer. Se a suite tocou no ficheiro real, o processo
            // de testes sai com código de erro mesmo com os testes verdes.
            try
            {
                var violado = RealFileExistedAtStart
                    ? !File.Exists(RealFilePath) || HashFile(RealFilePath) != RealFileHashAtStart
                    : File.Exists(RealFilePath);
                if (violado)
                {
                    Console.Error.WriteLine(
                        "FALHA DE ISOLAMENTO: a suite de testes modificou " + RealFilePath);
                    Environment.ExitCode = 1;
                }
            }
            catch { }
            try { Directory.Delete(TempDir, true); } catch { }
        };
    }
}

public sealed class SuiteLogIsolationTests
{
    [Fact]
    public void Suite_NaoUsaOCaminhoRealDoLog()
    {
        Assert.NotEqual(SuiteLogIsolation.RealFilePath, AppLog.FilePath);
        Assert.StartsWith(SuiteLogIsolation.TempDir, AppLog.FilePath, StringComparison.Ordinal);
    }

    [Fact]
    public void Suite_EscreveNaPastaTemporaria()
    {
        AppLog.Write("prova de isolamento da suite");
        Assert.True(File.Exists(AppLog.FilePath));
    }

    [Fact]
    public void Suite_NaoTocaNoFicheiroReal()
    {
        // Se o ficheiro real não existia no arranque, tem de continuar sem
        // existir; se existia, nem a data nem o tamanho podem ter mudado —
        // qualquer escrita da suite nele falha esta prova.
        if (!SuiteLogIsolation.RealFileExistedAtStart)
        {
            Assert.False(File.Exists(SuiteLogIsolation.RealFilePath),
                "a suite criou o diag.log real em %APPDATA%");
            return;
        }
        Assert.True(File.Exists(SuiteLogIsolation.RealFilePath));
        var info = new FileInfo(SuiteLogIsolation.RealFilePath);
        Assert.Equal(SuiteLogIsolation.RealFileWriteTimeAtStart, info.LastWriteTimeUtc);
        Assert.Equal(SuiteLogIsolation.RealFileLengthAtStart, info.Length);
        // Conteúdo byte a byte: data e tamanho iguais não apanham uma
        // escrita que reponha os mesmos bytes com o mesmo relógio.
        Assert.Equal(SuiteLogIsolation.RealFileHashAtStart,
            SuiteLogIsolation.HashFile(SuiteLogIsolation.RealFilePath));
    }
}
