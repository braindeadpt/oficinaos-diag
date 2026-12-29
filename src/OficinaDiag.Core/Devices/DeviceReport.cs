using System.Text.Json.Serialization;

namespace OficinaDiag.Devices;

/// <summary>A single check inside a scan — what the AI report and the UI consume.</summary>
public sealed class CheckResult
{
    /// <summary>pass | warn | fail | info | skipped | unavailable —
    /// skipped = a leitura existe mas falhou/ficou por correr (conta para a
    /// cobertura); unavailable = o aparelho não tem a medição (nunca conta).</summary>
    public string Status { get; set; } = "info";
    public string? Value { get; set; }
    public string? Detail { get; set; }
}

/// <summary>Ambient battery readout for the header ticker — polled while a device is connected.</summary>
public sealed record LiveTelemetry(int? Milliamps, double? Volts, double? TempC, int? Percent,
    bool? Charging, double? NegotiatedWatts = null, double? SocTempC = null,
    /// <summary>Frequência média de CPU em MHz — só a bancada de perfil a recolhe (iOS nunca expõe).</summary>
    double? CpuFreqMhz = null);

/// <summary>Device identity block — mirrors the cloud /reports/diagnostic contract.</summary>
public sealed class DeviceIdentity
{
    public string? Brand { get; set; }
    public string? Model { get; set; }
    /// <summary>Nome de marketing resolvido (prop ou tabela) — "Galaxy S23 Ultra" em vez de "SM-S918B".</summary>
    public string? MarketingName { get; set; }
    public string? Os { get; set; }
    public string? OsVersion { get; set; }
    public string? Serial { get; set; }
}

/// <summary>
/// A complete scan. Serializes to the JSON contract the cloud
/// /reports/diagnostic and /intake endpoints accept.
/// </summary>
public sealed class DeviceReport
{
    // Só um relatório começado nesta sessão pode criar a primeira entrada.
    // A autorização não viaja com o JSON nem sobrevive à primeira gravação.
    [JsonIgnore]
    internal bool PendingManualHistory { get; set; }

    [JsonIgnore]
    internal string? ManualRevision { get; set; }

    // O USB identifica o iPhone por UDID, mas o relatório mostra a série Apple.
    // A ligação pertence à leitura concluída, não ao aparelho selecionado depois.
    [JsonIgnore]
    internal string? IosConnectionId { get; set; }

    public static DeviceReport CreateManual(string platform, string? serial) => new()
    {
        Platform = platform,
        Device = { Serial = serial },
        PendingManualHistory = true,
    };

    public string Tool { get; set; } = "oficinaos-diag";
    public string ToolVersion { get; set; } =
        // O Core tem a sua própria versão: quem manda é a da app publicada
        // (o `/p:Version=` injeta no executável, não nesta biblioteca).
        (System.Reflection.Assembly.GetEntryAssembly()
            ?? System.Reflection.Assembly.GetExecutingAssembly()).GetName().Version?.ToString(3)
        ?? "0.0.0";
    public DateTimeOffset CollectedAt { get; set; } = DateTimeOffset.UtcNow;

    public string Platform { get; set; } = "unknown"; // android | ios
    public DeviceIdentity Device { get; set; } = new();

