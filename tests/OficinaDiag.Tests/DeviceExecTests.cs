using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// A fronteira nova é provada sem adb nem telefone: cada fábrica tipada gera
/// exatamente os argumentos esperados, os valores hostis nem chegam ao
/// processo, e o serial vai sempre antes do subcomando (`adb -s …`).
/// </summary>
public sealed class DeviceExecTests
{
    private const string Serial = "SERIALTESTE1";
    private const string Udid = "00008101-CAFEBABEDEADBEEF";
    private const string Pkg = "com.exemplo.app";
    private const string Component = "com.exemplo.app/.MainActivity";

    private static string[] Args(DeviceCommand command, string target = Serial) =>
        DeviceExec.BuildArguments(command, target).ToArray();

    public static IEnumerable<object[]> ArgumentLines()
    {
        object[] Case(DeviceCommand command, params string[] expected) => [command, expected];

        // Inventário/deteção sem alvo.
        yield return Case(AdbCommands.ListDevices(), "devices");
        yield return Case(AdbCommands.ListLongDevices(), "devices", "-l");
        yield return Case(AdbCommands.StartServer(), "start-server");
        yield return Case(AdbCommands.FastbootDevices(), "devices");
        yield return Case(AdbCommands.Connect("192.0.2.1", 5555), "connect", "192.0.2.1:5555");
        yield return Case(AdbCommands.Connect("2001:db8::1", 5555), "connect", "[2001:db8::1]:5555");
        yield return Case(AdbCommands.Pair("192.0.2.1", 37001, "123456"), "pair", "192.0.2.1:37001", "123456");
        yield return Case(AdbCommands.Pair("2001:db8::1", 37001, "123456"), "pair", "[2001:db8::1]:37001", "123456");

        // Leituras já usadas pelos coletores/bancadas.
        yield return Case(AdbCommands.GetProp(), Targeted("shell", "getprop"));
        yield return Case(AdbCommands.GetProp("ro.build.version.sdk"), Targeted("shell", "getprop", "ro.build.version.sdk"));
        yield return Case(AdbCommands.ReadImei(), Targeted("shell", "service call iphonesubinfo 1"));
        yield return Case(AdbCommands.WhichSu(), Targeted("shell", "which su"));
        yield return Case(AdbCommands.GetEnforce(), Targeted("shell", "getenforce"));
        yield return Case(AdbCommands.DumpsysAccount(), Targeted("shell", "dumpsys account"));
        yield return Case(AdbCommands.DumpsysDevicePolicy(), Targeted("shell", "dumpsys device_policy"));
        yield return Case(AdbCommands.DumpsysRole(), Targeted("shell", "dumpsys role"));
        yield return Case(AdbCommands.ProbeStorageWear(), Targeted("shell", "for d in /sys/block/mmcblk0/device /sys/class/mmc_host/mmc0/mmc0:* /sys/devices/platform/*/health_descriptor /sys/devices/platform/*/*/health_descriptor; do for n in life_time life_time_estimation_a life_time_estimation_b pre_eol_info eol_info; do if [ -e \"$d/$n\" ]; then v=$(cat \"$d/$n\" 2>&1); case $n in *eol*) k=eol;; *) k=life;; esac; case $v in 0x*) echo \"$k:$v\";; *denied*) echo denied;; esac; fi; done; done; true"));
        yield return Case(AdbCommands.DumpsysThermalService(), Targeted("shell", "dumpsys thermalservice"));
        yield return Case(AdbCommands.DfData(), Targeted("shell", "df /data"));
        yield return Case(AdbCommands.ReadMemInfo(), Targeted("shell", "cat /proc/meminfo"));
        yield return Case(AdbCommands.WmSize(), Targeted("shell", "wm size"));
        yield return Case(AdbCommands.DumpsysSensorService(), Targeted("shell", "dumpsys sensorservice"));
        yield return Case(AdbCommands.Uptime(), Targeted("shell", "uptime"));
        yield return Case(AdbCommands.ReadUptimeProc(), Targeted("shell", "cat /proc/uptime"));
        yield return Case(AdbCommands.DumpsysBattery(), Targeted("shell", "dumpsys battery"));
        yield return Case(AdbCommands.ProbeBatterySysfs(), Targeted("shell", "for f in battery/cycle_count battery/battery_cycle battery/charge_full battery/charge_full_design bms/charge_full bms/charge_full_design max170xx_battery/charge_full max170xx_battery/charge_full_design; do n=/sys/class/power_supply/$f; if [ -e $n ]; then v=$(cat $n 2>/dev/null); if [ -z \"$v\" ]; then echo \"$f:denied\"; else echo \"$f:value:$v\"; fi; else echo \"$f:missing\"; fi; done"));
        yield return Case(AdbCommands.DumpsysBatteryStatsCapacity(), Targeted("shell", "dumpsys batterystats | grep -i \"learned battery capacity\""));
        yield return Case(AdbCommands.ListPackages(), Targeted("shell", "pm", "list", "packages", "--user", "0"));
        yield return Case(AdbCommands.ListPackages(userOnly: true, includeInstaller: true, includeApkPath: true),
            Targeted("shell", "pm", "list", "packages", "-3", "-i", "-f", "--user", "0"));
        yield return Case(AdbCommands.DumpsysPackage(), Targeted("shell", "dumpsys package"));
        yield return Case(AdbCommands.DumpsysPackage(Pkg), Targeted("shell", "dumpsys", "package", Pkg));
        yield return Case(AdbCommands.DumpsysAppOps(), Targeted("shell", "dumpsys appops"));
        yield return Case(AdbCommands.DumpsysUser(), Targeted("shell", "dumpsys user"));
        yield return Case(AdbCommands.SettingsGet("secure", "enabled_accessibility_services"),
            Targeted("shell", "settings", "get", "secure", "enabled_accessibility_services"));
        yield return Case(AdbCommands.ReadVerifierSettings(), Targeted("shell", "echo V1=$(settings get global package_verifier_enable); echo V2=$(settings get global verifier_verify_adb_installs)"));
        yield return Case(AdbCommands.ReadMaintenanceSettings(), Targeted("shell", "settings get global window_animation_scale; settings get global transition_animation_scale; settings get global animator_duration_scale; settings get global low_power"));
        yield return Case(AdbCommands.LogcatCrash(), Targeted("logcat", "-d", "-b", "crash", "-t", "80"));
        yield return Case(AdbCommands.ReadDropboxCrashCounts(), Targeted("shell", "d=$(dumpsys dropbox 2>/dev/null); case \"$d\" in ''|*'DUMP TIMEOUT'*) exit 1;; esac; echo \"$d\" | grep -oE \"(data_app|system_app|system_server)_(native_crash|crash|anr|watchdog)|SYSTEM_TOMBSTONE \" | sort | uniq -c"));
        yield return Case(AdbCommands.CountAnrFiles(), Targeted("shell", "ls /data/anr 2>/dev/null | grep -c \"^anr_\"; true"));
        yield return Case(AdbCommands.CountKernelPanics(), Targeted("shell", "d=$(dumpsys dropbox 2>/dev/null); case \"$d\" in ''|*'DUMP TIMEOUT'*) exit 1;; esac; for t in $(echo \"$d\" | grep -oE \"SYSTEM_LAST_KMSG[A-Za-z0-9_]*\" | sort -u); do dumpsys -t 20 dropbox --print $t 2>/dev/null; done | grep \"Kernel panic - not syncing\" | grep -vc \"end Kernel panic\"; true"));
        yield return Case(AdbCommands.ReadTombstoneProcesses(), Targeted("shell", "dumpsys -t 20 dropbox --print SYSTEM_TOMBSTONE 2>/dev/null | grep -oE \">>> [^ ]+ <<<\" | sort | uniq -c"));
        yield return Case(AdbCommands.CountProcesses(), Targeted("shell", "ps -A 2>/dev/null | wc -l"));
        yield return Case(AdbCommands.ProbeBatteryLive(), Targeted("shell", "for f in current_now voltage_now temp status capacity; do cat /sys/class/power_supply/battery/$f 2>/dev/null || echo _; done"));
        yield return Case(AdbCommands.ProbeThermalZones(), Targeted("shell", "for z in /sys/class/thermal/thermal_zone*; do echo $(cat $z/type 2>/dev/null):$(cat $z/temp 2>/dev/null); done"));
        yield return Case(AdbCommands.ProbeCpuFrequencies(), Targeted("shell", "for c in /sys/devices/system/cpu/cpu[0-9]*/cpufreq/scaling_cur_freq; do cat $c 2>/dev/null; done"));
        yield return Case(AdbCommands.ProbeScreenState(), Targeted("shell", "settings get system screen_brightness; settings get system screen_brightness_mode; settings get global stay_on_while_plugged_in"));
        yield return Case(AdbCommands.ResolveHomeActivity(), Targeted("shell", "cmd package resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME"));
        yield return Case(AdbCommands.ResolveHomeActivity(useCmdPackage: false), Targeted("shell", "pm resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME"));
        yield return Case(AdbCommands.Bugreport("out/bugreport.zip"), Targeted("bugreport", "out/bugreport.zip"));
        yield return Case(AdbCommands.ListPhoneBugreports(), Targeted("shell", "ls /bugreports/"));
        yield return Case(AdbCommands.RemovePhoneBugreport("dumpstate-2026-12-19-00-17-35.zip"), Targeted("shell", "rm -f /bugreports/dumpstate-2026-12-19-00-17-35.zip"));
        yield return Case(AdbCommands.ProbeDumpstate(), Targeted("shell", "echo running=$(getprop dumpstate.is_running); echo svcz=$(getprop init.svc.dumpstatez); echo svc=$(getprop init.svc.dumpstate); ps -A -o ARGS 2>/dev/null | grep \"[d]umpstate -S\""));
        yield return Case(AdbCommands.StopDumpstate(), Targeted("shell", "setprop ctl.stop dumpstatez 2>/dev/null; setprop ctl.stop dumpstate 2>/dev/null"));

        // Escritas exigidas pelas receitas futuras e pelas ações já existentes.
        yield return Case(AdbCommands.Install("artifacts/app.apk"), Targeted("install", "-r", "artifacts/app.apk"));
        yield return Case(AdbCommands.Uninstall(Pkg), Targeted("shell", "pm", "uninstall", "-k", "--user", "0", Pkg));
        yield return Case(AdbCommands.Uninstall(Pkg, keepData: false), Targeted("shell", "pm", "uninstall", "--user", "0", Pkg));
        yield return Case(AdbCommands.DisableUser(Pkg), Targeted("shell", "pm", "disable-user", "--user", "0", Pkg));
        yield return Case(AdbCommands.Enable(Pkg), Targeted("shell", "pm", "enable", "--user", "0", Pkg));
        yield return Case(AdbCommands.InstallExisting(Pkg), Targeted("shell", "cmd", "package", "install-existing", "--user", "0", Pkg));
        yield return Case(AdbCommands.ForceStop(Pkg), Targeted("shell", "am", "force-stop", "--user", "0", Pkg));
        yield return Case(AdbCommands.ForceStop(Pkg, userZero: false), Targeted("shell", "am", "force-stop", Pkg));
        yield return Case(AdbCommands.TrimCaches(), Targeted("shell", "pm trim-caches 512G"));
        yield return Case(AdbCommands.ClearCacheOnly(Pkg), Targeted("shell",
            "if [ \"$(getprop ro.build.version.sdk)\" -ge 33 ]; then pm clear --cache-only " + Pkg
            + "; else echo 'precisa de Android 13 ou superior, nada foi apagado'; exit 1; fi"));
        yield return Case(AdbCommands.SettingsPut("global", "low_power", "1"),
            Targeted("shell", "settings", "put", "global", "low_power", "1"));
        yield return Case(AdbCommands.SettingsDelete("global", "window_animation_scale"),
            Targeted("shell", "settings", "delete", "global", "window_animation_scale"));
        yield return Case(AdbCommands.AppOpsSet(Pkg, "SEND_SMS", "deny"),
            Targeted("shell", "cmd", "appops", "set", Pkg, "SEND_SMS", "deny"));
        yield return Case(AdbCommands.PmGrant(Pkg, "android.permission.SEND_SMS"),
            Targeted("shell", "pm", "grant", Pkg, "android.permission.SEND_SMS"));
        yield return Case(AdbCommands.AddRoleHolder("android.app.role.HOME", Pkg),
            Targeted("shell", "cmd", "role", "add-role-holder", "android.app.role.HOME", Pkg));
        yield return Case(AdbCommands.RemoveRoleHolder("DIALER", Pkg),
            Targeted("shell", "cmd", "role", "remove-role-holder", "android.app.role.DIALER", Pkg));
        yield return Case(AdbCommands.SetHomeActivity(Component),
            Targeted("shell", "cmd", "package", "set-home-activity", "--user", "0", Component));
        yield return Case(AdbCommands.Push("artifacts/app.apk", "/data/local/tmp/app.apk"),
            Targeted("push", "artifacts/app.apk", "/data/local/tmp/app.apk"));
        yield return Case(AdbCommands.Broadcast("com.exemplo.ACAO", Component,
                [BroadcastExtra.String("nome", "valor_1"), BroadcastExtra.Int32("numero", 7),
                 BroadcastExtra.Int64("grande", 123456789), BroadcastExtra.Boolean("ativo", true)]),
            Targeted("shell", "am", "broadcast", "-a", "com.exemplo.ACAO", "-n", Component,
                "--es", "nome", "valor_1", "--ei", "numero", "7", "--el", "grande", "123456789", "--ez", "ativo", "true"));
        yield return Case(AdbCommands.ReverseAdd(8801), Targeted("reverse", "tcp:8801", "tcp:8801"));
        yield return Case(AdbCommands.ReverseRemove(8801), Targeted("reverse", "--remove", "tcp:8801"));
        yield return Case(AdbCommands.SetDeviceOwner(Component), Targeted("shell", "dpm", "set-device-owner", Component));

        // Comandos compostos existentes na app — ficam tipados porque já eram comportamento visível.
        yield return Case(AdbCommands.KeyEvent("KEYCODE_WAKEUP"), Targeted("shell", "input", "keyevent", "KEYCODE_WAKEUP"));
        yield return Case(AdbCommands.SetStayAwake(true), Targeted("shell", "svc", "power", "stayon", "true"));
        yield return Case(AdbCommands.ReadLastTombstoneTime(), Targeted("shell",
            "dumpsys dropbox 2>/dev/null | grep \"SYSTEM_TOMBSTONE \" | tail -n 1 | cut -c1-19; date \"+%Y-%m-%d %H:%M:%S\""));
        yield return Case(AdbCommands.SetNfc(false), Targeted("shell", "svc", "nfc", "disable"));
        yield return Case(AdbCommands.SetNfc(true), Targeted("shell", "svc", "nfc", "enable"));
        yield return Case(AdbCommands.KillBackgroundApps(), Targeted("shell", "am kill-all"));
        yield return Case(AdbCommands.OpenBatteryOptimizationSettings(),
            Targeted("shell", "am", "start", "-a", "android.settings.IGNORE_BATTERY_OPTIMIZATION_SETTINGS"));
        yield return Case(AdbCommands.OpenUrl("https://example.com/a?x=1"),
            Targeted("shell", "am start -a android.intent.action.VIEW -d 'https://example.com/a?x=1'"));
        yield return Case(AdbCommands.ApplyScreenStressState(),
            Targeted("shell", "input keyevent KEYCODE_WAKEUP; svc power stayon true; settings put system screen_brightness_mode 0; settings put system screen_brightness 255"));
        yield return Case(AdbCommands.ResetBenchScreenState(),
            Targeted("shell", "settings put system screen_brightness_mode 1; svc power stayon false; input keyevent KEYCODE_SLEEP"));
        yield return Case(AdbCommands.ResetScreenStateFallback(),
            Targeted("shell", "svc power stayon false; input keyevent KEYCODE_SLEEP"));
        yield return Case(AdbCommands.RestoreScreenState("120", "0", "7"),
            Targeted("shell", "settings put system screen_brightness 120; settings put system screen_brightness_mode 0; settings put global stay_on_while_plugged_in 7; input keyevent KEYCODE_SLEEP"));

        // iOS: o UDID substitui o marcador na posição histórica de cada utilitário.
        yield return Case(IosCommands.DiagnosticsIoregEntry("AppleSmartBattery"),
            "-u", Udid, "ioregentry", "AppleSmartBattery");
        yield return Case(IosCommands.DiagnosticsMobileGestalt(["DeviceClass", "ProductVersion"]),
            "-u", Udid, "mobilegestalt", "DeviceClass", "ProductVersion");
        yield return Case(IosCommands.CrashReportCopy("out/crashes"),
            "-e", "-k", "-u", Udid, "out/crashes");
        yield return Case(IosCommands.InstallerList(),
            "-u", Udid, "-l", "-o", "list_all,xml");
        yield return Case(IosCommands.InstallerUninstall("com.exemplo.app"),
            "-u", Udid, "-U", "com.exemplo.app");

        static string[] Targeted(params string[] afterTarget) => ["-s", Serial, .. afterTarget];
    }

