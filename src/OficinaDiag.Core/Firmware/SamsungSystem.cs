using System.Text;
using System.Text.RegularExpressions;
using OficinaDiag.Devices;

namespace OficinaDiag.Firmware;

public enum SamsungSystemOutcome
{
    /// <summary>Há uma versão oficial mais nova.</summary>
    Newer,
    /// <summary>O telemóvel já tem a última.</summary>
    Current,
    /// <summary>A versão instalada não consta da lista oficial deste país: não se propõe nada.</summary>
    Unknown,
    /// <summary>Não há sistema oficial para este modelo e país.</summary>
    NotFound,
    /// <summary>A lista não chegou ou não se percebeu.</summary>
    Failed,
    /// <summary>O modelo ou o país não têm uma forma conhecida: não se chegou a perguntar.</summary>
    Unsupported,
    /// <summary>Falta uma parte do programa neste computador.</summary>
    Missing,
}

/// <param name="Latest">A versão completa a pedir na descarga, ou vazio.</param>
public sealed record SamsungSystemResult(SamsungSystemOutcome Outcome, string Latest = "")
{
    /// <summary>A parte da versão que se lê no telemóvel.</summary>
    public string LatestBuild => Latest.Split('/')[0];
}

/// <summary>
/// Procura a última versão oficial do sistema de um Samsung. Só lê, e só saem
/// do computador o modelo e o código do país. A ordem das versões é a da lista
/// oficial, nunca adivinhada pelas letras.
/// </summary>
public static class SamsungSystem
{
    private static readonly Regex Model = new(@"\ASM-[A-Z0-9]{3,12}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Region = new(@"\A[A-Z0-9]{3}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Version = new(@"\A[A-Z0-9]{8,24}(/[A-Z0-9]{0,24}){2,3}\z", RegexOptions.CultureInvariant);

    public static Task<SamsungSystemResult> LookAsync(string baseDir, string model, string region, string installed, CancellationToken ct) =>
        Task.Run(() =>
        {
            var exe = Path.Combine(baseDir, PackagePaths.SamsungToolRelativePath);
            if (Arguments(model, region) is not { } arguments) return new SamsungSystemResult(SamsungSystemOutcome.Unsupported);
            if (!File.Exists(exe)) return new(SamsungSystemOutcome.Missing);
            var run = ToolProcess.RunDetailed(exe, arguments, 45_000, ct, Encoding.UTF8);
            ct.ThrowIfCancellationRequested();
            return run.Completed ? Read(run.ExitCode!.Value, run.Stdout ?? "", run.Stderr, installed)
                : new(SamsungSystemOutcome.Failed);
        }, ct);

    /// <summary>Null quando o modelo ou o país não têm a forma certa: um valor estranho virava opção da ferramenta.</summary>
    internal static string[]? Arguments(string model, string region) =>
        Model.IsMatch(model) && Region.IsMatch(region)
            ? ["check-update", "--model", model, "--region", region, "--all"] : null;

    /// <summary>Uma versão curta não serve para pedir o tamanho, que usa as primeiras 16 letras.</summary>
    internal static bool IsKnown(string model, string region, string version) =>
        Model.IsMatch(model) && Region.IsMatch(region) && Version.IsMatch(version) && version.Length >= 16;

    internal static SamsungSystemResult Read(int exitCode, string output, string error, string installed)
    {
        if (exitCode != 0)
            return new((output + error).Contains("No firmware found", StringComparison.Ordinal)
                ? SamsungSystemOutcome.NotFound : SamsungSystemOutcome.Failed);

        // A lista traz a última, as anteriores e as de teste, cada grupo com o seu título.
        string? latest = null;
        var earlier = new List<string>();
        var group = "";
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Version.IsMatch(line)) group = line;
            else if (group.StartsWith("Latest Stable", StringComparison.Ordinal)) latest ??= line;
            else if (group.StartsWith("Previous Stable", StringComparison.Ordinal)) earlier.Add(line);
        }
        if (latest is null) return new(SamsungSystemOutcome.Failed);
        bool Is(string version) => version.Split('/')[0] == installed;
        return new(Is(latest) ? SamsungSystemOutcome.Current
            : earlier.Any(Is) ? SamsungSystemOutcome.Newer : SamsungSystemOutcome.Unknown, latest);
    }
}
