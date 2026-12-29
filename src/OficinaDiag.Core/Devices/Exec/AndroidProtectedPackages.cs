namespace OficinaDiag.Devices.Exec;

/// <summary>
/// Lista única de pacotes Android críticos. O DeviceExec consulta-a na
/// fronteira da execução — mesmo que um chamador futuro salte as regras do
/// gestor, Uninstall/DisableUser recusam sempre estes pacotes.
/// </summary>
public static class AndroidProtectedPackages
{
    // Nunca desbloqueáveis por esta via: SO, UI, instalador e GMS/GSF. O launcher
    // atual continua a ser contextual (resolve-activity) porque muda por aparelho.
    private static readonly HashSet<string> CriticalPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "android",
        "com.android.systemui",
        "com.android.settings",
        "com.android.packageinstaller",
        "com.google.android.gms",
        "com.google.android.gsf",
    };

    public const string GoogleVoice = "com.google.android.tts";

    /// <summary>A Coruja abre-o em «LEVAR-ME A CASA».</summary>
    public const string GoogleMaps = "com.google.android.apps.maps";

    // Sem estas o telemóvel deixa de telefonar, de abrir páginas, de falar, de
    // ouvir ou de ensinar o caminho para casa. O gestor de aplicações deixa-as à pessoa; o agente nunca as tira.
    private static readonly HashSet<string> NeededPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        GoogleVoice, "com.samsung.SMT", "com.google.android.googlequicksearchbox",
        "com.android.vending", "com.android.chrome", "com.google.android.webview",
        "com.android.dialer", "com.google.android.dialer", "com.samsung.android.dialer",
        "com.android.contacts", "com.google.android.contacts", "com.samsung.android.app.contacts",
        "com.android.mms", "com.google.android.apps.messaging", "com.samsung.android.messaging",
        "com.android.stk", GoogleMaps,
    };

    public static bool IsNeeded(string packageName) =>
        IsCritical(packageName) || NeededPackages.Contains(packageName);

    public static bool IsCritical(string packageName) =>
        CriticalPackages.Contains(packageName);

    public static IReadOnlyCollection<string> All => CriticalPackages.ToArray();
}
