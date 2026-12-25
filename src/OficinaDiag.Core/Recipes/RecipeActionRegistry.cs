using System.Text.Json;
using OficinaDiag.Devices.Exec;

namespace OficinaDiag.Recipes;

/// <summary>Tipo fechado de parâmetro — a validação acontece antes de qualquer processo arrancar.</summary>
public enum RecipeParamType
{
    String,
    Package,
    Component,
    Role,
    SettingsNamespace,
    SettingsKey,
    SettingValue,
    Permission,
    AppOp,
    AppOpsMode,
    Boolean,
    Integer,
    ArtifactId,
    AndroidAction,
    Url,
    PropName,
    KeyEvent,
}

public sealed record RecipeParamSpec(string Name, RecipeParamType Type, bool Required = true);

/// <summary>Contexto runtime mínimo das fábricas — o `install` só conhece artefactos por este resolver.</summary>
public sealed record RecipeActionContext(
    Func<string, CancellationToken, Task<string>>? ResolveArtifact = null)
{
    /// <summary>Execução de comandos tipados no alvo — só as ações compostas a usam.</summary>
    public Func<Devices.Exec.DeviceCommand, int, CancellationToken, Task<Devices.Exec.DeviceExecResult>>? ExecuteCommand { get; init; }

    /// <summary>Confirmação explícita do operador, com a mesma fronteira do motor.</summary>
    public IRecipeConfirmer? Confirmer { get; init; }

    public string RunId { get; init; } = "";
    public Recipe? Recipe { get; init; }
    public int StepIndex { get; init; }
    public string ActionId { get; init; } = "";
}

/// <summary>Definição de uma ação do catálogo: id estável, risco e fábrica tipada do DG-1.</summary>
public class RecipeActionDefinition
{
    private readonly Func<IReadOnlyDictionary<string, JsonElement>, RecipeActionContext, CancellationToken, Task<DeviceCommand>> _factory;
    private readonly Action<IReadOnlyDictionary<string, JsonElement>>? _validateCombination;

    internal RecipeActionDefinition(
        string id,
        DeviceRisk risk,
        IReadOnlyList<RecipeParamSpec> parameters,
        Func<IReadOnlyDictionary<string, JsonElement>, RecipeActionContext, CancellationToken, Task<DeviceCommand>> factory,
        Action<IReadOnlyDictionary<string, JsonElement>>? validateCombination = null)
    {
        Id = id;
        Risk = risk;
        Parameters = parameters;
        _factory = factory;
        _validateCombination = validateCombination;
    }

    public string Id { get; }
    public DeviceRisk Risk { get; }
    public IReadOnlyList<RecipeParamSpec> Parameters { get; }

    public void ValidateParams(IReadOnlyDictionary<string, JsonElement> values, bool allowTemplates)
    {
        foreach (var name in values.Keys)
        {
            if (Parameters.All(p => p.Name != name))
                throw new RecipeValidationException($"{Id}: parâmetro desconhecido «{name}»");
        }
        foreach (var spec in Parameters)
        {
            if (!values.TryGetValue(spec.Name, out var value))
            {
                if (spec.Required)
                    throw new RecipeValidationException($"{Id}: falta o parâmetro «{spec.Name}»");
                continue;
            }
            ValidateValue(spec, value, allowTemplates);
        }
        _validateCombination?.Invoke(values);
    }

    public virtual bool IsComposite => false;

    public async Task<DeviceCommand> CreateAsync(
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        if (IsComposite)
            throw new RecipeValidationException($"{Id}: ação composta não produz um comando único");
        ValidateParams(values, allowTemplates: false);
        return await _factory(values, context, ct);
    }

    public virtual Task<Devices.Exec.DeviceExecResult> ExecuteCompositeAsync(
        string targetSerial,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct) =>
        throw new RecipeValidationException($"{Id}: não é uma ação composta");

