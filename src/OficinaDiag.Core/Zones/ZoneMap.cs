namespace OficinaDiag.Zones;

/// <summary>
/// Mapa teste → zona do aparelho. A UI usa-o para pôr cada problema no sítio
/// do telemóvel; chaves desconhecidas ficam de fora (null) em vez de inventar
/// uma localização.
/// </summary>
public static class ZoneMap
{
    public static readonly DeviceZone[] AllZones =
    [
        DeviceZone.Screen,
        DeviceZone.Back,
        DeviceZone.Frame,
        DeviceZone.Cameras,
        DeviceZone.Buttons,
        DeviceZone.Port,
        DeviceZone.Sim,
        DeviceZone.Interior,
    ];

    /// <summary>Zonas que o checklist físico consegue avaliar sem abrir o aparelho.</summary>
    public static readonly DeviceZone[] AspectZones =
        AllZones.Where(z => z != DeviceZone.Interior).ToArray();

    public static DeviceZone? ForTest(string key)
    {
        var direct = key switch
        {
            // Ecrã e toque.
            "test.screen" or "test.touch" or "test.edges" or "test.touchrate"
                or "test.brightness" or "sensor.multitouch"
                or "screen.specs" or "display" or "checklist.screen_visual"
                => DeviceZone.Screen,

            // Traseira e estrutura exterior.
            "checklist.backglass"
                => DeviceZone.Back,

            "checklist.frame"
                => DeviceZone.Frame,

            // Câmaras.
            "test.camera_front" or "test.camera_back" or "checklist.cameras"
                => DeviceZone.Cameras,

            // Botões físicos.
            "checklist.buttons"
                => DeviceZone.Buttons,

            // Porta de carga/dados — folga, pinos e quedas de ligação.
            "checklist.charge_port" or "power.charge" or "usb.stability" or "perf.usb"
                => DeviceZone.Port,

            // SIM e rede celular.
            "checklist.sim_tray" or "device.sim" or "device.telephony" or "device.baseband"
                => DeviceZone.Sim,

            // Interior: bateria, temperatura, áudio, vibração, placa e sensores.
            "device.wifi" or "device.bluetooth" or "power.temp"
                or "power.resistance" or "power.thermal"
                or "perf.battery" or "perf.current" or "perf.thermal" or "perf.throttle"
                or "logs.panics" or "logs.crashes" or "logs.thermal" or "thermal.status" or "sensor.speaker" or "sensor.earpiece"
                or "sensor.mic" or "sensor.vibrate"
                or "checklist.speaker" or "checklist.earpiece" or "checklist.mic"
                or "checklist.biometrics" or "checklist.liquid" or "test.gpu" or "test.gps"
                or "sensor.accel" or "sensor.gyro" or "sensor.orient" or "sensor.light"
                or "memory" or "sensors" or "storage" or "storage.wear"
                => DeviceZone.Interior,

            _ => (DeviceZone?)null,
        };
        if (direct is not null) return direct;

        // Todas as leituras battery.* pertencem fisicamente à célula/placa de
        // alimentação — inclusive série, fabrico e a troca detetada pelo histórico.
        // O fallback evita que uma métrica nova da bateria nasça sem zona.
        if (key.StartsWith("battery.", StringComparison.Ordinal)) return DeviceZone.Interior;
        if (key.StartsWith("storage.", StringComparison.Ordinal)) return DeviceZone.Interior;
        return null;
    }

    /// <summary>Chave L10n curta da zona — a UI traduz, o Core não compõe frases.</summary>
    public static string L10nKey(DeviceZone zone) => zone switch
    {
        DeviceZone.Screen => "zone.screen",
        DeviceZone.Back => "zone.back",
        DeviceZone.Frame => "zone.frame",
        DeviceZone.Cameras => "zone.cameras",
        DeviceZone.Buttons => "zone.buttons",
        DeviceZone.Port => "zone.port",
        DeviceZone.Sim => "zone.sim",
        DeviceZone.Interior => "zone.interior",
        _ => "zone.unknown",
    };
}