    /// <summary>Check name → result. Sent verbatim to the AI report endpoint.</summary>
    /// <remarks>
    /// Populate (não Replace): com setter privado o STJ criava um Dictionary
    /// novo com o comparer por defeito — o OrdinalIgnoreCase perdia-se no
    /// round-trip do histórico e lookups case-insensitive falhavam.
    /// </remarks>
    [JsonInclude]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, CheckResult> Results { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raw key/value grabs kept for debugging — never sent to the AI.</summary>
    [JsonIgnore]
    public Dictionary<string, string> Raw { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tail dos logs de crash/panic do dispositivo — enviado à IA para
    /// interpretação (iOS panics = suspeita de hardware; app crashes = info).
    /// </summary>
    public string? LogsText { get; set; }

    /// <summary>
    /// Apps de vigilância conhecidas. <c>null</c> = não verificado; vazia = nenhuma da lista.
    /// Fica FORA de Results e do JSON de propósito: quem traz o telemóvel pode ser quem
    /// o vigia. Não pode chegar ao talão, ao cliente, à Cloud, à IA nem ao histórico.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<WatchApp>? WatchApps { get; set; }

    /// <summary>Apps de fora da Play Store cuja assinatura não se conseguiu ler. <c>null</c> = nem a lista delas se leu. Fora do JSON pelo mesmo motivo.</summary>
    [JsonIgnore]
    public IReadOnlyList<string>? UnverifiedApps { get; set; }

    /// <summary>Apps que podem ler o ecrã (acessibilidade), sem as de sistema nem as de <see cref="WatchApps"/>. <c>null</c> = não lido. Fora do JSON pelo mesmo motivo.</summary>
    [JsonIgnore]
    public IReadOnlyList<string>? ScreenReaders { get; set; }

    public string? Notes { get; set; }

    /// <summary>Nota curta por zona do checklist físico (ex.: sítio do defeito). Local/histórico; não é enviada como campo próprio.</summary>
    [JsonInclude]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, string> ChecklistNotes { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// "sale" quando o técnico marca a avaliação como retoma/compra (ou o
    /// cliente envia para venda); "repair"/null = reparação (o default da Cloud).
    /// "maintenance" é aceite no /reports/diagnostic para o relatório IA de
    /// manutenção — a app envia-o como override do pedido, sem o gravar aqui.
    /// </summary>
    public string? Purpose { get; set; }

    /// <summary>
    /// Fotos de bancada anexadas pelo técnico — paths locais, embutidas em
    /// base64 só na renderização HTML. Não viajam para a cloud (os payloads
    /// de intake/IA são construídos campo a campo, sem este).
    /// </summary>
    [JsonInclude]
    public List<string> PhotoPaths { get; private set; } = [];

    /// <summary>
    /// Limpeza/otimização medida (antes/ações/depois). Fica FORA de Results
    /// porque não é um check de diagnóstico: inflaria a cobertura do
    /// Grader e apareceria nas vistas cliente/seguro. Serializa no JSON da
    /// cloud (campo aditivo — o schema zod do lado dela ignora chaves
    /// desconhecidas) e também no histórico local, como qualquer relatório
    /// guardado.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Maintenance.MaintenanceReport? Maintenance { get; set; }

    // No timeout do scan iOS a task órfã pode continuar a chamar Set() —
    // o gate torna essa escrita segura e o snapshot dá uma cópia estável.
    private readonly object _gate = new();

    // Uma leitura manual recuperada ainda precisa de ser repetida para
    // poder provar uma mudança. Não altera o contrato enviado para a Cloud.
    private readonly Dictionary<string, CheckResult> _inherited = new(StringComparer.OrdinalIgnoreCase);
    public bool WasCarriedOver(string key) =>
        _inherited.TryGetValue(key, out var saved) && Results.TryGetValue(key, out var current)
        && ReferenceEquals(saved, current);

    public void Set(string key, string status, string? value, string? detail = null)
    {
        lock (_gate)
            Results[key] = new CheckResult { Status = status, Value = value, Detail = detail };
    }

    /// <summary>
    /// Remove uma chave — o HealthScore.Apply usa-a para apagar a entrada
    /// de uma categoria que ficou sem medições depois de já ter pontuado
    /// (um "100/100" velho no JSON/HTML já não entraria no total).
    /// </summary>
    public void Remove(string key)
    {
        lock (_gate)
            Results.Remove(key);
    }

    // Namespaces que um re-scan NÃO volta a produzir — checklist manual,
    // teste no ecrã, bancada de potência, perfil de desempenho e o
    // checklist de serviço (tpl.*/service.template). Tudo o resto
    // (battery.*, security.*, device.*, derivados como battery.swap)
    // é refeito na recolha e não pode ser arrastado de um scan anterior.
    private static readonly string[] ManualPrefixes = ["checklist.", "test.", "sensor.", "power.", "perf.", "tpl.", "service."];

    /// <summary>
    /// Chave de resultado escrita à mão (checklist, teste no ecrã, bancada,
    /// perfil, checklist de serviço) — o que um scan novo não reproduz.
    /// </summary>
    public static bool IsManualKey(string key) =>
        ManualPrefixes.Any(key.StartsWith) || key == "usb.stability";

    /// <summary>
    /// O relatório tem trabalho manual — base do aviso que o scan mostra
    /// antes de substituir um relatório SEM aparelho associado: sem
    /// identificador não há como provar que os dados são do telemóvel que
    /// acabou de ligar, por isso a cópia fica a cargo do técnico.
    /// </summary>
    public bool HasManualData() =>
        Notes is not null || PhotoPaths.Count > 0 || Maintenance is not null
        || Purpose is not null || LogsText is not null
        || Results.Keys.Any(IsManualKey);

    /// <summary>
    /// Copia para ESTE relatório os resultados manuais de
    /// <paramref name="previous"/> que aqui não existem — checklist,
    /// teste no ecrã e bancada — mais os anexos do checklist (notas,
    /// finalidade, fotos). Chamado quando um novo scan substitui o
    /// relatório do mesmo aparelho: sem isto as medições manuais
    /// perdiam-se; com chaves a mais arrastava-se hardware obsoleto.
    /// </summary>
    public void PreserveManualFrom(DeviceReport previous)
    {
        foreach (var kv in previous.Results)
            // service.delivery é um evento do scan em que foi marcado — um
            // re-scan significa trabalho em curso e não pode nascer «entregue».
            if (kv.Key != "service.delivery" && !Results.ContainsKey(kv.Key) && IsManualKey(kv.Key))
                _inherited[kv.Key] = Results[kv.Key] = kv.Value;
        Notes ??= previous.Notes;
        foreach (var kv in previous.ChecklistNotes)
            ChecklistNotes.TryAdd(kv.Key, kv.Value);
        Purpose ??= previous.Purpose;
        PhotoPaths.AddRange(previous.PhotoPaths.Where(p => !PhotoPaths.Contains(p)));
        // A limpeza medida sobrevive ao re-scan: é trabalho manual do técnico,
        // como o checklist — um novo scan não a reproduz.
        Maintenance ??= previous.Maintenance;
    }

    /// <summary>Cópia consistente de <see cref="Results"/> — os CheckResult são
    /// partilhados mas nunca mutados (Set substitui sempre o objeto inteiro).</summary>
    public Dictionary<string, CheckResult> SnapshotResults()
    {
        lock (_gate)
            return new Dictionary<string, CheckResult>(Results, Results.Comparer);
    }
}
