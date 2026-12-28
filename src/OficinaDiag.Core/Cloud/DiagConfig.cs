using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OficinaDiag.Cloud;

/// <summary>
/// Local config persisted next to the exe (the tool is portable).
/// Holds the cloud endpoint, shop stamp and the Pro token (DPAPI-protected).
/// </summary>
public sealed class DiagConfig
{
    // Portable-first: junto do exe para quem corre o ZIP numa pen. Quando o
    // dir não é gravável (instalação MSIX/Store — pasta de instalação só de
    // leitura), cai para %APPDATA%\OficinaDiag — sem o fallback o tema, o
    // idioma e o token perdiam-se a cada arranque na versão da Store.
    // Onde vive o config. Injetável — `OFICINAOS_CONFIG_DIR` (variável de
    // processo, herdada pelos filhos) ou `RedirectTo` (seam de teste). O
    // default é o bin do projeto, que duas suites `dotnet test` em paralelo
    // partilhavam: uma apagava o ficheiro enquanto a outra o lia, e o
    // `DiagConfigTests` falhava sem que nada estivesse errado no código.
    private static string _root =
        Environment.GetEnvironmentVariable("OFICINAOS_CONFIG_DIR") ?? AppContext.BaseDirectory;

    internal static string Root => _root;

    private static string PortablePath =>
        System.IO.Path.Combine(_root, "oficinaos-diag.config.json");

    /// <summary>
    /// Muda a raiz do config e devolve a anterior (o `LogFile`/`AppLog` fazem
    /// o mesmo com o `diag.log`). Devolver a anterior permite ao teste repor
    /// o estado sem saber qual era.
    /// </summary>
    internal static string RedirectTo(string dir)
    {
        var anterior = _root;
        _root = dir;
        return anterior;
    }
    private static readonly string DefaultAppDataPath =
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OficinaDiag", "oficinaos-diag.config.json");

    private static string _appDataPath = DefaultAppDataPath;

    private static string AppDataPath => _appDataPath;

    private static string NormalizeDir(string path) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    internal static bool IsRootRedirected =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OFICINAOS_CONFIG_DIR"))
        || !string.Equals(NormalizeDir(_root), NormalizeDir(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);

    private static bool HasExplicitAppDataRedirect =>
        !string.Equals(_appDataPath, DefaultAppDataPath, StringComparison.OrdinalIgnoreCase);

    internal static string RedirectAppDataTo(string path)
    {
        var anterior = _appDataPath;
        _appDataPath = path;
        return anterior;
    }

    public const string DefaultCloudUrl = "https://cloud.oficinaos.app";

    public string CloudUrl { get; set; } =
        Environment.GetEnvironmentVariable("OFICINAOS_CLOUD_URL")
        ?? DefaultCloudUrl;

    // Preferências de UI — escolhidas no diálogo Opções.
    public string? Language { get; set; }  // "pt" | "en" | "es" | "fr" — null = auto (idioma do Windows)
    public string? Theme { get; set; }     // "system" | "claro" | "escuro"; legado "fluent" = seguir o Windows
    /// <summary>Perfil de utilização — particular | balcao | tecnico; null = primeira utilização.</summary>
    public string? Profile { get; set; }

    /// <summary>Nome opcional mostrado no rodapé do Estado («Atendido por …»).</summary>
    public string? AttendantName { get; set; }

    /// <summary>Última caixa normal da janela principal, em DIP. Null = ainda não há memória.</summary>
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }

    /// <summary>A janela estava maximizada quando fechou — a caixa acima é o tamanho a que volta ao restaurar.</summary>
    public bool WindowMaximized { get; set; }

    // Consentimento do modo técnico — só local, nunca sai do PC. Guarda a data
    // e a versão do texto aceite; se a versão do aviso subir, volta a perguntar.
    public DateTimeOffset? TechnicianConsentAt { get; set; }
    public int? TechnicianConsentVersion { get; set; }

