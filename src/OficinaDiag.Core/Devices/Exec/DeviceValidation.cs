using System.Net;
using System.Text.RegularExpressions;

namespace OficinaDiag.Devices.Exec;

/// <summary>
/// Validação fechada dos argumentos que atravessam a fronteira do PC para o
/// dispositivo. Tudo o que é dinâmico é validado aqui antes de ser montado
/// num comando tipado — nunca se confia em strings vindas da Cloud, do UI ou
/// de uma saída anterior do adb.
/// </summary>
internal static class DeviceValidation
{
    private static readonly Regex SerialChars = new(@"\A[A-Za-z0-9][A-Za-z0-9._:@-]{0,127}\z", RegexOptions.Compiled);
    private static readonly Regex UdidChars = new(@"\A[0-9a-fA-F]{8,40}(-[0-9a-fA-F]{1,16})*\z", RegexOptions.Compiled);
    private static readonly Regex PackageChars = new(@"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)*\z", RegexOptions.Compiled);
    private static readonly Regex PropChars = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z", RegexOptions.Compiled);
    private static readonly Regex SettingsKeyChars = new(@"\A[A-Za-z][A-Za-z0-9_]{0,127}\z", RegexOptions.Compiled);
    private static readonly Regex SettingValueChars = new(@"\A[A-Za-z0-9_.:,+\-]{1,128}\z", RegexOptions.Compiled);
    private static readonly Regex PermissionChars = new(@"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+\z", RegexOptions.Compiled);
    private static readonly Regex OpChars = new(@"\A[A-Z][A-Z0-9_]{1,63}\z", RegexOptions.Compiled);
    private static readonly Regex ActionChars = new(@"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+\z", RegexOptions.Compiled);
    private static readonly Regex ExtraNameChars = new(@"\A[A-Za-z][A-Za-z0-9_.-]{0,127}\z", RegexOptions.Compiled);
    private static readonly Regex HostChars = new(@"\A(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(?:\.(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?))*\z", RegexOptions.Compiled);
    private static readonly Regex WindowsDrivePath = new(@"\A[A-Za-z]:[\\/].+\z", RegexOptions.Compiled);

    private static readonly string[] RoleNames =
    [
        "android.app.role.HOME",
        "android.app.role.BROWSER",
        "android.app.role.DIALER",
        "android.app.role.CALL_SCREENING",
        "android.app.role.SMS",
    ];

    public static bool IsValidAdbSerial(string? serial) =>
        !string.IsNullOrWhiteSpace(serial) && SerialChars.IsMatch(serial);

    public static bool IsValidIosUdid(string? udid) =>
        !string.IsNullOrWhiteSpace(udid) && UdidChars.IsMatch(udid);

    public static bool IsValidPackageName(string? package) =>
        !string.IsNullOrWhiteSpace(package) &&
        package.Length <= 200 && PackageChars.IsMatch(package);

    private static readonly Regex IosBundleChars = new(
        @"\A[A-Za-z0-9][A-Za-z0-9_-]*(\.[A-Za-z0-9][A-Za-z0-9_-]*)+\z", RegexOptions.Compiled);

    public static bool IsValidIosBundleId(string? bundleId) =>
        !string.IsNullOrWhiteSpace(bundleId) &&
        bundleId.Length <= 200 && IosBundleChars.IsMatch(bundleId);

    public static bool IsValidPropName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && PropChars.IsMatch(name);

    public static bool IsValidSettingsNamespace(string? ns) =>
        ns is "system" or "secure" or "global";

    public static bool IsValidSettingsKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && SettingsKeyChars.IsMatch(key);

    public static bool IsValidSettingValue(string? value) =>
        !string.IsNullOrEmpty(value) && SettingValueChars.IsMatch(value);

    public static bool IsValidPermission(string? permission) =>
        !string.IsNullOrWhiteSpace(permission) && PermissionChars.IsMatch(permission);

    public static bool IsValidAppOp(string? op) =>
        !string.IsNullOrWhiteSpace(op) && OpChars.IsMatch(op);

    public static bool IsValidAppOpsMode(string? mode) =>
        mode is "allow" or "deny" or "ignore" or "default" or "foreground";

    public static bool IsValidAndroidAction(string? action) =>
        !string.IsNullOrWhiteSpace(action) && ActionChars.IsMatch(action);

    public static bool IsValidExtraName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && ExtraNameChars.IsMatch(name);