    [Theory]
    [MemberData(nameof(ArgumentLines))]
    public void ComandosTipados_ProduzemALinhaDeArgumentosEsperada(DeviceCommand command, string[] expected)
    {
        var target = command.Tool is DeviceCommandTool.Adb or DeviceCommandTool.Fastboot ? Serial : Udid;
        var actual = command.RequiresTarget
            ? Args(command, target)
            : DeviceExec.BuildArguments(command, null).ToArray();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("com.exemplo app")]
    [InlineData("com.exemplo;rm")]
    [InlineData("com.exemplo&&id")]
    [InlineData("com.exemplo$(id)")]
    [InlineData("com.exemplo\"rm")]
    [InlineData("com.exemplo'rm")]
    public void PacotesHostis_SaoRecusadosEmTodasAsEscritas(string package)
    {
        Assert.Throws<ArgumentException>(() => AdbCommands.Uninstall(package));
        Assert.Throws<ArgumentException>(() => AdbCommands.DisableUser(package));
        Assert.Throws<ArgumentException>(() => AdbCommands.Enable(package));
        Assert.Throws<ArgumentException>(() => AdbCommands.InstallExisting(package));
        Assert.Throws<ArgumentException>(() => AdbCommands.ForceStop(package));
        Assert.Throws<ArgumentException>(() => AdbCommands.ClearCacheOnly(package));
        Assert.Throws<ArgumentException>(() => AdbCommands.AppOpsSet(package, "SEND_SMS", "deny"));
        Assert.Throws<ArgumentException>(() => AdbCommands.PmGrant(package, "android.permission.SEND_SMS"));
        Assert.Throws<ArgumentException>(() => AdbCommands.AddRoleHolder("HOME", package));
        Assert.Throws<ArgumentException>(() => AdbCommands.RemoveRoleHolder("HOME", package));
    }