    // Token Pro (relatórios IA) — nunca em claro no disco: guardamos a versão
    // cifrada com DPAPI (âmbito CurrentUser). Sem ele, o AI pede o token à vez.
    // RESOLVIDO (2026-10): a app só aceita o código de emparelhamento
    // (XXXX-YYYY), trocado na cloud por um token com scope "diag" — só serve
    // /reports/diagnostic. Um PC de bancada comprometido não pode publicar a
    // montra nem mexer no WhatsApp da loja. O DPAPI (CurrentUser) continua a
    // proteger contra cópia do ficheiro para outra máquina; contra outro
    // processo do mesmo utilizador, o scope é a segunda linha de defesa.
    public string? ShopTokenProtected { get; set; }

    /// <summary>Scope declarado quando o token foi emitido ("diag").</summary>
    public string? ShopTokenScope { get; set; }

    /// <summary>
    /// True quando o Load() encontrou um token pré-scope e o apagou — a UI
    /// usa-o para pedir novo emparelhamento em vez de falhar sem explicação.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LegacyTokenWiped { get; private set; }

    /// <summary>Nome devolvido pela Cloud no emparelhamento — só para apresentação local.</summary>
    public string? PairedShopName { get; set; }

    /// <summary>
    /// Número aleatório que conta as análises da oferta de Natal e os
    /// computadores com a mesma falha. Não vem do
    /// aparelho nem do computador: não identifica nenhum dos dois.
    /// </summary>
    public string? AiOfferInstallId { get; set; }

    /// <summary>A pessoa já aceitou que as medições sigam para a IA quando conversa com ela.</summary>
    public bool AiTalkAccepted { get; set; }

    /// <summary>
    /// Enviar à equipa os erros do programa. Null = ainda não se perguntou, e
    /// até haver resposta não se guarda nem envia nada.
    /// </summary>
    public bool? ReportProblems { get; set; }

    /// <summary>Devolve o número da oferta; cria e guarda um se faltar ou estiver estragado.</summary>
    public string GetOrCreateAiOfferInstallId()
    {
        if (AiOfferInstallId is not { Length: 32 } id || !id.All(char.IsAsciiHexDigitLower))
        {
            AiOfferInstallId = id = RandomNumberGenerator.GetHexString(32, lowercase: true);
            Save();
        }
        return id;
    }

    // Identidade da loja — carimbo do relatório para seguradora.
    // Guardada localmente; pedida na 1ª emissão e pré-preenchida depois.
    public string? ShopName { get; set; }
    public string? ShopNif { get; set; }
    public string? ShopPhone { get; set; }
    public string? ShopAddress { get; set; }

    /// <summary>
    /// RGPD: quantos dias o histórico local (IMT/seriais) é guardado.
    /// 0 = sem limite (só a pedido explícito da loja).
    /// </summary>
    public int HistoryRetentionDays { get; set; } = 90;

    /// <summary>URL http/https absoluto? Rejeita lixo que partiria `new Uri` no arranque.</summary>
    public static bool TryValidateCloudUrl(string? url, out Uri uri)
    {
        uri = null!;
        return Uri.TryCreate(url, UriKind.Absolute, out var u)
            && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
            && !string.IsNullOrEmpty(u.Host)
            && (uri = u) is not null;
    }

    /// <summary>http:// para fora de localhost — Bearer token e PII em claro na rede.</summary>
    public static bool IsInsecureUrl(Uri uri) =>
        // Uri.Host devolve IPv6 com parênteses ("[::1]") — a lista de nomes
        // recusava loopback legítimo. IsLoopback cobre localhost, 127.0.0.0/8
        // e ::1 de uma vez.
        uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;

    public string? GetShopToken()
    {
        // DPAPI só existe em Windows; noutros runtimes devolve null em vez
        // de PlatformNotSupported — a app é Windows-only, mas os testes não.
        if (string.IsNullOrEmpty(ShopTokenProtected) || !OperatingSystem.IsWindows()) return null;
        try
        {
            var raw = ProtectedData.Unprotect(
                Convert.FromBase64String(ShopTokenProtected), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch { return null; } // cifrado por outro utilizador/máquina — pede de novo
    }

    public void SetShopToken(string? token, string? scope = null)
    {
        // Sem DPAPI (não-Windows) não se guarda segredo nenhum em claro —
        // em vez de gravar desprotegido, o token simplesmente não fica.
        ShopTokenProtected = string.IsNullOrWhiteSpace(token) || !OperatingSystem.IsWindows() ? null
            : Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(token.Trim()), null, DataProtectionScope.CurrentUser));
        ShopTokenScope = token is null || ShopTokenProtected is null ? null : scope;
    }

