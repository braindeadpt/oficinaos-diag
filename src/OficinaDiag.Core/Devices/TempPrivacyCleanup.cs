using System.IO;

namespace OficinaDiag.Devices;

/// <summary>
/// Limpeza de arranque dos artefactos temporários com PII. Os recolhedores
/// apagam os seus temporários em finally, mas um corte de energia/crash a
/// meio deixava bugreports e crash logs no temp por tempo indeterminado.
/// </summary>
public static class TempPrivacyCleanup
{
    public const string BugreportDirName = "oficinadiag-bugreport";
    public const string CrashDirPrefix = "oficinadiag-crash-";

    /// <summary>
    /// Apaga resíduos das recolhas anteriores. Best-effort por desenho: um
    /// ficheiro trancado pelo antivírus não pode impedir o arranque da app.
    /// </summary>
    public static void PurgeStartupResidues(string? tempRoot = null)
    {
        var root = tempRoot ?? Path.GetTempPath();
        try
        {
            var bugreport = Path.Combine(root, BugreportDirName);
            if (Directory.Exists(bugreport)) Directory.Delete(bugreport, recursive: true);
        }
        catch { /* limpeza best-effort — tenta de novo no próximo arranque */ }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, CrashDirPrefix + "*"))
            {
                // O globo do sistema operativo já limita o prefixo; a defesa
                // extra impede que um helper mal chamado apague outra árvore.
                var name = Path.GetFileName(dir);
                if (!name.StartsWith(CrashDirPrefix, StringComparison.Ordinal)) continue;
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
        catch { /* idem */ }
    }
}
