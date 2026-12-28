using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Log;
using OficinaDiag.Maintenance;

namespace OficinaDiag.Firmware;

public enum SamsungInstallOutcome
{
    /// <summary>O telemóvel arrancou e leu-se nele a versão instalada.</summary>
    Installed,
    /// <summary>
    /// Recebeu tudo e foi mandado apagar os dados. Sem dados a depuração USB fica desligada:
    /// a versão já não se lê daqui, e quem confirma o arranque é a pessoa.
    /// </summary>
    Erased,
    Declined,
    /// <summary>Os ficheiros ainda não estão completos neste computador.</summary>
    NoFiles,
    LowBattery,
    /// <summary>Há mais do que um Samsung à espera de sistema: não se adivinha qual é.</summary>
    OtherPhone,
    /// <summary>O telemóvel que está à espera de sistema é de outro modelo.</summary>
    WrongPhone,
    /// <summary>O que está no modo de instalação não é o telemóvel em que se começou.</summary>
    UnverifiedPhone,
    /// <summary>O telemóvel não entrou no modo de instalação. Nada foi alterado.</summary>
    NoDownloadMode,
    /// <summary>Falhou antes de se escrever no telemóvel, que ficou no modo de instalação.</summary>
    NotStarted,
    /// <summary>O telemóvel recusou o sistema. Repetir dá o mesmo.</summary>
    Refused,
    /// <summary>Parou a meio: o telemóvel pode não arrancar até se repetir.</summary>
    Interrupted,
    /// <summary>Instalou, mas o telemóvel não voltou a responder a tempo.</summary>
    NotConfirmed,
    /// <summary>Arrancou com uma versão diferente da que se instalou.</summary>
    OtherVersion,
    Missing,
}

/// <param name="Version">A versão completa, tal como veio da lista oficial.</param>
/// <param name="Erase">Apagar tudo o que está no telemóvel, em vez de manter os dados.</param>
public sealed record SamsungTarget(string Model, string Region, string Version, bool Erase = false)
{
    public string Build => Version.Split('/')[0];
}

/// <summary>
/// Instala num Samsung o sistema oficial já descarregado, a manter os dados ou a
/// apagá-los, conforme o sim da pessoa. Depois de começar a escrever nada o interrompe: nem o botão
/// Parar nem o fecho da janela. Só se dá por instalado com a versão lida no
/// telemóvel já arrancado.
/// </summary>
public sealed class SamsungInstall
{
    internal const int MinBattery = 50;
    private const int InstallMs = 60 * 60 * 1000;
    /// <summary>Quanto se espera, no máximo, que o telemóvel arranque e responda.</summary>
    public const int StartMinutes = 15;

    private readonly string _exe;
    private readonly SamsungDownload _download;
    private readonly Func<DeviceCommand, int, CancellationToken, Task<DeviceExecResult>> _phone;
    // O número que o telemóvel mostra no modo de instalação, vazio até lá chegar. Não é o que o Android
    // mostra (medido num SM-A105FN), por isso só se compara com ele próprio. Não vai para a IA nem para o registo.
    private (SamsungTarget Target, string Unit)? _pending;

    public SamsungInstall(string baseDir, Func<DeviceCommand, int, CancellationToken, Task<DeviceExecResult>> phone, string? root = null)
    {
        _exe = Path.Combine(baseDir, PackagePaths.SamsungToolRelativePath);
        _download = new SamsungDownload(baseDir, root);
        _phone = phone;
        Run = (arguments, ms, pulse) =>
            ToolProcess.RunDetailed(_exe, arguments, ms, CancellationToken.None, Encoding.UTF8, closeInput: true, pulse: pulse);
    }

    internal Func<IReadOnlyList<string>, int, Func<ToolPulse, bool>?, ToolProcessResult> Run { get; init; }

    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;

    /// <summary>Quantos Samsung estão agora no modo de instalação.</summary>
    internal Func<int> InDownloadMode { get; init; } = () =>
        Phones(ServiceModeUsb.List().Where(d => d.Mode == DeviceMode.SamsungOdin).Select(d => d.Id));

    /// <summary>O Windows mostra o mesmo telemóvel mais do que uma vez: ele e as portas dele («&amp;MI_»).</summary>
    internal static int Phones(IEnumerable<string> ids)
    {
        var all = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var whole = all.Count(id => !id.Contains("&MI_", StringComparison.OrdinalIgnoreCase));
        return whole > 0 ? whole : Math.Min(all.Count, 1);
    }

    // Perguntar ao Windows demora: nunca na linha de execução da janela.
    private Task<int> CountAsync() => Task.Run(InDownloadMode);

    internal Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    /// <summary>A pessoa já disse que sim e o telemóvel pode estar no modo de instalação, onde já não responde a leituras.</summary>
    public bool Pending => _pending is not null;