    [Fact]
    public void ValidacaoFechada_RecusaInputsForaDoContrato()
    {
        Assert.Throws<ArgumentException>(() => AdbCommands.SettingsPut("invalido", "low_power", "1"));
        Assert.Throws<ArgumentException>(() => AdbCommands.SettingsPut("global", "low-power", "1"));
        Assert.Throws<ArgumentException>(() => AdbCommands.SettingsPut("global", "low_power", "1;rm"));
        Assert.Throws<ArgumentException>(() => AdbCommands.Push("artifacts/app.apk", "/sdcard/app.apk"));
        Assert.Throws<ArgumentException>(() => AdbCommands.Push("artifacts/app.apk", "/data/local/tmp/../app.apk"));
        Assert.Throws<ArgumentException>(() => AdbCommands.AddRoleHolder("android.app.role.INVENTADO", Pkg));
        Assert.Throws<ArgumentException>(() => AdbCommands.SetHomeActivity("malformado"));
        Assert.Throws<ArgumentException>(() => AdbCommands.SetHomeActivity("com.exemplo.app/com.outro.Main"));
        Assert.Throws<ArgumentException>(() => AdbCommands.SetHomeActivity("com.exemplo.app/..Main"));
        Assert.Throws<ArgumentException>(() => AdbCommands.SetDeviceOwner("malformado"));
        Assert.Throws<ArgumentException>(() => AdbCommands.Uninstall("com.3bad.app"));
        Assert.Throws<ArgumentException>(() => AdbCommands.Broadcast("acao-sem-pontos"));
        Assert.Throws<ArgumentException>(() => AdbCommands.Connect("host;rm", 5555));
        Assert.Throws<ArgumentOutOfRangeException>(() => AdbCommands.Connect("192.0.2.1", 70000));
        Assert.Throws<ArgumentException>(() => AdbCommands.Pair("192.0.2.1", 37001, "12345"));
        Assert.Throws<ArgumentException>(() => BroadcastExtra.String("nome", "valor;rm"));
        Assert.Throws<ArgumentException>(() => BroadcastExtra.String("nome", "valor$(id)"));
        Assert.Throws<ArgumentException>(() => AdbCommands.OpenUrl("https://example.com/'$(id)"));
        Assert.Throws<ArgumentException>(() => IosCommands.InstallerUninstall("com.exemplo app"));
        Assert.Throws<ArgumentException>(() => IosCommands.DiagnosticsMobileGestalt(["DeviceClass;id"]));
    }

