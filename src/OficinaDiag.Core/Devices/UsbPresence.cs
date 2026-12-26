using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using OficinaDiag.Log;

namespace OficinaDiag.Devices;

/// <summary>Um aparelho USB tal como o Windows o vê agora.</summary>
/// <param name="Class">Classe do Windows (WPD, HIDClass, USB...).</param>
/// <param name="Error">Código do Gestor de Dispositivos; 43 é «o aparelho não respondeu como devia».</param>
internal sealed partial record UsbPresence(string Id, string Name = "", string Class = "", int Error = 0)
{
    /// <summary>
    /// Quando o aparelho não chega a identificar-se, o Windows inventa-lhe um
    /// fabricante a zeros («Unknown USB Device», usb.inf).
    /// </summary>
    internal bool Failed => Error == 43 || Has("VID_0000&PID_");

    /// <summary>Android ligado que partilha ficheiros ou depuração, ou iPhone em iOS normal.</summary>
    internal bool IsPhone => !Failed
        && (Class.Equals("WPD", StringComparison.OrdinalIgnoreCase)
            || Class.Equals("AndroidUsbDeviceClass", StringComparison.OrdinalIgnoreCase)
            || Has("VID_04E8&PID_6860") || Has("VID_05AC&PID_129") || Has("VID_05AC&PID_12A"));

    /// <summary>A ligação que o adb usa, com ou sem driver instalado.</summary>
    private bool IsDebugging => Class.Equals("AndroidUsbDeviceClass", StringComparison.OrdinalIgnoreCase)
        || Has("&ADB") || AdbWord().IsMatch(Name);

    /// <summary>Palavra inteira: «Mobile Broadband» também tem as letras adb.</summary>
    [GeneratedRegex(@"\bADB\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AdbWord();

    /// <summary>
    /// Nome do Android que partilha ficheiros sem mostrar a depuração USB. Null quando
    /// não há nenhum, quando não se conseguiu ler ou quando a depuração já aparece.
    /// </summary>
    internal static string? AndroidWithoutDebugging(IReadOnlyList<UsbPresence>? now)
    {
        if (now is null || now.Any(d => d.IsDebugging)) return null;
        // Uma câmara também partilha ficheiros: quem se diz Android passa à frente.
        return now.Where(d => !d.Failed && !d.Has("VID_05AC") && !string.IsNullOrWhiteSpace(d.Name)
                && d.Class.Equals("WPD", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.Has("ANDROID")).FirstOrDefault()?.Name.Trim();
    }

    private bool Has(string text) => Id.Contains(text, StringComparison.OrdinalIgnoreCase);

    private static bool _failedBefore;

    /// <summary>O que está ligado por USB agora; null quando o Windows não deixa saber.</summary>
    internal static IReadOnlyList<UsbPresence>? Read()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        try
        {
            var found = new List<UsbPresence>();
            using var searcher = new ManagementObjectSearcher(
                @"SELECT Name, DeviceID, PNPClass, ConfigManagerErrorCode, Present FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\VID%'");
            using var rows = searcher.Get();
            foreach (var row in rows)
            {
                using (row)
                {
                    if (row["Present"] is false || row["DeviceID"] is not string id) continue;
                    found.Add(new UsbPresence(id, row["Name"] as string ?? "", row["PNPClass"] as string ?? "",
                        Convert.ToInt32(row["ConfigManagerErrorCode"] ?? 0)));
                }
            }
            _failedBefore = false;
            return found;
        }
        catch (Exception ex)
        {
            // Lê-se de dois em dois segundos: só a primeira falha seguida fica no registo.
            if (!_failedBefore) AppLog.Exception("UsbPresence.Read", ex);
            _failedBefore = true;
            return null;
        }
    }
}