    public static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253)
            return false;
        return IPAddress.TryParse(host, out _) || HostChars.IsMatch(host);
    }

    public static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    public static bool IsValidPairingCode(string? code) =>
        code is not null && code.Length == 6 && code.All(char.IsDigit);

    public static bool IsValidRoleName(string? role) =>
        RoleNames.Contains(role, StringComparer.Ordinal);

    public static string NormalizeRoleName(string role)
    {
        var full = role.StartsWith("android.app.role.", StringComparison.Ordinal)
            ? role
            : "android.app.role." + role;
        if (!IsValidRoleName(full))
            throw new ArgumentException("Role Android desconhecido.", nameof(role));
        return full;
    }

    public static bool IsValidComponentName(string? component)
    {
        if (string.IsNullOrWhiteSpace(component) || component.Length > 512)
            return false;
        var slash = component.IndexOf('/');
        if (slash <= 0 || slash == component.Length - 1)
            return false;
        var package = component[..slash];
        var cls = component[(slash + 1)..];
        if (!IsValidPackageName(package) || cls.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '.')))
            return false;
        if (cls.StartsWith('.'))
            return cls.Length > 1 && cls[1..].Split('.', StringSplitOptions.None)
                .All(static part => part.Length > 0 && char.IsLetter(part[0]));
        if (cls.StartsWith(package + ".", StringComparison.Ordinal))
            return IsValidPackageName(cls);
        // A Coruja publicada mudou de applicationId para pt.oficinaos.coruja,
        // mas as classes Java herdadas do projeto continuam em org.abueloos.os.
        // É a única exceção conhecida e fica nomeada — não uma abertura genérica.
        return package == "pt.oficinaos.coruja"
            && cls.StartsWith("org.abueloos.os.", StringComparison.Ordinal)
            && IsValidPackageName(cls);
    }

    public static bool IsValidRemoteTmpPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        path.StartsWith("/data/local/tmp/", StringComparison.Ordinal) &&
        path.Length <= 256 &&
        !path.Contains("..", StringComparison.Ordinal) &&
        path.Skip("/data/local/tmp/".Length).All(static c =>
            char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '/');

    public static bool IsValidLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return false;
        return Path.IsPathRooted(path) || WindowsDrivePath.IsMatch(path) ||
            (!path.StartsWith('/') && !path.Contains("..", StringComparison.Ordinal));
    }

    public static bool IsSafeUrlForShell(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048)
            return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            return false;
        // O URL é colocado entre plicas dentro do shell remoto: a plica é o
        // único byte capaz de sair dessa citação. Espaço/novas linhas não são
        // esperados em URLs IPC e complicam a leitura de erros.
        return !url.Contains('\'') && !url.Any(char.IsWhiteSpace);
    }

    public static bool IsSafeShellToken(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 256 &&
        value.All(static c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or '+' or '=' or '/');

    public static string RequirePackage(string package)
    {
        if (!IsValidPackageName(package))
            throw new ArgumentException("Nome de pacote Android inválido.", nameof(package));
        return package;
    }

    public static string RequireComponent(string component)
    {
        if (!IsValidComponentName(component))
            throw new ArgumentException("Componente Android inválido — esperado pacote/Classe.", nameof(component));
        return component;
    }

    public static string RequireSettingsNamespace(string ns)
    {
        if (!IsValidSettingsNamespace(ns))
            throw new ArgumentException("Namespace settings inválido — system, secure ou global.", nameof(ns));
        return ns;
    }

    public static string RequireSettingsKey(string key)
    {
        if (!IsValidSettingsKey(key))
            throw new ArgumentException("Chave settings inválida.", nameof(key));
        return key;
    }

    public static string RequireSettingValue(string value)
    {
        if (!IsValidSettingValue(value))
            throw new ArgumentException("Valor settings contém caracteres não permitidos.", nameof(value));
        return value;
    }

    public static string RequireRemoteTmpPath(string path)
    {
        if (!IsValidRemoteTmpPath(path))
            throw new ArgumentException("Caminho remoto fora de /data/local/tmp/ ou com caracteres inválidos.", nameof(path));
        return path;
    }

    public static string RequireLocalPath(string path)
    {
        if (!IsValidLocalPath(path))
            throw new ArgumentException("Caminho local inválido.", nameof(path));
        return path;
    }

    public static string RequireHost(string host)
    {
        if (!IsValidHost(host))
            throw new ArgumentException("Host inválido.", nameof(host));
        return host;
    }

    public static int RequirePort(int port)
    {
        if (!IsValidPort(port))
            throw new ArgumentOutOfRangeException(nameof(port), "Porta fora de 1..65535.");
        return port;
    }
}
