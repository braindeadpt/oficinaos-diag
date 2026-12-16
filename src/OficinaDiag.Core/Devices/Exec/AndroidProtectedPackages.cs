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

    public static bool IsCritical(string packageName) =>
        CriticalPackages.Contains(packageName);

    public static IReadOnlyCollection<string> All => CriticalPackages.ToArray();
}