    [Fact]
    public void ValidacaoFechada_RecusaNewlineFinal()
    {
        Assert.Throws<ArgumentException>(() => AdbCommands.Uninstall("com.exemplo.app\n"));
        Assert.Throws<ArgumentException>(() => AdbCommands.DisableUser("com.exemplo.app\n"));
        Assert.Throws<ArgumentException>(() => AdbCommands.Uninstall("android\n"));
    }

    [Fact]
    public async Task Executor_RecusaPacoteProtegidoSemLancarProcesso()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var calls = 0;
            var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
            {
                calls++;
                return new ToolProcessResult("Success", "", 0, false, false, true);
            });

            foreach (var command in new[]
            {
                AdbCommands.Uninstall("android"),
                AdbCommands.Uninstall("com.android.systemui"),
                AdbCommands.DisableUser("com.google.android.gms"),
            })
            {
                var result = await exec.ExecuteAsync(Serial, command);
                Assert.True(result.Rejected);
                Assert.Equal("protected-package", result.RejectReason);
            }
            Assert.Equal(0, calls);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Executor_ProtegeOPacoteQueVaiNoArgvMesmoSeAuditoriaForInconsistente()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var calls = 0;
            var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
            {
                calls++;
                return new ToolProcessResult("Success", "", 0, false, false, true);
            });
            var command = new DeviceCommand(
                "android.uninstall",
                DeviceRisk.Destrutivo,
                DeviceCommandTool.Adb,
                ["shell", "pm", "uninstall", "--user", "0", "android"],
                new Dictionary<string, string?> { ["package"] = Pkg });

            var result = await exec.ExecuteAsync(Serial, command);

            Assert.True(result.Rejected);
            Assert.Equal("protected-package", result.RejectReason);
            Assert.Equal(0, calls);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Comando_CopiaArgvEMetadadosParaColecoesSomenteLeitura()
    {
        var args = new List<string> { "shell", "pm", "uninstall", "--user", "0", Pkg };
        var audit = new Dictionary<string, string?> { ["package"] = Pkg };
        var command = new DeviceCommand(
            "android.uninstall", DeviceRisk.Destrutivo, DeviceCommandTool.Adb, args, audit);

        args[^1] = "android";
        audit["package"] = "android";

        Assert.Equal(Pkg, DeviceExec.BuildArguments(command, Serial)[^1]);
        Assert.Equal(Pkg, command.AuditArguments["package"]);
        var mutableArgs = Assert.IsAssignableFrom<IList<string>>(command.Arguments);
        var mutableAudit = Assert.IsAssignableFrom<IDictionary<string, string?>>(command.AuditArguments);
        Assert.Throws<NotSupportedException>(() => mutableArgs[^1] = "android");
        Assert.Throws<NotSupportedException>(() => mutableAudit["package"] = "android");
    }

    [Fact]
    public async Task Executor_SerialHostilNaoChegaAoProcesso()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var calls = 0;
            var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
            {
                calls++;
                return new ToolProcessResult("", "", 0, false, false, true);
            });

            var result = await exec.ExecuteAsync("serial;rm -rf", AdbCommands.GetProp("ro.build.version.sdk"));

            Assert.True(result.Rejected);
            Assert.Equal("invalid-target", result.RejectReason);
            Assert.Equal(0, calls);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_CancelamentoAposComandoConcluidoNaoViraScanCompleto()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            using var cts = new CancellationTokenSource();
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                if (arguments.Any(a => a.Contains("dumpsys dropbox", StringComparison.Ordinal)))
                    cts.Cancel();
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: false);

            await Assert.ThrowsAsync<OperationCanceledException>(
                () => collector.CollectAsync(Serial, cts.Token));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_CancelamentoInterrompeComandoVivoEmSegundos()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            using var cts = new CancellationTokenSource();
            var slowStarted = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                if (arguments.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);

                // O primeiro comando hostil fica vivo à espera do token — como
                // um adb real morto pelo ToolProcess quando o operador cancela.
                slowStarted.TrySetResult(null);
                token.WaitHandle.WaitOne(10_000);
                return new ToolProcessResult(null, "", null, false,
                    token.IsCancellationRequested, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: false);
            var collect = collector.CollectAsync(Serial, cts.Token);
            // Espera folgada pelo ARRANQUE do comando hostil — em suite
            // paralela sob carga os 2 s iniciais eram curtos e falhavam antes
            // de o teste medir sequer o que mede. O que interessa continua
            // apertado: depois do Cancel, o scan tem de ceder em segundos.
            await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var clock = Stopwatch.StartNew();
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => collect.WaitAsync(TimeSpan.FromSeconds(3)));
            clock.Stop();

            Assert.True(clock.ElapsedMilliseconds < 2000,
                $"o cancelamento demorou {clock.ElapsedMilliseconds} ms a chegar ao scan");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_ReportaPassosVisiveisEmOrdem()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
                new ToolProcessResult("", "", 0, false, false, true));
            var seen = new List<AndroidScanProgress>();
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: false);

            await collector.CollectAsync(Serial, CancellationToken.None,
                new ImmediateProgress<AndroidScanProgress>(seen.Add));

            Assert.Equal(["identity", "security", "battery", "hardware", "logs"],
                seen.Select(p => p.StepId).ToArray());
            Assert.Equal([1, 2, 3, 4, 5], seen.Select(p => p.StepNumber).ToArray());
            Assert.All(seen, p => Assert.Equal(5, p.TotalSteps));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_OrcamentoEsgotadoDevolveParcialHonesto()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            // O orçamento é tempo falso: não dispara sozinho. A prova só o
            // esgota DEPOIS de a identidade estar registada — o pipeline é
            // sequencial, por isso o primeiro comando hostil arrancar é a
            // prova exata de que o passo identity terminou. Com o relógio real
            // os 500 ms contavam desde o arranque do scan e, sob carga no CI,
            // esgotavam-se antes de o getprop ser sequer registado.
            var tempoFalso = new FakeTimeProvider();
            var primeiroHostilArrancou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                if (arguments.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);

                // Um passo hostil fica à espera do token: o orçamento do scan
                // (não o operador) é quem o acorda antes do teto defensivo.
                primeiroHostilArrancou.TrySetResult();
                token.WaitHandle.WaitOne(5000);
                return new ToolProcessResult(null, "", null, false, true, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false,
                bugreportConsent: false, scanBudgetMs: 500, timeProvider: tempoFalso);

            var recolha = collector.CollectAsync(Serial, CancellationToken.None);
            // Os prazos aqui são só pára-quedas contra hangs — nunca sincronização.
            // Sob paralelismo de classes no mesmo processo, os runners hostis
            // bloqueiam threads do pool em WaitOne e o arranque do scan pode
            // demorar segundos a conseguir threads: um prazo apertado na espera
            // do evento recriava a flake que o tempo falso veio eliminar.
            await primeiroHostilArrancou.Task.WaitAsync(TimeSpan.FromSeconds(30));
            tempoFalso.Advance(TimeSpan.FromMilliseconds(500));
            var report = await recolha.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.True(report.Results.ContainsKey("identity.model"));
            var scan = report.Results["scan"];
            Assert.Equal("warn", scan.Status);
            Assert.Equal("incompleto", scan.Value);
            Assert.Contains("segurança e bloqueios", scan.Detail);
            Assert.Contains("bateria", scan.Detail);
            Assert.Contains("registos de crashes", scan.Detail);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_BugreportEmTimeoutNaoSaiComoScanCompleto()
    {
        // O operador consente a contagem profunda mas o bugreport estoura o
        // prazo — o scan não pode sair «completo»: ficou sem o que autorizou.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult(
                        "running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                    return new ToolProcessResult(null, "", null, true, false, true);
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false,
                bugreportConsent: true);

            var report = await collector.CollectAsync(Serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(15));

            var scan = report.Results["scan"];
            Assert.Equal("warn", scan.Status);
            Assert.Equal("incompleto", scan.Value);
            Assert.Contains("contagens do bugreport", scan.Detail);
            // E o detalhe do passo continua a nomear o motivo real.
            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Equal("tempo limite", report.Results["logs.bugreport"].Value);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_TimeoutBugreportEmCorridaComOrcamentoRegistaEntrada()
    {
        // Corrida aos 165/180 s: o bugreport expira no exato momento em que o
        // orçamento do scan se esgota. O scan sai incompleto como tem de ser —
        // mas a entrada logs.bugreport não pode desaparecer com a exceção:
        // sem ela o relatório não diz em lado nenhum porque é que as contagens
        // profundas faltam.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            // Tempo falso como no teste do orçamento: o esgotamento só acontece
            // quando a prova manda — depois de o comando bugreport arrancar,
            // garantia exata de que a corrida timeout/orçamento se dá com o
            // passo já em curso. Com o relógio real, os 1500 ms contavam desde
            // o arranque do scan e podiam esgotar-se antes disso sob carga.
            var tempoFalso = new FakeTimeProvider();
            var bugreportArrancou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult(
                        "running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                if (arguments.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    // O processo «expira» exatamente quando o orçamento se
                    // esgota: espera pelo token (que é o do orçamento ligado)
                    // e devolve timeout na corrida.
                    bugreportArrancou.TrySetResult();
                    token.WaitHandle.WaitOne(4000);
                    return new ToolProcessResult(null, "", null, true, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false,
                bugreportConsent: true, scanBudgetMs: 1500, timeProvider: tempoFalso);

            var recolha = collector.CollectAsync(Serial, CancellationToken.None);
            await bugreportArrancou.Task.WaitAsync(TimeSpan.FromSeconds(30));
            tempoFalso.Advance(TimeSpan.FromMilliseconds(1500));
            var report = await recolha.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal("incompleto", report.Results["scan"].Value);
            Assert.True(report.Results.ContainsKey("logs.bugreport"),
                "a corrida timeout/orçamento não pode apagar a entrada do passo");
            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Equal("tempo limite", report.Results["logs.bugreport"].Value);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("running=1\nsvcz=stopped\nsvc=stopped\n", true)]
    [InlineData("running=0\nsvcz=running\nsvc=stopped\n", true)]
    [InlineData("running=0\nsvcz=stopped\nsvc=restarting\n", true)]
    [InlineData("dumpstate -S -d -z\n", true)]
    [InlineData("running=0\nsvcz=stopped\nsvc=stopped\n", false)]
    [InlineData(null, false)]
    public void DumpstateRunning_LeEstadoServicoEProcesso(string? output, bool esperado)
    {
        Assert.Equal(esperado, AndroidCollector.ParseDumpstateRunning(output));
    }

    [Fact]
    public async Task Collector_CancelamentoBugreportParaDumpstateOrfao()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            using var cts = new CancellationTokenSource();
            var bugreportStarted = false;
            var stopCalls = 0;
            var stopSawCancelledToken = true;
            var started = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var exec = new DeviceExec(adb, null, (_, arguments, _, token, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("getprop") && !line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (line.Contains("ctl.stop dumpstatez"))
                {
                    stopCalls++;
                    stopSawCancelledToken = token.IsCancellationRequested;
                    return new ToolProcessResult("", "", 0, false, false, true);
                }
                if (line.Contains("dumpstate.is_running"))
                {
                    // Antes do bugreport o slot está livre; depois do cliente
                    // morrer o primeiro probe encontra o serviço órfão vivo e,
                    // após o ctl.stop, já o encontra parado.
                    var running = bugreportStarted && stopCalls == 0;
                    return new ToolProcessResult(
                        running
                            ? "running=1\nsvcz=running\nsvc=stopped\n"
                            : "running=0\nsvcz=stopped\nsvc=stopped\n",
                        "", 0, false, false, true);
                }
                if (arguments.Contains("bugreport"))
                {
                    bugreportStarted = true;
                    started.TrySetResult(null);
                    token.WaitHandle.WaitOne(5000);
                    return new ToolProcessResult(null, "", null, false,
                        token.IsCancellationRequested, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true);
            var collect = collector.CollectAsync(Serial, cts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => collect.WaitAsync(TimeSpan.FromSeconds(4)));

            Assert.True(stopCalls >= 1, "o cancelamento tem de parar o dumpstate órfão no aparelho");
            Assert.False(stopSawCancelledToken,
                "a limpeza não pode herdar o token já cancelado — senão nem chega ao adb");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_BugreportAnteriorELibertadoAntesDeNovaRecolha()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var stopped = false;
            var events = new List<string>();
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("getprop") && !line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (line.Contains("ctl.stop dumpstatez"))
                {
                    stopped = true;
                    events.Add("stop");
                    return new ToolProcessResult("", "", 0, false, false, true);
                }
                if (line.Contains("dumpstate.is_running"))
                {
                    events.Add("probe");
                    return new ToolProcessResult(
                        stopped
                            ? "running=0\nsvcz=stopped\nsvc=stopped\n"
                            : "running=1\nsvcz=running\nsvc=stopped\n",
                        "", 0, false, false, true);
                }
                if (arguments.Contains("bugreport"))
                    events.Add("bugreport");
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true);

            // Marcador de um pid morto: é o que prova que o dumpstate vivo é
            // órfão DESTA aplicação — sem ele o slot é de outrem e não se toca.
            const string serialSlot = "SLOTTESTE1";
            var marker = AndroidCollector.BugreportMarkerPath(serialSlot, int.MaxValue);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, "");

                await collector.CollectAsync(serialSlot, CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(5));

                var stopAt = events.IndexOf("stop");
                var bugreportAt = events.IndexOf("bugreport");
                Assert.True(stopAt >= 0, "um dumpstate órfão da app tem de ser parado antes da nova recolha");
                Assert.True(bugreportAt > stopAt, $"ordem errada: {string.Join(',', events)}");
            }
            finally { try { File.Delete(marker); } catch { } }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_DumpstateAlheioNaoEInterrompido()
    {
        // Sem marcador de posse, um dumpstate vivo é de outrem (adb manual ou
        // outra instância) — o scan reporta o slot ocupado em vez de o roubar.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var stopAttempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("getprop") && !line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (line.Contains("ctl.stop dumpstatez"))
                {
                    stopAttempts++;
                    return new ToolProcessResult("", "", 0, false, false, true);
                }
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("running=1\nsvcz=running\nsvc=stopped\n", "", 0, false, false, true);
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true);
            const string serialSlot = "SLOTTESTE2";
            var marker = AndroidCollector.BugreportMarkerPath(serialSlot, Environment.ProcessId);
            try { File.Delete(marker); } catch { }

            var report = await collector.CollectAsync(serialSlot, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, stopAttempts);
            Assert.True(report.Results.TryGetValue("logs.bugreport", out var entry));
            Assert.Contains("ocupado", entry!.Value ?? entry.Detail ?? "");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Collector_SondaDumpstateFalhaNaoTrataSlotComoLivre()
    {
        // A sonda do slot falha (stdout vazio — adb instável, shell em erro).
        // Desconhecido não é «livre»: o bugreport não pode arrancar às cegas
        // contra um dumpstate que talvez esteja vivo — senão morre com
        // «Previous sys dump ... is running» e o scan perde 3 minutos.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var bugreportAttempts = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    return new ToolProcessResult("", "", 0, false, false, true); // sonda falha — vazio
                if (arguments.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (arguments.Contains("bugreport"))
                {
                    bugreportAttempts++;
                    return new ToolProcessResult(null, "", null, true, false, true);
                }
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            var collector = new AndroidCollector(exec, securityAudit: false,
                bugreportConsent: true);

            var report = await collector.CollectAsync(Serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(15));

            Assert.Equal(0, bugreportAttempts);
            Assert.Equal("skipped", report.Results["logs.bugreport"].Status);
            Assert.Contains("não foi possível verificar", report.Results["logs.bugreport"].Detail);
            // E o scan reconhece que ficou sem o passo consentido.
            Assert.Equal("incompleto", report.Results["scan"].Value);
        }
        finally { dir.Delete(true); }
    }

    private sealed class ImmediateProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public ImmediateProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }

    [Fact]
    public async Task Executor_UdidHostilNaoChegaAoProcesso()
    {
        var calls = 0;
        var exec = new DeviceExec("adb.exe", null, (_, _, _, _, _) =>
        {
            calls++;
            return new ToolProcessResult("", "", 0, false, false, true);
        });

        var result = await exec.ExecuteAsync("zzzzzzzz", IosCommands.InstallerList());

        Assert.True(result.Rejected);
        Assert.Equal("invalid-target", result.RejectReason);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Executor_SerialAdbComArrobaEAceite()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var calls = 0;
            var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
            {
                calls++;
                return new ToolProcessResult("ok", "", 0, false, false, true);
            });

            var result = await exec.ExecuteAsync("adb-serial@host", AdbCommands.GetProp("ro.build.version.sdk"));

            Assert.True(result.ExitOk);
            Assert.Equal(1, calls);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Executor_SerialQueComecaPorTracoNaoChegaAoProcesso()
    {
        var calls = 0;
        var exec = new DeviceExec("adb.exe", null, (_, _, _, _, _) =>
        {
            calls++;
            return new ToolProcessResult("", "", 0, false, false, true);
        });

        var result = await exec.ExecuteAsync("-x", AdbCommands.GetProp());

        Assert.True(result.Rejected);
        Assert.Equal("invalid-target", result.RejectReason);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Executor_PassaArgumentosSeparadosAoRunner()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            IReadOnlyList<string>? seen = null;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                seen = arguments.ToArray();
                return new ToolProcessResult("ok", "", 0, false, false, true);
            });

            var result = await exec.ExecuteAsync(Serial, AdbCommands.SettingsPut("global", "low_power", "1"));

            Assert.True(result.ExitOk);
            Assert.Equal(["-s", Serial, "shell", "settings", "put", "global", "low_power", "1"], seen);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExportacoesRawDeRelatoriosNaoFazemParteDaApiPublicaDeComandos()
    {
        var bugreport = typeof(AdbCommands).GetMethod("Bugreport",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var crashCopy = typeof(IosCommands).GetMethod("CrashReportCopy",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(bugreport);
        Assert.False(bugreport!.IsPublic);
        Assert.True(bugreport.IsAssembly);
        Assert.NotNull(crashCopy);
        Assert.False(crashCopy!.IsPublic);
        Assert.True(crashCopy.IsAssembly);
    }

    [Fact]
    public void Push_NaoFazParteDaApiPublicaAteExistirWorkflowDeTransferencia()
    {
        var method = typeof(AdbCommands).GetMethod("Push",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(method);
        Assert.False(method!.IsPublic);
        Assert.True(method.IsAssembly);
    }

    [Fact]
    public void IosUninstall_NaoFazParteDaApiPublicaDeComandos()
    {
        var method = typeof(IosCommands).GetMethod("InstallerUninstall",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(method);
        Assert.False(method!.IsPublic);
        Assert.True(method.IsAssembly);
    }

    [Fact]
    public void Risco_SetDeviceOwnerEDesinstalarSaoDestrutivos()
    {
        Assert.Equal(DeviceRisk.Destrutivo, AdbCommands.SetDeviceOwner(Component).Risk);
        Assert.Equal(DeviceRisk.Destrutivo, AdbCommands.Uninstall(Pkg).Risk);
        Assert.Equal(DeviceRisk.Destrutivo, IosCommands.InstallerUninstall(Pkg).Risk);
        Assert.Equal(DeviceRisk.Leitura, AdbCommands.GetProp().Risk);
        Assert.Equal(DeviceRisk.Reversivel, AdbCommands.SettingsPut("global", "low_power", "1").Risk);
    }
}