    /// <summary>O que ficou a meio foi autorizado a apagar tudo.</summary>
    public bool PendingErase => _pending?.Target.Erase == true;

    /// <param name="target">O que instalar, ou null para continuar o que ficou a meio, sem outro sim.</param>
    /// <param name="confirmSame">
    /// Numa continuação em que o telemóvel não diz o modelo, pergunta se é mesmo este: entretanto pode ter-se ligado outro.
    /// </param>
    public async Task<SamsungInstallOutcome> RunAsync(SamsungTarget? target,
        Func<SamsungTarget, CancellationToken, Task<bool>> confirm,
        Func<SamsungTarget, CancellationToken, Task<bool>> confirmSame, Action<SamsungInstallProgress> progress, CancellationToken ct)
    {
        var resuming = target is null;
        if ((target ?? _pending?.Target) is not { } wanted
            || !SamsungSystem.IsKnown(wanted.Model, wanted.Region, wanted.Version)) return SamsungInstallOutcome.NoFiles;
        if (!File.Exists(_exe)) return SamsungInstallOutcome.Missing;
        if (SamsungDownload.Files(_download.Folder(wanted.Version, wanted.Region)) is not { } files) return SamsungInstallOutcome.NoFiles;

        var known = resuming ? _pending!.Value.Unit : "";
        if (!resuming)
        {
            // O que já lá estivesse antes de reiniciar este não podia ser este.
            if (await CountAsync() > 0) return SamsungInstallOutcome.OtherPhone;
            var battery = await _phone(AdbCommands.DumpsysBattery(), 10_000, ct);
            if (!battery.ExitOk || MaintenanceParsing.ParseBattery(battery.Output).Level is not >= MinBattery)
                return SamsungInstallOutcome.LowBattery;
            if (!await confirm(wanted, ct)) return SamsungInstallOutcome.Declined;
        }

        // Durante a pergunta pode ter entrado outro Samsung, mesmo do mesmo modelo.
        var before = await CountAsync();
        if (!resuming && before != 0) return SamsungInstallOutcome.OtherPhone;
        ct.ThrowIfCancellationRequested();
        _now = new(SamsungInstallStep.Checking);
        _pending = (wanted, known);
        if (before == 0)
        {
            progress(new(SamsungInstallStep.EnteringDownloadMode));
            await _phone(AdbCommands.RebootToDownloadMode(), 20_000, ct);
            for (var tries = 0; tries < 45 && await CountAsync() == 0; tries++) await Wait(TimeSpan.FromSeconds(2), ct);
            // O nome muda nos primeiros segundos, enquanto o Windows carrega o controlador.
            await Wait(TimeSpan.FromSeconds(5), ct);
        }
        var waiting = await CountAsync();
        if (waiting != 1) return waiting == 0 ? SamsungInstallOutcome.NoDownloadMode : SamsungInstallOutcome.OtherPhone;
        var (model, detected) = await Task.Run(DownloadModeIdentity, ct);
        if (model.Length > 0 && !SameModel(model, wanted.Model)) return SamsungInstallOutcome.WrongPhone;
        // Na primeira vez não havia nenhum à espera e reiniciou-se este: o que aparece é ele, e fica-se a conhecê-lo.
        if (known.Length > 0 && detected.Length > 0 && !SameUnit(known, detected)) return SamsungInstallOutcome.UnverifiedPhone;
        if (model.Length == 0 && resuming && !SameUnit(known, detected))
        {
            if (!await confirmSame(wanted, ct)) return SamsungInstallOutcome.Declined;
            // Durante a pergunta o cabo pode ter mudado de telemóvel.
            var (modelNow, detectedNow) = await Task.Run(DownloadModeIdentity, ct);
            if (modelNow.Length > 0 && !SameModel(modelNow, wanted.Model)) return SamsungInstallOutcome.WrongPhone;
            if (!SameUnit(detected, detectedNow) && detected.Length + detectedNow.Length > 0) return SamsungInstallOutcome.UnverifiedPhone;
        }
        if (await CountAsync() != 1) return SamsungInstallOutcome.UnverifiedPhone;
        if (known.Length == 0) _pending = (wanted, detected);

        ct.ThrowIfCancellationRequested();
        progress(new(SamsungInstallStep.Checking));
        string[] sent = [files[0], files[1], files[2], files[wanted.Erase ? 4 : 3]];
        var work = Task.Run(() =>
        {
            var meter = new SamsungInstallMeter([.. sent.Select(f => new FileInfo(f).Length)],
                SamsungInstallMeter.ImageBytes(sent), Clock);
            return Run(Arguments(files, wanted.Erase), InstallMs, pulse =>
            {
                var goOn = meter.Read(pulse);
                Volatile.Write(ref _now, meter.Now);
                return goOn;
            });
        }, CancellationToken.None);
        // Daqui para a frente o Parar já não conta: cortar a escrita é o que estraga o telemóvel.
        await TickAsync(work, progress);
        var run = await work;
        if (run.ExitCode != 0)
        {
            AppLog.Write("sistema: a instalação falhou: " + run.Stderr.Replace(Path.GetDirectoryName(files[0])!, "", StringComparison.OrdinalIgnoreCase).Trim());
            if (run.Stderr.Contains("FAIL! Auth", StringComparison.Ordinal)) return SamsungInstallOutcome.Refused;
            // Sem saber até onde foi, conta como interrompida.
            return run.Completed && !SamsungInstallMeter.HasSession(run.Stdout)
                ? SamsungInstallOutcome.NotStarted : SamsungInstallOutcome.Interrupted;
        }

        _pending = null;
        if (wanted.Erase) return SamsungInstallOutcome.Erased;
        return await ReadVersionAsync(wanted, progress, ct);
    }

