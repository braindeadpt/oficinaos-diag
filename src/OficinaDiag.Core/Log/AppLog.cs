using System.IO;
using System.Text;
using OficinaDiag.Security;

namespace OficinaDiag.Log;

/// <summary>
/// Append-only text log — every console line and every unhandled exception
/// lands here so crash reports survive the app. O caminho é do construtor: a
/// app usa %APPDATA%\OficinaDiag\diag.log, os testes um ficheiro temporário.
/// </summary>
public sealed class LogFile
{
    // Sem teto o log crescia para sempre — uploads de suporte iam cada vez
    // maiores e a cauda útil ficava enterrada. Acima de ~1 MB o ficheiro roda
    // para `diag.log.1` e o atual recomeça vazio: guarda-se sempre ~2 MB no
    // máximo (atual + anterior) e cada escrita fica O(linha), sem reescritas.
    public const long MaxBytes = 1_000_000;

    private readonly object _gate = new();

    public LogFile(string filePath)
    {
        FilePath = filePath;
        MigrarExistentes(filePath);
        MigrarExistentes(filePath + ".1");
    }

    public string FilePath { get; }

    public void Write(string line)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                RotateIfNeeded();
                File.AppendAllText(FilePath,
                    LocalProtectedText.Protect($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}") + Environment.NewLine);
            }
        }
        catch { /* logging nunca derruba a app */ }
    }

    /// <summary>
    /// Converte uma leitura do ficheiro para texto operacional. Linhas novas
    /// vêm protegidas em DPAPI; linhas antigas em claro passam sem conversão
    /// e entradas de outro utilizador/máquina são omitidas em vez de expor
    /// blobs inúteis no upload de suporte.
    /// </summary>
    public static string DecodeText(string stored)
    {
        var sb = new StringBuilder(stored.Length);
        foreach (var line in stored.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0) continue;
            var decoded = LocalProtectedText.Unprotect(trimmed);
            if (decoded is not null) sb.AppendLine(decoded);
        }
        return sb.ToString();
    }

    private static void MigrarExistentes(string filePath)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(filePath)) return;
        try
        {
            var lines = File.ReadAllLines(filePath);
            var changed = false;
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0 || LocalProtectedText.IsProtected(lines[i])) continue;
                lines[i] = LocalProtectedText.Protect(lines[i]);
                changed = true;
            }
            if (!changed) return;
            var tmp = filePath + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, filePath, true);
        }
        catch { /* logging nunca derruba a app */ }
    }

    private void RotateIfNeeded()
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists || info.Length <= MaxBytes) return;
        // Uma vez por ~1 MB de linhas: rename atómico em vez de copiar a cauda.
        File.Move(FilePath, FilePath + ".1", overwrite: true);
    }
}

/// <summary>Fachada estática do log da app sobre um único <see cref="LogFile"/>.</summary>
public static class AppLog
{
    private static LogFile _sink = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "OficinaDiag", "diag.log"));

    public static string FilePath => _sink.FilePath;

    public static void Write(string line) => _sink.Write(line);

    public static void Exception(string where, System.Exception ex) =>
        Write($"! {where}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    /// <summary>Testes: manda o log para um ficheiro temporário e devolve o anterior.</summary>
    internal static string RedirectTo(string filePath)
    {
        var previous = _sink.FilePath;
        _sink = new LogFile(filePath);
        return previous;
    }
}