    private static void ValidateValue(RecipeParamSpec spec, JsonElement value, bool allowTemplates)
    {
        if (spec.Type == RecipeParamType.Boolean)
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Invalid(spec, "tem de ser booleano");
            return;
        }
        if (spec.Type == RecipeParamType.Integer)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out _))
                throw Invalid(spec, "tem de ser um inteiro");
            return;
        }
        if (value.ValueKind != JsonValueKind.String)
            throw Invalid(spec, "tem de ser texto");
        var s = value.GetString() ?? "";
        if (allowTemplates && RecipeValueTemplates.ContainsTemplate(s)) return;
        if (RecipeValueTemplates.ContainsTemplate(s))
            throw Invalid(spec, "ficou com um template por resolver");

        var ok = spec.Type switch
        {
            RecipeParamType.String => s.Length is > 0 and <= 512,
            RecipeParamType.Package => DeviceValidation.IsValidPackageName(s),
            RecipeParamType.Component => DeviceValidation.IsValidComponentName(s),
            RecipeParamType.Role => DeviceValidation.IsValidRoleName(
                s.StartsWith("android.app.role.", StringComparison.Ordinal) ? s : "android.app.role." + s),
            RecipeParamType.SettingsNamespace => DeviceValidation.IsValidSettingsNamespace(s),
            RecipeParamType.SettingsKey => DeviceValidation.IsValidSettingsKey(s),
            RecipeParamType.SettingValue => DeviceValidation.IsValidSettingValue(s),
            RecipeParamType.Permission => DeviceValidation.IsValidPermission(s),
            RecipeParamType.AppOp => DeviceValidation.IsValidAppOp(s),
            RecipeParamType.AppOpsMode => DeviceValidation.IsValidAppOpsMode(s),
            RecipeParamType.ArtifactId => System.Text.RegularExpressions.Regex.IsMatch(s, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z"),
            RecipeParamType.AndroidAction => DeviceValidation.IsValidAndroidAction(s),
            RecipeParamType.Url => DeviceValidation.IsSafeUrlForShell(s),
            RecipeParamType.PropName => DeviceValidation.IsValidPropName(s),
            RecipeParamType.KeyEvent => s is "KEYCODE_WAKEUP" or "KEYCODE_SLEEP",
            RecipeParamType.Boolean or RecipeParamType.Integer => true,
            _ => false,
        };
        if (!ok) throw Invalid(spec, $"valor inválido «{s}»");
    }

    private static RecipeValidationException Invalid(RecipeParamSpec spec, string why) =>
        new($"{spec.Name}: {why}");

    internal static string String(IReadOnlyDictionary<string, JsonElement> values, string name) =>
        values[name].GetString() ?? "";

    internal static string? OptionalString(IReadOnlyDictionary<string, JsonElement> values, string name) =>
        values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static bool Bool(IReadOnlyDictionary<string, JsonElement> values, string name, bool fallback) =>
        values.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;
}


/// <summary>
/// Ação composta do catálogo: vários comandos tipados DG-1 com parsing no PC.
/// Continua sem shell livre — cada comando sai das fábricas fechadas de AdbCommands.
/// </summary>
internal sealed class CompositeRecipeActionDefinition : RecipeActionDefinition
{
    private readonly Func<string, IReadOnlyDictionary<string, JsonElement>, RecipeActionContext, CancellationToken, Task<Devices.Exec.DeviceExecResult>> _handler;

    public CompositeRecipeActionDefinition(
        string id,
        DeviceRisk risk,
        IReadOnlyList<RecipeParamSpec> parameters,
        Func<string, IReadOnlyDictionary<string, JsonElement>, RecipeActionContext, CancellationToken, Task<Devices.Exec.DeviceExecResult>> handler,
        bool handlesOwnConfirmation = false)
        : base(id, risk, parameters,
            (_, _, _) => throw new RecipeValidationException(id + ": ação composta não produz um comando único"))
    {
        _handler = handler;
        HandlesOwnConfirmation = handlesOwnConfirmation;
    }

    public override bool IsComposite => true;

