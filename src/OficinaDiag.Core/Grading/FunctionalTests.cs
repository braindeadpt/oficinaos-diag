using OficinaDiag.Devices;
using OficinaDiag.Zones;

namespace OficinaDiag.Grading;

/// <summary>Grupo funcional usado tanto na apresentação como na cobertura do grau.</summary>
public enum FunctionalTestGroup
{
    Screen, Battery, Charging, Thermal, Connectivity, Sim, CameraAudio,
    Sensors, Storage, Exterior, Security,
}

/// <summary>Check funcional contado no denominador único do resultado.</summary>
public sealed record FunctionalTestEntry(string Key, string Status);

/// <summary>Contagem única dos testes funcionais — alimenta ecrã, relatório e registo.</summary>
public sealed record FunctionalTestAssessment(
    IReadOnlyList<FunctionalTestEntry> Entries,
    int TotalTests,
    int TestedCount,
    int PassedCount,
    int WarnCount,
    int FailCount,
    int CriticalFailCount)
{
    public bool Provisional => TestedCount < TotalTests;
}

/// <summary>
/// Classificação única do que conta como teste funcional. O ecrã agrupa estes
/// mesmos checks visualmente; o grader usa a contagem daqui para que relatório,
/// registo e ecrã não possam divergir.
/// </summary>
public static class FunctionalTests
{
    public static FunctionalTestAssessment Assess(DeviceReport report)
    {
        var entries = report.Results
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Where(kv => IsCountable(kv.Key, kv.Value))
            .Select(kv => new FunctionalTestEntry(kv.Key, kv.Value.Status))
            .ToList();

        // O scan USB não corre os testes interativos no ecrã. Essa falta faz
        // parte da cobertura mesmo antes de existir uma linha no relatório.
        if (!report.Results.ContainsKey("test.touch") && !report.Results.ContainsKey("test.screen"))
            entries.Add(new FunctionalTestEntry("test.screen", "skipped"));

        return new FunctionalTestAssessment(
            Entries: entries,
            TotalTests: entries.Count,
            TestedCount: entries.Count(e => e.Status != "skipped"),
            PassedCount: entries.Count(e => e.Status == "pass"),
            WarnCount: entries.Count(e => e.Status == "warn"),
            FailCount: entries.Count(e => e.Status == "fail"),
            CriticalFailCount: entries.Count(e => IsCritical(e.Key, e.Status)));
    }

    public static bool IsCountable(string key, CheckResult check)
    {
        if (IsMeta(key)) return false;
        if (check.Status == "unavailable") return false;
        if (IsTechnicalOnlyReading(key, check)) return false;
        // As métricas perf.* são contexto da bancada de stress, não testes do
        // scan; as suas anomalias continuam a capar o grau pelas regras do Grader.
        if (key.StartsWith("perf.", StringComparison.Ordinal)) return false;
        if (!TryGroup(key, out _)) return false;
        return check.Status is "pass" or "warn" or "fail" or "skipped";
    }

    public static bool IsMeta(string key) =>
        key == "scan" || key == "os.version"
        || key.StartsWith("identity.", StringComparison.Ordinal)
        || key.StartsWith("grade.", StringComparison.Ordinal)
        || key.StartsWith("health.", StringComparison.Ordinal)
        || key.StartsWith("suggest.", StringComparison.Ordinal)
        || key.StartsWith("tpl.", StringComparison.Ordinal)
        || key.StartsWith("service.", StringComparison.Ordinal)
        || key is "power.session" or "perf.session" or "perf.workload" or "logs.bugreport";

    public static bool IsTechnicalOnlyReading(string key, CheckResult check) =>
        check.Status == "info" && key is "device.baseband" or "device.wifi" or "device.bluetooth";

    public static bool IsCritical(string key, string status) =>
        status == "fail" && key is "device.activation" or "security.mdm" or "test.touch";

    public static bool IsMeasurementLimitation(string key, string status) =>
        status == "warn" && (key is "sensor.accel" or "sensor.gyro" or "sensor.orient" or "sensor.light");

    public static bool TryGroup(string key, out FunctionalTestGroup group)
    {
        group = key switch
        {
            "test.screen" or "test.touch" or "test.edges" or "test.touchrate"
                or "test.brightness" or "sensor.multitouch" or "checklist.screen_visual"
                or "display" or "screen.specs" => FunctionalTestGroup.Screen,
            "power.resistance" => FunctionalTestGroup.Battery,
            "power.charge" or "power.temp" or "power.thermal" or "usb.stability"
                or "perf.usb" or "checklist.charge_port" => FunctionalTestGroup.Charging,
            "perf.thermal" or "perf.throttle" or "perf.battery" or "perf.current"
                or "test.gpu" or "logs.panics" or "logs.thermal" or "logs.crashes" => FunctionalTestGroup.Thermal,
            "device.wifi" or "device.bluetooth" => FunctionalTestGroup.Connectivity,
            "device.sim" or "device.telephony" or "device.baseband" or "checklist.sim_tray" => FunctionalTestGroup.Sim,
            "test.camera_front" or "test.camera_back" or "sensor.speaker" or "sensor.earpiece"
                or "sensor.mic" or "checklist.cameras" or "checklist.speaker"
                or "checklist.earpiece" or "checklist.mic" or "checklist.biometrics" => FunctionalTestGroup.CameraAudio,
            "sensors" or "sensor.accel" or "sensor.gyro" or "sensor.orient" or "sensor.light"
                or "sensor.vibrate" or "test.gps" => FunctionalTestGroup.Sensors,
            "memory" or "storage" => FunctionalTestGroup.Storage,
            "checklist.frame" or "checklist.backglass" or "checklist.buttons" or "checklist.liquid" => FunctionalTestGroup.Exterior,
            "device.activation" => FunctionalTestGroup.Security,
            _ when key.StartsWith("battery.", StringComparison.Ordinal) => FunctionalTestGroup.Battery,
            _ when key.StartsWith("storage.", StringComparison.Ordinal) => FunctionalTestGroup.Storage,
            _ when key.StartsWith("security.", StringComparison.Ordinal) => FunctionalTestGroup.Security,
            _ => (FunctionalTestGroup)(-1),
        };
        if ((int)group >= 0) return true;

        group = ZoneMap.ForTest(key) switch
        {
            DeviceZone.Screen => FunctionalTestGroup.Screen,
            DeviceZone.Port => FunctionalTestGroup.Charging,
            DeviceZone.Sim => FunctionalTestGroup.Sim,
            DeviceZone.Cameras => FunctionalTestGroup.CameraAudio,
            DeviceZone.Back or DeviceZone.Frame or DeviceZone.Buttons => FunctionalTestGroup.Exterior,
            DeviceZone.Interior => FunctionalTestGroup.Sensors,
            _ => (FunctionalTestGroup)(-1),
        };
        return (int)group >= 0;
    }
}
