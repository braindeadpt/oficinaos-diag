namespace OficinaDiag.Grading;

/// <summary>
/// Área funcional fina de um check — o que o cliente percebe. Mais fina que
/// <see cref="FunctionalTestGroup"/> (que serve o agrupamento visual e a
/// cobertura): biometria não é «câmaras e som», falhas de sistema e o teste
/// gráfico não são «aquece».
/// </summary>
public enum IssueArea
{
    Screen, Battery, Charging, Thermal, Connectivity, Sim, Camera, Audio,
    Biometrics, Sensors, Storage, Exterior, Security, System, Graphics, Generic,
}

/// <summary>
/// O único mapa de chave para área. O texto mostrado ao cliente e a área do
/// título do resumo saem da chave que falhou — nunca do grupo visual, que é
/// demasiado grosso para dizer a causa certa.
/// </summary>
public static class IssueAreas
{
    public static IssueArea ForKey(string key) => key switch
    {
        "test.screen" or "test.touch" or "test.edges" or "test.touchrate"
            or "test.brightness" or "sensor.multitouch" or "checklist.screen_visual"
            or "display" or "screen.specs" => IssueArea.Screen,
        "power.resistance" or "perf.battery" or "perf.current" => IssueArea.Battery,
        "power.charge" or "usb.stability"
            or "perf.usb" or "checklist.charge_port" => IssueArea.Charging,
        "perf.thermal" or "perf.throttle" or "logs.thermal" or "battery.temp"
            or "battery.temperature" or "power.temp" or "power.thermal" or "thermal.status" => IssueArea.Thermal,
        "test.gpu" => IssueArea.Graphics,
        "logs.panics" or "logs.crashes" => IssueArea.System,
        "device.wifi" or "device.bluetooth" => IssueArea.Connectivity,
        "device.sim" or "device.telephony" or "device.baseband"
            or "checklist.sim_tray" => IssueArea.Sim,
        "test.camera_front" or "test.camera_back" or "checklist.cameras" => IssueArea.Camera,
        "sensor.speaker" or "sensor.earpiece" or "sensor.mic"
            or "checklist.speaker" or "checklist.earpiece" or "checklist.mic" => IssueArea.Audio,
        "checklist.biometrics" => IssueArea.Biometrics,
        "sensors" or "sensor.accel" or "sensor.gyro" or "sensor.orient" or "sensor.light"
            or "sensor.vibrate" or "test.gps" => IssueArea.Sensors,
        "memory" or "storage" => IssueArea.Storage,
        "checklist.frame" or "checklist.backglass" or "checklist.buttons"
            or "checklist.liquid" => IssueArea.Exterior,
        "device.activation" => IssueArea.Security,
        _ when key.StartsWith("battery.", StringComparison.Ordinal) => IssueArea.Battery,
        _ when key.StartsWith("storage.", StringComparison.Ordinal) => IssueArea.Storage,
        _ when key.StartsWith("security.", StringComparison.Ordinal) => IssueArea.Security,
        _ => IssueArea.Generic,
    };

    /// <summary>Chave L10n do título do problema na vista cliente.</summary>
    public static string CustomerTitleKey(IssueArea area) => area switch
    {
        IssueArea.Screen => "client.issue.screen.title",
        IssueArea.Battery => "client.issue.battery.title",
        IssueArea.Charging => "client.issue.charging.title",
        IssueArea.Thermal => "client.issue.thermal.title",
        IssueArea.Connectivity => "client.issue.connectivity.title",
        IssueArea.Sim => "client.issue.sim.title",
        IssueArea.Camera => "client.issue.camera.title",
        IssueArea.Audio => "client.issue.audio.title",
        IssueArea.Biometrics => "client.issue.biometrics.title",
        IssueArea.Sensors => "client.issue.sensors.title",
        IssueArea.Storage => "client.issue.storage.title",
        IssueArea.Exterior => "client.issue.exterior.title",
        IssueArea.System => "client.issue.system.title",
        IssueArea.Graphics => "client.issue.graphics.title",
        _ => "client.issue.generic.title",
    };

    /// <summary>Chave L10n do resumo do problema na vista cliente.</summary>
    public static string CustomerSummaryKey(IssueArea area) => area switch
    {
        IssueArea.Screen => "client.issue.screen.summary",
        IssueArea.Battery => "client.issue.battery.summary",
        IssueArea.Charging => "client.issue.charging.summary",
        IssueArea.Thermal => "client.issue.thermal.summary",
        IssueArea.Connectivity => "client.issue.connectivity.summary",
        IssueArea.Sim => "client.issue.sim.summary",
        IssueArea.Camera => "client.issue.camera.summary",
        IssueArea.Audio => "client.issue.audio.summary",
        IssueArea.Biometrics => "client.issue.biometrics.summary",
        IssueArea.Sensors => "client.issue.sensors.summary",
        IssueArea.Storage => "client.issue.storage.summary",
        IssueArea.Exterior => "client.issue.exterior.summary",
        IssueArea.System => "client.issue.system.summary",
        IssueArea.Graphics => "client.issue.graphics.summary",
        _ => "client.issue.generic.summary",
    };

    /// <summary>Chave L10n da área em frase («na bateria») para o título do resumo.</summary>
    public static string HeadlineAreaKey(IssueArea area) => area switch
    {
        IssueArea.Screen => "state.summary.area.screen",
        IssueArea.Battery => "state.summary.area.battery",
        IssueArea.Charging => "state.summary.area.charging",
        IssueArea.Thermal => "state.summary.area.thermal",
        IssueArea.Connectivity => "state.summary.area.connectivity",
        IssueArea.Sim => "state.summary.area.sim",
        IssueArea.Camera => "state.summary.area.camera",
        IssueArea.Audio => "state.summary.area.audio",
        IssueArea.Biometrics => "state.summary.area.biometrics",
        IssueArea.Sensors => "state.summary.area.sensors",
        IssueArea.Storage => "state.summary.area.storage",
        IssueArea.Exterior => "state.summary.area.exterior",
        IssueArea.System => "state.summary.area.system",
        IssueArea.Graphics => "state.summary.area.graphics",
        IssueArea.Security => "state.summary.area.security",
        _ => "state.summary.area.generic",
    };
}