    /// <summary>
    /// Só quatro partes oficiais: a última mantém os dados ou apaga-os. Nenhuma opção que salte uma verificação.
    /// Ao apagar, a ferramenta volta a perguntar se é mesmo para apagar: «--force» responde com os dois «sim» que
    /// a pessoa já deu no programa. Ao manter os dados nunca vai, para a ferramenta recusar se algo os fosse apagar.
    /// </summary>
    internal static string[] Arguments(string[] files, bool erase) =>
        ["flash", "-b", files[0], "-a", files[1], "-c", files[2], "-s", files[erase ? 4 : 3], .. erase ? ["--force"] : Array.Empty<string>()];

    private static bool SameUnit(string known, string read) =>
        known.Length > 0 && known.Equals(read, StringComparison.OrdinalIgnoreCase);

    private (string Model, string Unit) DownloadModeIdentity()
    {
        var read = Run(["detect", "--json"], 20_000, null);
        if (read.ExitCode != 0) return ("", "");
        try
        {
            var info = JsonNode.Parse(read.Stdout ?? "");
            return (((string?)info?["modelName"])?.Trim() ?? "", ((string?)info?["serialNumber"])?.Trim() ?? "");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return ("", ""); }
    }

    private static bool SameModel(string read, string wanted)
    {
        static string Bare(string model) => model.Trim().ToUpperInvariant().Replace("SM-", "", StringComparison.Ordinal);
        return Bare(read) == Bare(wanted);
    }

    // Onde vai a instalação, escrito por quem vigia a ferramenta e lido por quem o mostra.
    private SamsungInstallProgress _now = new(SamsungInstallStep.Checking);

    private async Task TickAsync(Task work, Action<SamsungInstallProgress> progress)
    {
        SamsungInstallProgress? shown = null;
        for (var seconds = 0; await Task.WhenAny(work, Wait(TimeSpan.FromSeconds(1), CancellationToken.None)) != work;)
        {
            SamsungDownload.StayAwake();
            var now = Volatile.Read(ref _now) with { Minutes = ++seconds / 60 };
            if (now != shown) progress(shown = now);
        }
    }

    /// <summary>
    /// O primeiro arranque depois de instalar é demorado. O limite é de relógio e não de tentativas: um telemóvel
    /// que não responde gasta segundos em cada uma, e a espera passava muito do que se prometeu.
    /// </summary>
    private async Task<SamsungInstallOutcome> ReadVersionAsync(
        SamsungTarget wanted, Action<SamsungInstallProgress> progress, CancellationToken ct)
    {
        async Task<string> Prop(string name) =>
            await _phone(AdbCommands.GetProp(name), 8_000, ct) is { ExitOk: true } read ? read.Output?.Trim() ?? "" : "";
        var blocked = false;
        var start = Clock();
        for (int minutes = 0, said = -1; minutes < StartMinutes; minutes = (int)((Clock() - start) / 60_000))
        {
            SamsungDownload.StayAwake();
            var boot = await _phone(AdbCommands.GetProp("sys.boot_completed"), 8_000, ct);
            var refused = !boot.ExitOk && boot.StandardError.Contains("unauthorized", StringComparison.OrdinalIgnoreCase);
            if (minutes != said || refused != blocked)
                progress(new(SamsungInstallStep.Starting, said = minutes, NeedsPermission: blocked = refused));
            if (boot.ExitOk && boot.Output?.Trim() == "1" && await Prop("ro.build.PDA") is { Length: > 0 } build)
                return build == wanted.Build ? SamsungInstallOutcome.Installed : SamsungInstallOutcome.OtherVersion;
            await Wait(TimeSpan.FromSeconds(5), ct);
        }
        return SamsungInstallOutcome.NotConfirmed;
    }
}
