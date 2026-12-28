using System.Formats.Tar;
using OficinaDiag.Devices;

namespace OficinaDiag.Firmware;

public enum SamsungInstallStep { EnteringDownloadMode, Checking, Installing, Starting }

/// <param name="Minutes">Há quantos minutos dura o passo.</param>
/// <param name="Part">A parte que se está a gravar, de 1 a 4, ou 0 fora da gravação.</param>
/// <param name="Percent">Medida, ou null quando não se consegue saber.</param>
/// <param name="NeedsPermission">Já arrancou e espera que a pessoa aceite outra vez a depuração USB.</param>
public sealed record SamsungInstallProgress(
    SamsungInstallStep Step, int Minutes = 0, int Part = 0, int? Percent = null, bool NeedsPermission = false);

/// <summary>
/// Diz em que ponto vai a instalação. A ferramenta só mostra percentagens numa consola, por isso
/// mede-se quanto ela já leu dos ficheiros: primeiro lê-os todos para os verificar e, depois de
/// abrir a sessão com o telemóvel, volta a lê-los pela mesma ordem para os gravar
/// (medido num SM-A105FN: 4,04 GB a verificar; a gravar, 3,7 GB ao apagar tudo e 2,5 GB ao manter os dados).
/// </summary>
internal sealed class SamsungInstallMeter(long[] files, long[] images, Func<long> clock)
{
    /// <summary>Tempo sem sinal de vida antes de se começar a gravar. Aí parar não estraga nada.</summary>
    internal const int StuckMs = 60_000;

    private long _writingFrom = -1;
    private long _lastRead = -1;
    private int _lastLength = -1;
    private long _movedAt;

    public SamsungInstallProgress Now { get; private set; } = new(SamsungInstallStep.Checking);

    internal static bool HasSession(string? output) => output?.Contains("Beginning session", StringComparison.Ordinal) == true;

    /// <summary>Falso quando encravou antes de gravar: a ferramenta pode ser parada.</summary>
    public bool Read(ToolPulse pulse)
    {
        if (HasSession(pulse.Output))
        {
            if (_writingFrom < 0) _writingFrom = pulse.BytesRead;
            Now = Writing(pulse.BytesRead);
            // Daqui para a frente nunca se corta, por mais tempo que leve.
            return true;
        }
        Now = new(SamsungInstallStep.Checking, Percent: Share(pulse.BytesRead, files.Sum()));
        if (pulse.BytesRead < 0) return true;
        if (pulse.BytesRead != _lastRead || pulse.Output.Length != _lastLength)
            (_lastRead, _lastLength, _movedAt) = (pulse.BytesRead, pulse.Output.Length, clock());
        return clock() - _movedAt < StuckMs;
    }

    private SamsungInstallProgress Writing(long read)
    {
        if (read < 0) return new(SamsungInstallStep.Installing);
        var done = read - _writingFrom;
        var part = 1;
        for (var before = images[0]; part < images.Length && done >= before; part++) before += images[part];
        return new(SamsungInstallStep.Installing, Part: part, Percent: Share(done, images.Sum()));
    }

    /// <summary>Nunca chega a 100: isso só se diz quando a ferramenta acaba.</summary>
    private static int? Share(long done, long total) =>
        done < 0 || total <= 0 ? null : (int)Math.Min(99, done * 100 / total);

    /// <summary>
    /// Quanto vai mesmo para o telemóvel, por pacote. As informações que vêm no pacote não se gravam e, ao
    /// manter os dados, só se grava o que a lista oficial diz: num SM-A105FN fica de fora um terço.
    /// </summary>
    internal static long[] ImageBytes(string[] paths)
    {
        var packages = paths.Select(Images).ToArray();
        var list = packages.Select(p => p?.List).FirstOrDefault(l => l is not null);
        return [.. packages.Select((package, i) => package is null
            // A conta fica menos certa, mas não é aqui que se decide se o ficheiro serve.
            ? new FileInfo(paths[i]).Length
            : package.Files.Where(f => list is null || list.Contains(f.Name)).Sum(f => f.Bytes))];
    }

    private sealed record Package(List<(string Name, long Bytes)> Files, HashSet<string>? List);

    private static Package? Images(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var tar = new TarReader(file);
            var files = new List<(string, long)>();
            HashSet<string>? list = null;
            while (tar.GetNextEntry() is { } entry)
            {
                var name = entry.Name[(entry.Name.LastIndexOf('/') + 1)..];
                if (name == "download-list.txt" && entry.DataStream is { } text)
                {
                    using var reader = new StreamReader(text);
                    list = [.. reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
                }
                else if (!entry.Name.StartsWith("meta-data", StringComparison.Ordinal))
                    files.Add((name.EndsWith(".lz4", StringComparison.Ordinal) ? name[..^4] : name, entry.Length));
            }
            return new(files, list);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException) { return null; }
    }
}