    public static DiagConfig Load() =>
        LoadFrom(_root,
            IsRootRedirected && !HasExplicitAppDataRedirect ? null : AppDataPath,
            forcePortableRoot: IsRootRedirected);

    internal static DiagConfig LoadFrom(string rootDir, string? appDataPath, bool forcePortableRoot)
    {
        var portablePath = System.IO.Path.Combine(rootDir, "oficinaos-diag.config.json");
        string[] paths;
        if (appDataPath is null)
            paths = [portablePath];
        else if (File.Exists(portablePath))
            paths = File.Exists(appDataPath) && !CanWritePortable(rootDir, portablePath)
                ? [appDataPath, portablePath]
                : [portablePath, appDataPath];
        else
            paths = forcePortableRoot ? [portablePath, appDataPath] : [appDataPath];

        foreach (var path in paths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var cfg = JsonSerializer.Deserialize<DiagConfig>(File.ReadAllText(path));
                if (cfg is null) continue;
                // URL inválido não pode partir o arranque — volta ao default.
                if (!TryValidateCloudUrl(cfg.CloudUrl, out _))
                    cfg.CloudUrl = DefaultCloudUrl;
                // Temas retirados no redesenho DG-UX: uma preferência antiga
                // terminal/win95 passa a "fluent" sem erro. O ThemeManager trata
                // fluent como o alias legado do design único em modo sistema.
                if (cfg.Theme is "terminal" or "win95")
                    cfg.Theme = "fluent";
                // Token guardado antes dos scopes ("full" da loja) — demasiado
                // poder para um PC de bancada. Apaga-se e pede emparelhamento;
                // o código XXXX-YYYY emite um token "diag" de privilégio mínimo.
                if (cfg.ShopTokenProtected is not null && cfg.ShopTokenScope != "diag")
                {
                    cfg.ShopTokenProtected = null;
                    cfg.ShopTokenScope = null;
                    cfg.LegacyTokenWiped = true;
                }
                return cfg;
            }
            catch { /* corrupt config → try the next location / defaults */ }
        }
        return new DiagConfig();
    }

    public void Save() =>
        SaveTo(_root,
            IsRootRedirected && !HasExplicitAppDataRedirect ? null : AppDataPath,
            forcePortableRoot: IsRootRedirected);

    internal void SaveTo(string rootDir, string? appDataPath, bool forcePortableRoot)
    {
        var json = JsonSerializer.Serialize(this);
        var portablePath = System.IO.Path.Combine(rootDir, "oficinaos-diag.config.json");
        var usePortableFirst = forcePortableRoot || File.Exists(portablePath);

        if (usePortableFirst)
        {
            if (!IsReadOnlyFile(portablePath) && TryWriteAtomic(portablePath, json))
                return;
            if (appDataPath is not null && TryWriteAtomic(appDataPath, json))
                return;
        }
        else
        {
            if (appDataPath is not null && TryWriteAtomic(appDataPath, json))
                return;
            if (!IsReadOnlyFile(portablePath) && TryWriteAtomic(portablePath, json))
                return;
        }

        // Dupla falha (disco cheio, ACLs): sem registo o técnico reemparelhava a
        // loja a cada arranque sem perceber porquê — o suporte lê-o no diag.log.
        Log.AppLog.Write("DiagConfig.Save: nem portable nem AppData graváveis — alterações perdidas nesta sessão");
    }

    private static bool IsReadOnlyFile(string path)
    {
        try { return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; }
        catch { return false; }
    }

    private static bool CanWritePortable(string rootDir, string portablePath)
    {
        if (IsReadOnlyFile(portablePath)) return false;
        try
        {
            var probe = System.IO.Path.Combine(rootDir, $".write-probe-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch { return false; }
    }

    /// <summary>tmp+rename — um crash a meio da escrita não deixa JSON truncado.</summary>
    private static bool TryWriteAtomic(string path, string content)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path);
            if (dir is not null) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}