    /// <summary>A ação lê o aparelho antes de pedir a confirmação com a lista concreta.</summary>
    public bool HandlesOwnConfirmation { get; }

    public override async Task<Devices.Exec.DeviceExecResult> ExecuteCompositeAsync(
        string targetSerial,
        IReadOnlyDictionary<string, JsonElement> values,
        RecipeActionContext context,
        CancellationToken ct)
    {
        ValidateParams(values, allowTemplates: false);
        return await _handler(targetSerial, values, context, ct);
    }
}

/// <summary>Fábrica síncrona normal — quase todas as ações são só um comando tipado.</summary>
internal sealed class SyncRecipeActionDefinition : RecipeActionDefinition
{
    public SyncRecipeActionDefinition(
        string id,
        DeviceRisk risk,
        IReadOnlyList<RecipeParamSpec> parameters,
        Func<IReadOnlyDictionary<string, JsonElement>, DeviceCommand> factory,
        Action<IReadOnlyDictionary<string, JsonElement>>? validateCombination = null)
        : base(id, risk, parameters, (values, _, _) => Task.FromResult(factory(values)), validateCombination)
    {
    }
}

/// <summary>Utilitários partilhados do loader e do motor para templates `{input:…}`/`{capture:…}`.</summary>
internal static class RecipeValueTemplates
{
    public static bool ContainsTemplate(string value) =>
        value.Contains("{input:", StringComparison.Ordinal)
        || value.Contains("{capture:", StringComparison.Ordinal)
        || value.Contains("{item}", StringComparison.Ordinal);
}

/// <summary>
/// Catálogo fechado de ações que um manifesto pode invocar. Não existe ação
/// «shell»: cada id chega a uma fábrica tipada do DG-1 e mais nada.
/// </summary>
public sealed class RecipeActionRegistry
{
    private readonly Dictionary<string, RecipeActionDefinition> _actions;

    public static RecipeActionRegistry Default { get; } = BuildDefault();

    private RecipeActionRegistry(Dictionary<string, RecipeActionDefinition> actions) => _actions = actions;

    public bool TryGet(string id, out RecipeActionDefinition action) => _actions.TryGetValue(id, out action!);

    public IReadOnlyCollection<RecipeActionDefinition> Actions => _actions.Values;

    public RecipeActionDefinition Require(string id)
    {
        if (!TryGet(id, out var action))
            throw new RecipeValidationException($"ação desconhecida «{id}»");
        return action;
    }

