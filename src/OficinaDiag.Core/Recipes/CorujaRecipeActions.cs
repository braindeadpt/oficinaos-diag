using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;

namespace OficinaDiag.Recipes;

internal static class CorujaRecipeActions
{
    internal static Func<CancellationToken, Task> RetryDelay { get; set; } = ct => Task.Delay(3000, ct);
    internal static Func<CancellationToken, Task> PollDelay { get; set; } = ct => Task.Delay(500, ct);

    public static async Task<DeviceExecResult> EnsureRoleAsync(
        string target,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        var execute = RequireExecutor(context);
        var role = RecipeActionDefinition.String(values, "role");
        if (!role.StartsWith("android.app.role.", StringComparison.Ordinal))
            role = "android.app.role." + role;
        var package = RecipeActionDefinition.String(values, "package");
        string lastOutput = "";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var add = await execute(AdbCommands.AddRoleHolder(role, package), 15000, ct);
            lastOutput = add.Output ?? "";
            // O serviço de papéis só existe a partir do Android 10 (API 29).
            // Antes disso a Coruja — já device owner — põe-se a si mesma como
            // ecrã de início com addPersistentPreferredActivity e degrada o
            // resto em runtime: o papel é genuinamente não aplicável, não uma falha.
            // O erro vem em stderr com stdout vazio — Output não o vê.
            var erroAdd = (add.StandardOutput ?? "") + "\n" + add.StandardError;
            if (erroAdd.Contains("Can't find service: role", StringComparison.OrdinalIgnoreCase))
                return Ok($"coruja.role={role}\ncoruja.holder=nao_aplicavel_sem_servico\n");
            var read = await execute(AdbCommands.DumpsysRole(), 10000, ct);
            var holders = CorujaRoleParser.Parse(read.Output ?? "");
            if (CorujaRoleParser.HasHolder(holders, role, package))
                return Ok($"coruja.role={role}\ncoruja.holder={package}\n" + (read.Output ?? ""));
            if (attempt == 0) await RetryDelay(ct);
        }
        return Fail("papel não verificado: " + role + "\n" + lastOutput);
    }

    public static async Task<DeviceExecResult> ApplyCleanupAsync(
        string target,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        var execute = RequireExecutor(context);
        var ownerCreated = RecipeActionDefinition.String(values, "ownerCreated") == "true";
        var model = RecipeActionDefinition.String(values, "model");
        var inventory = await CorujaCleanup.SimulateAsync(execute, ownerCreated, ct);
        if (inventory.FactoryRemovals.Count + inventory.FreshUserRemovals.Count == 0)
        {
            // Mesmo sem nada para remover — um emulador ou um telemóvel já limpo —
            // as medições antes/depois fazem parte do contrato da receita: as
            // capturas do passo contam com elas.
            var antes = await CorujaCleanup.MeasureAsync(execute, ct);
            var depois = await CorujaCleanup.MeasureAsync(execute, ct);
            var vazio = new System.Text.StringBuilder();
            vazio.AppendLine("limpeza.removidos=0");
            vazio.AppendLine("limpeza.desativados=0");
            vazio.AppendLine("limpeza.falharam=0");
            vazio.AppendLine("limpeza.sms=nao_aplicavel");
            CorujaCleanup.AppendMeasurement(vazio, "limpeza.ramAntesKb", antes.RamFreeKb);
            CorujaCleanup.AppendMeasurement(vazio, "limpeza.ramDepoisKb", depois.RamFreeKb);
            CorujaCleanup.AppendMeasurement(vazio, "limpeza.espacoAntesKb", antes.DataFreeKb);
            CorujaCleanup.AppendMeasurement(vazio, "limpeza.espacoDepoisKb", depois.DataFreeKb);
            CorujaCleanup.AppendMeasurement(vazio, "limpeza.processosAntes", antes.Processes);
            CorujaCleanup.AppendMeasurement(vazio, "limpeza.processosDepois", depois.Processes);
            return Ok(vazio.ToString());
        }

        if (context.Confirmer is null || context.Recipe is null)
            return Fail("limpeza sem fronteira de confirmação");
        var request = new RecipeConfirmationRequest(
            context.RunId,
            context.Recipe,
            context.StepIndex,
            context.ActionId,
            "coruja.cleanup.confirmkey",
            "coruja.cleanup.label",
            null,
            DeviceRisk.Destrutivo,
            false)
        {
            CustomText = CorujaCleanup.BuildConfirmationText(inventory),
        };
        if (!await context.Confirmer.ConfirmAsync(request, ct))
            return Fail("limpeza recusada pelo operador");

        var result = await CorujaCleanup.ApplyAsync(execute, inventory, model, ct: ct);
        return result.Success ? Ok(result.Output) : Fail(result.Output);
    }

    public static async Task<DeviceExecResult> VerifySendSmsAsync(
        string target,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        var execute = RequireExecutor(context);
        var package = RecipeActionDefinition.String(values, "package");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = await execute(AdbCommands.DumpsysPackage(package), 10000, ct);
            var output = result.Output ?? "";
            if (output.Contains("android.permission.SEND_SMS: granted=true", StringComparison.Ordinal))
                return Ok("coruja.sms=ok\n" + output);
            if (attempt < 4) await Task.Delay(2000, ct);
        }
        return Fail("SEND_SMS não aparece concedida");
    }

    public static async Task<DeviceExecResult> ImportConfigAsync(
        string target,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        var execute = RequireExecutor(context);
        var source = RecipeActionDefinition.String(values, "sourceDir");
        var component = RecipeActionDefinition.String(values, "component");
        if (!Directory.Exists(source))
            return Fail("pasta de configuração não existe");
        var files = AllowedConfigFiles(source);
        if (files.Count == 0 || files.All(f => f.Name != "config.json"))
            return Fail("a pasta tem de ter config.json");

        var staging = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OficinaDiag", "coruja-config", Guid.NewGuid().ToString("N"));
        const string remote = "/data/local/tmp/coruja-config";
        var output = new StringBuilder();
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var file in files)
                File.Copy(file.FullName, Path.Combine(staging, file.Name), overwrite: false);

            await execute(AdbCommands.RemoveRemoteTmpPath(remote), 10000, ct);
            var mkdir = await execute(AdbCommands.MakeRemoteTmpPath(remote), 10000, ct);
            if (!mkdir.ExitOk) return Fail("não consegui criar o staging remoto\n" + mkdir.Output);
            foreach (var file in files)
            {
                var local = Path.Combine(staging, file.Name);
                var push = await execute(AdbCommands.Push(local, remote + "/" + file.Name), 60000, ct);
                if (!push.ExitOk)
                    return Fail("push falhou em " + file.Name + "\n" + push.Output);
                await execute(AdbCommands.ChangeRemoteTmpMode(remote + "/" + file.Name, "644"), 10000, ct);
            }

            await execute(AdbCommands.ClearLogcat(), 10000, ct);
            var broadcast = await execute(AdbCommands.Broadcast(
                "org.abueloos.os.SET_LOCAL_CONFIG",
                component,
                [BroadcastExtra.String("dir", remote)]), 15000, ct);
            if (!broadcast.ExitOk)
                return Fail("broadcast de importação falhou\n" + broadcast.Output);

            for (var attempt = 0; attempt < 20; attempt++)
            {
                var log = await execute(AdbCommands.LogcatTag("AbueloLocalConfig"), 10000, ct);
                var text = log.Output ?? "";
                if (text.Contains("applied:", StringComparison.Ordinal))
                {
                    output.AppendLine("coruja.config=ok");
                    output.AppendLine(text);
                    return Ok(output.ToString());
                }
                if (text.Contains("rejected:", StringComparison.Ordinal))
                    return Fail("configuração rejeitada pela Coruja\n" + text);
                await PollDelay(ct);
            }
            return Fail("sem confirmação de importação da Coruja");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail("staging local falhou: " + ex.Message);
        }
        finally
        {
            try { await execute(AdbCommands.RemoveRemoteTmpPath(remote), 10000, CancellationToken.None); } catch { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    public static async Task<DeviceExecResult> ConfigureCloudAsync(
        string target,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        var execute = RequireExecutor(context);
        var url = RecipeActionDefinition.String(values, "url").TrimEnd('/');
        var key = RecipeActionDefinition.String(values, "key");
        var elder = RecipeActionDefinition.String(values, "elderId");
        var component = RecipeActionDefinition.String(values, "component");
        if (!Regex.IsMatch(url, @"\Ahttps://[A-Za-z0-9.-]+(:[0-9]+)?\z") &&
            !Regex.IsMatch(url, @"\Ahttp://(10\.0\.2\.2|127\.0\.0\.1|localhost)(:[0-9]+)?\z"))
            return Fail("url da nuvem inválido");
        if (!Regex.IsMatch(key, @"\A[A-Za-z0-9._-]{20,512}\z"))
            return Fail("chave da nuvem inválida");
        if (!Regex.IsMatch(elder, @"\A[a-z0-9_-]{1,40}\z"))
            return Fail("elder_id inválido");

        await execute(AdbCommands.ClearLogcat(), 10000, ct);
        var broadcast = await execute(AdbCommands.Broadcast(
            "org.abueloos.os.SET_CLOUD",
            component,
            [
                BroadcastExtra.String("url", url),
                BroadcastExtra.String("key", key),
                BroadcastExtra.String("elder_id", elder),
            ]), 15000, ct);
        if (!broadcast.ExitOk)
            return Fail("broadcast da nuvem falhou\n" + broadcast.Output);

        for (var attempt = 0; attempt < 12; attempt++)
        {
            var log = await execute(AdbCommands.LogcatTag("AbueloSync"), 10000, ct);
            var text = log.Output ?? "";
            if (text.Contains("cloud config saved", StringComparison.Ordinal))
                return Ok("coruja.cloud=ok\n" + text);
            if (text.Contains("cloud config rejected", StringComparison.Ordinal))
                return Fail("nuvem rejeitada pela Coruja\n" + text);
            await PollDelay(ct);
        }
        return Fail("sem confirmação da gravação da nuvem");
    }

    /// <summary>
    /// dpm set-device-owner com limpeza: se o owner não pegar — contas no
    /// aparelho, outro owner, erro de plataforma — o APK fica desinstalado
    /// antes de reportar a falha. Sem isto o telemóvel ficava com uma Coruja
    /// inútil instalada (não owner, sem função) e o técnico tinha de a tirar
    /// à mão antes de tentar outra vez. A verificação faz-se pelo
    /// device-policy e não pelo texto do dpm: os erros dele variam com a
    /// versão do Android e vêm misturados em stdout/stderr.
    /// </summary>
    public static async Task<DeviceExecResult> SetDeviceOwnerAsync(
        string target,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        var execute = RequireExecutor(context);
        var component = RecipeActionDefinition.String(values, "component");
        var package = component.Split('/')[0];
        var dpm = await execute(AdbCommands.SetDeviceOwner(component), 30000, ct);
        var policy = await execute(AdbCommands.DumpsysDevicePolicy(), 10000, ct);
        if ((policy.Output ?? "").Contains(component, StringComparison.Ordinal))
            return Ok("coruja.owner=" + component + "\n" + (dpm.Output ?? ""));

        var uninstall = await execute(AdbCommands.Uninstall(package, keepData: false), 30000, ct);
        var limpeza = uninstall.ExitOk ? "apk desinstalado" : "apk por desinstalar (limpeza falhou)";
        return Fail("device owner não verificado — " + limpeza + "\n" + (dpm.Output ?? "")
            + "\n" + dpm.StandardError);
    }

    private static List<FileInfo> AllowedConfigFiles(string source)
    {
        var directory = new DirectoryInfo(source);
        var files = new List<FileInfo>();
        foreach (var file in directory.EnumerateFiles())
        {
            if (file.LinkTarget is not null) continue;
            var name = file.Name;
            var validName = Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,119}\z");
            var validType = name == "config.json" || name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
            if (!validName || !validType) continue;
            if (name == "config.json" && file.Length is 0 or > 1024 * 1024) continue;
            if (name != "config.json" && file.Length is 0 or > 30L * 1024 * 1024) continue;
            files.Add(file);
        }
        return files.OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
    }

    private static CorujaCleanup.CommandExecutor RequireExecutor(RecipeActionContext context) =>
        context.ExecuteCommand is { } execute
            ? new CorujaCleanup.CommandExecutor(execute)
            : throw new RecipeValidationException("ação composta sem executor de comandos");

    private static DeviceExecResult Ok(string output) => new()
    {
        Started = true,
        Completed = true,
        ExitCode = 0,
        StandardOutput = output,
    };

    private static DeviceExecResult Fail(string output) => new()
    {
        Started = true,
        Completed = true,
        ExitCode = 1,
        StandardOutput = output,
    };
}