    private static RecipeActionRegistry BuildDefault()
    {
        var actions = new Dictionary<string, RecipeActionDefinition>(StringComparer.Ordinal);
        void Add(RecipeActionDefinition action) => actions.Add(action.Id, action);
        static RecipeParamSpec P(string name, RecipeParamType type, bool required = true) => new(name, type, required);
        static SyncRecipeActionDefinition Sync(
            string id,
            DeviceRisk risk,
            RecipeParamSpec[] specs,
            Func<IReadOnlyDictionary<string, JsonElement>, DeviceCommand> factory,
            Action<IReadOnlyDictionary<string, JsonElement>>? validateCombination = null) =>
            new(id, risk, specs, factory, validateCombination);

        Add(Sync("android.getprop", DeviceRisk.Leitura, [P("property", RecipeParamType.PropName, false)],
            v => AdbCommands.GetProp(RecipeActionDefinition.OptionalString(v, "property"))));
        Add(Sync("android.df-data", DeviceRisk.Leitura, [], _ => AdbCommands.DfData()));
        Add(Sync("android.read-meminfo", DeviceRisk.Leitura, [], _ => AdbCommands.ReadMemInfo()));
        Add(Sync("android.read-uptime-proc", DeviceRisk.Leitura, [], _ => AdbCommands.ReadUptimeProc()));
        Add(Sync("android.read-maintenance-settings", DeviceRisk.Leitura, [], _ => AdbCommands.ReadMaintenanceSettings()));
        Add(Sync("android.dumpsys.battery", DeviceRisk.Leitura, [], _ => AdbCommands.DumpsysBattery()));
        Add(Sync("android.count-processes", DeviceRisk.Leitura, [], _ => AdbCommands.CountProcesses()));
        Add(Sync("android.dumpsys.role", DeviceRisk.Leitura, [], _ => AdbCommands.DumpsysRole()));
        Add(Sync("android.dumpsys.device-policy", DeviceRisk.Leitura, [], _ => AdbCommands.DumpsysDevicePolicy()));
        Add(Sync("android.dumpsys.account", DeviceRisk.Leitura, [], _ => AdbCommands.DumpsysAccount()));
        Add(Sync("android.resolve-home", DeviceRisk.Leitura, [P("useCmdPackage", RecipeParamType.Boolean, false)],
            v => AdbCommands.ResolveHomeActivity(RecipeActionDefinition.Bool(v, "useCmdPackage", true))));
        Add(Sync("android.list-packages", DeviceRisk.Leitura,
            [
                P("userOnly", RecipeParamType.Boolean, false), P("systemOnly", RecipeParamType.Boolean, false),
                P("disabledOnly", RecipeParamType.Boolean, false), P("includeUninstalled", RecipeParamType.Boolean, false),
                P("includeInstaller", RecipeParamType.Boolean, false), P("includeApkPath", RecipeParamType.Boolean, false),
                P("userZero", RecipeParamType.Boolean, false),
            ],
            v => AdbCommands.ListPackages(
                RecipeActionDefinition.Bool(v, "userOnly", false),
                RecipeActionDefinition.Bool(v, "systemOnly", false),
                RecipeActionDefinition.Bool(v, "disabledOnly", false),
                RecipeActionDefinition.Bool(v, "includeUninstalled", false),
                RecipeActionDefinition.Bool(v, "includeInstaller", false),
                RecipeActionDefinition.Bool(v, "includeApkPath", false),
                RecipeActionDefinition.Bool(v, "userZero", true)),
            v =>
            {
                if (RecipeActionDefinition.Bool(v, "userOnly", false) &&
                    RecipeActionDefinition.Bool(v, "systemOnly", false))
                    throw new RecipeValidationException("android.list-packages: userOnly e systemOnly são incompatíveis");
            }));
        Add(Sync("android.dumpsys.package", DeviceRisk.Leitura, [P("package", RecipeParamType.Package, false)],
            v => AdbCommands.DumpsysPackage(RecipeActionDefinition.OptionalString(v, "package"))));
        Add(Sync("android.settings.get", DeviceRisk.Leitura,
            [P("namespace", RecipeParamType.SettingsNamespace), P("key", RecipeParamType.SettingsKey)],
            v => AdbCommands.SettingsGet(RecipeActionDefinition.String(v, "namespace"), RecipeActionDefinition.String(v, "key"))));

        Add(new RecipeActionDefinition("android.install", DeviceRisk.Reversivel,
            [P("artifactId", RecipeParamType.ArtifactId)],
            async (v, context, ct) =>
            {
                if (context.ResolveArtifact is null)
                    throw new RecipeValidationException("android.install sem ArtifactStore ligado");
                var path = await context.ResolveArtifact(RecipeActionDefinition.String(v, "artifactId"), ct);
                return AdbCommands.Install(path);
            }));
        Add(Sync("android.uninstall", DeviceRisk.Destrutivo,
            [P("package", RecipeParamType.Package), P("keepData", RecipeParamType.Boolean, false)],
            v => AdbCommands.Uninstall(RecipeActionDefinition.String(v, "package"), RecipeActionDefinition.Bool(v, "keepData", true))));
        Add(Sync("android.disable-user", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.DisableUser(RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.enable", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.Enable(RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.install-existing", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.InstallExisting(RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.force-stop", DeviceRisk.Reversivel,
            [P("package", RecipeParamType.Package), P("userZero", RecipeParamType.Boolean, false)],
            v => AdbCommands.ForceStop(RecipeActionDefinition.String(v, "package"), RecipeActionDefinition.Bool(v, "userZero", true))));
        Add(Sync("android.trim-caches", DeviceRisk.Reversivel, [], _ => AdbCommands.TrimCaches()));
        Add(Sync("android.clear-cache-only", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.ClearCacheOnly(RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.settings.put", DeviceRisk.Reversivel,
            [P("namespace", RecipeParamType.SettingsNamespace), P("key", RecipeParamType.SettingsKey), P("value", RecipeParamType.SettingValue)],
            v => AdbCommands.SettingsPut(RecipeActionDefinition.String(v, "namespace"), RecipeActionDefinition.String(v, "key"), RecipeActionDefinition.String(v, "value"))));
        Add(Sync("android.settings.delete", DeviceRisk.Reversivel,
            [P("namespace", RecipeParamType.SettingsNamespace), P("key", RecipeParamType.SettingsKey)],
            v => AdbCommands.SettingsDelete(RecipeActionDefinition.String(v, "namespace"), RecipeActionDefinition.String(v, "key"))));
        Add(Sync("android.settings.restore", DeviceRisk.Reversivel,
            [P("namespace", RecipeParamType.SettingsNamespace), P("key", RecipeParamType.SettingsKey), P("value", RecipeParamType.SettingValue)],
            v =>
            {
                var ns = RecipeActionDefinition.String(v, "namespace");
                var key = RecipeActionDefinition.String(v, "key");
                var value = RecipeActionDefinition.String(v, "value");
                return value.Equals("null", StringComparison.OrdinalIgnoreCase)
                    ? AdbCommands.SettingsDelete(ns, key)
                    : AdbCommands.SettingsPut(ns, key, value);
            }));
        Add(Sync("android.appops.set", DeviceRisk.Reversivel,
            [P("package", RecipeParamType.Package), P("op", RecipeParamType.AppOp), P("mode", RecipeParamType.AppOpsMode)],
            v => AdbCommands.AppOpsSet(RecipeActionDefinition.String(v, "package"), RecipeActionDefinition.String(v, "op"), RecipeActionDefinition.String(v, "mode"))));
        Add(Sync("android.pm.grant", DeviceRisk.Reversivel,
            [P("package", RecipeParamType.Package), P("permission", RecipeParamType.Permission)],
            v => AdbCommands.PmGrant(RecipeActionDefinition.String(v, "package"), RecipeActionDefinition.String(v, "permission"))));
        Add(Sync("android.role.add-holder", DeviceRisk.Reversivel,
            [P("role", RecipeParamType.Role), P("package", RecipeParamType.Package)],
            v => AdbCommands.AddRoleHolder(RecipeActionDefinition.String(v, "role"), RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.role.remove-holder", DeviceRisk.Reversivel,
            [P("role", RecipeParamType.Role), P("package", RecipeParamType.Package)],
            v => AdbCommands.RemoveRoleHolder(RecipeActionDefinition.String(v, "role"), RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.set-home-activity", DeviceRisk.Reversivel, [P("component", RecipeParamType.Component)],
            v => AdbCommands.SetHomeActivity(RecipeActionDefinition.String(v, "component"))));
        Add(Sync("android.broadcast", DeviceRisk.Reversivel,
            [P("action", RecipeParamType.AndroidAction), P("component", RecipeParamType.Component, false)],
            v => AdbCommands.Broadcast(
                RecipeActionDefinition.String(v, "action"), RecipeActionDefinition.OptionalString(v, "component"))));
        Add(Sync("android.set-device-owner", DeviceRisk.Destrutivo, [P("component", RecipeParamType.Component)],
            v => AdbCommands.SetDeviceOwner(RecipeActionDefinition.String(v, "component"))));
        Add(Sync("android.keyevent", DeviceRisk.Reversivel, [P("keyEvent", RecipeParamType.KeyEvent)],
            v => AdbCommands.KeyEvent(RecipeActionDefinition.String(v, "keyEvent"))));
        Add(Sync("android.stay-awake", DeviceRisk.Reversivel, [P("enabled", RecipeParamType.Boolean)],
            v => AdbCommands.SetStayAwake(RecipeActionDefinition.Bool(v, "enabled", false))));
        Add(Sync("android.set-nfc", DeviceRisk.Reversivel, [P("enabled", RecipeParamType.Boolean)],
            v => AdbCommands.SetNfc(RecipeActionDefinition.Bool(v, "enabled", false))));
        Add(Sync("android.kill-background-apps", DeviceRisk.Reversivel, [], _ => AdbCommands.KillBackgroundApps()));
        Add(Sync("android.open-battery-optimization", DeviceRisk.Reversivel, [], _ => AdbCommands.OpenBatteryOptimizationSettings()));
        Add(Sync("android.open-url", DeviceRisk.Reversivel, [P("url", RecipeParamType.Url)],
            v => AdbCommands.OpenUrl(RecipeActionDefinition.String(v, "url"))));

        Add(Sync("android.overlay.enable-three-button", DeviceRisk.Reversivel, [],
            _ => AdbCommands.EnableThreeButtonOverlay()));
        Add(Sync("android.locksettings.disable", DeviceRisk.Reversivel, [],
            _ => AdbCommands.DisableLockSettings()));
        Add(Sync("android.app-links.disallow", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.SetAppLinksAllowed(RecipeActionDefinition.String(v, "package"), false)));
        Add(Sync("android.notification.allow-dnd", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.NotificationAllowDnd(RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.deviceidle.whitelist-add", DeviceRisk.Reversivel, [P("package", RecipeParamType.Package)],
            v => AdbCommands.DeviceIdleWhitelistAdd(RecipeActionDefinition.String(v, "package"))));
        Add(Sync("android.start-activity", DeviceRisk.Reversivel, [P("component", RecipeParamType.Component)],
            v => AdbCommands.StartActivity(RecipeActionDefinition.String(v, "component"))));
        Add(Sync("coruja.time-sync", DeviceRisk.Reversivel, [P("component", RecipeParamType.Component)],
            v => AdbCommands.BroadcastCorujaTime(
                RecipeActionDefinition.String(v, "component"), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));

        Add(new CompositeRecipeActionDefinition("coruja.set-device-owner", DeviceRisk.Destrutivo,
            [P("component", RecipeParamType.Component)],
            CorujaRecipeActions.SetDeviceOwnerAsync));
        Add(new CompositeRecipeActionDefinition("coruja.role.ensure", DeviceRisk.Reversivel,
            [P("role", RecipeParamType.Role), P("package", RecipeParamType.Package)],
            CorujaRecipeActions.EnsureRoleAsync));
        Add(new CompositeRecipeActionDefinition("coruja.cleanup.apply", DeviceRisk.Destrutivo,
            [P("ownerCreated", RecipeParamType.String), P("model", RecipeParamType.String)],
            CorujaRecipeActions.ApplyCleanupAsync,
            handlesOwnConfirmation: true));
        Add(new CompositeRecipeActionDefinition("coruja.verify-sms", DeviceRisk.Leitura,
            [P("package", RecipeParamType.Package)],
            CorujaRecipeActions.VerifySendSmsAsync));
        Add(new CompositeRecipeActionDefinition("coruja.import-config", DeviceRisk.Reversivel,
            [P("sourceDir", RecipeParamType.String), P("component", RecipeParamType.Component)],
            CorujaRecipeActions.ImportConfigAsync));
        Add(new CompositeRecipeActionDefinition("coruja.configure-cloud", DeviceRisk.Reversivel,
            [
                P("url", RecipeParamType.String), P("key", RecipeParamType.String),
                P("elderId", RecipeParamType.String), P("component", RecipeParamType.Component),
            ],
            CorujaRecipeActions.ConfigureCloudAsync));

        return new RecipeActionRegistry(actions);
    }
}
