namespace OficinaDiag.Devices.Exec;

/// <summary>Comandos Android tipados — a única forma de construir invocações adb.</summary>
public static class AdbCommands
{
    private static IReadOnlyDictionary<string, string?> Audit(params (string Key, string? Value)[] fields) =>
        fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

    private static DeviceCommand Cmd(string id, DeviceRisk risk, IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? audit = null, bool requiresTarget = true) =>
        new(id, risk, DeviceCommandTool.Adb, args, audit ?? new Dictionary<string, string?>(), requiresTarget);

    private static DeviceCommand Shell(string id, DeviceRisk risk, string script,
        IReadOnlyDictionary<string, string?>? audit = null) =>
        Cmd(id, risk, ["shell", script], audit);

    private static string[] ShellTokens(params string[] tokens) => ["shell", .. tokens];

    private static string RequirePackage(string package) => DeviceValidation.RequirePackage(package);

    // ---- inventário / deteção (sem dispositivo alvo) ----

    public static DeviceCommand ListDevices() =>
        Cmd("adb.devices", DeviceRisk.Leitura, ["devices"], requiresTarget: false);

    public static DeviceCommand ListLongDevices() =>
        Cmd("adb.devices-long", DeviceRisk.Leitura, ["devices", "-l"], requiresTarget: false);

    public static DeviceCommand StartServer() =>
        Cmd("adb.start-server", DeviceRisk.Reversivel, ["start-server"], requiresTarget: false);

    public static DeviceCommand KillServer() =>
        Cmd("adb.kill-server", DeviceRisk.Reversivel, ["kill-server"], requiresTarget: false);

    public static DeviceCommand FastbootDevices() =>
        new("fastboot.devices", DeviceRisk.Leitura, DeviceCommandTool.Fastboot,
            ["devices"], new Dictionary<string, string?>(), requiresTarget: false);

    // ---- leituras usadas pelos coletores ----

    public static DeviceCommand GetProp(string? property = null)
    {
        if (property is null)
            return Shell("android.getprop", DeviceRisk.Leitura, "getprop");
        if (!DeviceValidation.IsValidPropName(property))
            throw new ArgumentException("Nome de propriedade Android inválido.", nameof(property));
        return Cmd("android.getprop", DeviceRisk.Leitura,
            ShellTokens("getprop", property), Audit(("property", property)));
    }

    public static DeviceCommand ReadImei() =>
        Shell("android.imei", DeviceRisk.Leitura, "service call iphonesubinfo 1");

    public static DeviceCommand WhichSu() =>
        Shell("android.which-su", DeviceRisk.Leitura, "which su");

    public static DeviceCommand GetEnforce() =>
        Shell("android.getenforce", DeviceRisk.Leitura, "getenforce");

    public static DeviceCommand DumpsysAccount() =>
        Shell("android.dumpsys.account", DeviceRisk.Leitura, "dumpsys account");

    public static DeviceCommand PmListFeatures() =>
        Shell("android.pm-list-features", DeviceRisk.Leitura, "pm list features");

    public static DeviceCommand DumpsysDevicePolicy() =>
        Shell("android.dumpsys.device-policy", DeviceRisk.Leitura, "dumpsys device_policy");

    public static DeviceCommand DumpsysRole() =>
        Shell("android.dumpsys.role", DeviceRisk.Leitura, "dumpsys role");

    /// <summary>
    /// Desgaste («life») e reserva («eol») da memória interna, eMMC ou UFS. Os
    /// caminhos do UFS mudam com o processador, daí os asteriscos.
    /// </summary>
    public static DeviceCommand ProbeStorageWear() =>
        Shell("android.probe.storage-wear", DeviceRisk.Leitura,
            "for d in /sys/block/mmcblk0/device /sys/class/mmc_host/mmc0/mmc0:* /sys/devices/platform/*/health_descriptor /sys/devices/platform/*/*/health_descriptor; do "
            + "for n in life_time life_time_estimation_a life_time_estimation_b pre_eol_info eol_info; do "
            + "if [ -e \"$d/$n\" ]; then v=$(cat \"$d/$n\" 2>&1); case $n in *eol*) k=eol;; *) k=life;; esac; "
            + "case $v in 0x*) echo \"$k:$v\";; *denied*) echo denied;; esac; fi; done; done; true");

    /// <summary>Android 10 e seguintes.</summary>
    public static DeviceCommand DumpsysThermalService() =>
        Shell("android.dumpsys.thermalservice", DeviceRisk.Leitura, "dumpsys thermalservice");

    public static DeviceCommand DfData() =>
        Shell("android.df-data", DeviceRisk.Leitura, "df /data");

    public static DeviceCommand ReadMemInfo() =>
        Shell("android.read-meminfo", DeviceRisk.Leitura, "cat /proc/meminfo");

    public static DeviceCommand WmSize() =>
        Shell("android.wm-size", DeviceRisk.Leitura, "wm size");

    public static DeviceCommand DumpsysSensorService() =>
        Shell("android.dumpsys.sensor-service", DeviceRisk.Leitura, "dumpsys sensorservice");

    public static DeviceCommand Uptime() =>
        Shell("android.uptime", DeviceRisk.Leitura, "uptime");

    public static DeviceCommand ReadUptimeProc() =>
        Shell("android.read-uptime-proc", DeviceRisk.Leitura, "cat /proc/uptime");

    public static DeviceCommand DumpsysBattery() =>
        Shell("android.dumpsys.battery", DeviceRisk.Leitura, "dumpsys battery");

    public static DeviceCommand ProbeBatterySysfs() =>
        Shell("android.probe.battery-sysfs", DeviceRisk.Leitura,
            "for f in battery/cycle_count battery/battery_cycle battery/charge_full battery/charge_full_design bms/charge_full bms/charge_full_design max170xx_battery/charge_full max170xx_battery/charge_full_design; do n=/sys/class/power_supply/$f; if [ -e $n ]; then v=$(cat $n 2>/dev/null); if [ -z \"$v\" ]; then echo \"$f:denied\"; else echo \"$f:value:$v\"; fi; else echo \"$f:missing\"; fi; done");

    public static DeviceCommand DumpsysBatteryStatsCapacity() =>
        Shell("android.dumpsys.batterystats-capacity", DeviceRisk.Leitura,
            "dumpsys batterystats | grep -i \"learned battery capacity\"");

    public static DeviceCommand ListPackages(
        bool userOnly = false,
        bool systemOnly = false,
        bool disabledOnly = false,
        bool includeUninstalled = false,
        bool includeInstaller = false,
        bool includeApkPath = false,
        bool userZero = true)
    {
        if (userOnly && systemOnly)
            throw new ArgumentException("Os filtros userOnly e systemOnly são mutuamente exclusivos.");
        var args = new List<string> { "shell", "pm", "list", "packages" };
        if (userOnly) args.Add("-3");
        if (systemOnly) args.Add("-s");
        if (disabledOnly) args.Add("-d");
        if (includeUninstalled) args.Add("-u");
        if (includeInstaller) args.Add("-i");
        if (includeApkPath) args.Add("-f");
        if (userZero) args.AddRange(["--user", "0"]);
        return Cmd("android.list-packages", DeviceRisk.Leitura, args, Audit(
            ("userOnly", userOnly ? "true" : null),
            ("systemOnly", systemOnly ? "true" : null),
            ("disabledOnly", disabledOnly ? "true" : null),
            ("includeUninstalled", includeUninstalled ? "true" : null),
            ("includeInstaller", includeInstaller ? "true" : null),
            ("includeApkPath", includeApkPath ? "true" : null)));
    }

    /// <summary>
    /// A assinatura das apps que não vieram da Play Store, sem copiar os APK. Por app: «#pacote»,
    /// «v2» e o bloco de assinatura, ou «v1» e o ficheiro de META-INF, em base64. «#fim» fecha a lista.
    /// O bloco vem mesmo antes do índice do ZIP, cuja posição está nos últimos 6 bytes do ficheiro.
    /// </summary>
    public static DeviceCommand ReadSideloadedSigners() =>
        Shell("android.sideloaded-signers", DeviceRisk.Leitura,
            // Sem a lista não se escreve o «#fim»: uma falha do pm não pode parecer «nenhuma app».
            "p=$(pm list packages -3 -f -i) || exit 1; "
            + "echo \"$p\" | grep -v 'installer=com.android.vending' | while read -r l _; do "
            + "case $l in package:*) ;; *) continue;; esac; l=${l#package:}; f=${l%=*}; echo \"#${l##*=}\"; "
            + "s=$(stat -c %s \"$f\"); o=$(tail -c 6 \"$f\" | od -An -tu4 -N4); "
            + "if [ \"$(tail -c $((s-o+16)) \"$f\" | head -c 16)\" = 'APK Sig Block 42' ]; then "
            + "n=$(tail -c $((s-o+24)) \"$f\" | od -An -tu4 -N4); echo v2; "
            // Um bloco real tem uns KB: um tamanho absurdo fica por verificar.
            + "[ $n -gt 0 ] && [ $n -lt 1048576 ] && tail -c $((s-o+n+8)) \"$f\" | head -c $((n+8)) | base64; "
            + "else echo v1; e=$(unzip -l \"$f\" | grep -oE 'META-INF/[^/]+[.](RSA|DSA|EC)$' | head -n 1); "
            + "[ -n \"$e\" ] && unzip -p \"$f\" \"$e\" | base64; fi; done 2>/dev/null; echo '#fim'");

    /// <summary>SHA-256 do ficheiro principal de uma aplicação instalada.</summary>
    public static DeviceCommand PackageFileHash(string package)
    {
        package = RequirePackage(package);
        return Shell("android.package-hash", DeviceRisk.Leitura,
            "sha256sum \"$(pm path " + package + " | head -n 1 | cut -d: -f2)\"", Audit(("package", package)));
    }

    public static DeviceCommand DumpsysPackage(string? package = null)
    {
        if (package is null)
            return Shell("android.dumpsys.package", DeviceRisk.Leitura, "dumpsys package");
        RequirePackage(package);
        return Cmd("android.dumpsys.package", DeviceRisk.Leitura,
            ShellTokens("dumpsys", "package", package), Audit(("package", package)));
    }

    public static DeviceCommand DumpsysAppOps() =>
        Shell("android.dumpsys.appops", DeviceRisk.Leitura, "dumpsys appops");

    public static DeviceCommand DumpsysUser() =>
        Shell("android.dumpsys.user", DeviceRisk.Leitura, "dumpsys user");

    public static DeviceCommand SettingsGet(string ns, string key)
    {
        ns = DeviceValidation.RequireSettingsNamespace(ns);
        key = DeviceValidation.RequireSettingsKey(key);
        return Cmd("android.settings.get", DeviceRisk.Leitura,
            ShellTokens("settings", "get", ns, key), Audit(("namespace", ns), ("key", key)));
    }

    public static DeviceCommand ReadVerifierSettings() =>
        Shell("android.read-verifier-settings", DeviceRisk.Leitura,
            "echo V1=$(settings get global package_verifier_enable); echo V2=$(settings get global verifier_verify_adb_installs)");

    public static DeviceCommand ReadMaintenanceSettings() =>
        Shell("android.read-maintenance-settings", DeviceRisk.Leitura,
            "settings get global window_animation_scale; settings get global transition_animation_scale; settings get global animator_duration_scale; settings get global low_power");

    public static DeviceCommand LogcatCrash() =>
        Cmd("android.logcat-crash", DeviceRisk.Leitura,
            ["logcat", "-d", "-b", "crash", "-t", "80"]);

    public static DeviceCommand ReadDropboxCrashCounts() =>
        Shell("android.read-dropbox-crash-counts", DeviceRisk.Leitura,
            "d=$(dumpsys dropbox 2>/dev/null); case \"$d\" in ''|*'DUMP TIMEOUT'*) exit 1;; esac; echo \"$d\" | grep -oE \"(data_app|system_app|system_server)_(native_crash|crash|anr|watchdog)|SYSTEM_TOMBSTONE \" | sort | uniq -c");

    /// <summary>Bloqueios guardados em ficheiro: ficam cá depois de a lista de falhas os deitar fora.</summary>
    public static DeviceCommand CountAnrFiles() =>
        Shell("android.count-anr-files", DeviceRisk.Leitura,
            "ls /data/anr 2>/dev/null | grep -c \"^anr_\"; true");

    /// <summary>
    /// Paragens do kernel nos registos do arranque anterior que o Android guardou. Os Samsung
    /// juntam a data ao nome. O kernel repete a frase na linha «end», que não conta.
    /// </summary>
    public static DeviceCommand CountKernelPanics() =>
        Shell("android.count-kernel-panics", DeviceRisk.Leitura,
            "d=$(dumpsys dropbox 2>/dev/null); case \"$d\" in ''|*'DUMP TIMEOUT'*) exit 1;; esac; for t in $(echo \"$d\" | grep -oE \"SYSTEM_LAST_KMSG[A-Za-z0-9_]*\" | sort -u); do dumpsys -t 20 dropbox --print $t 2>/dev/null; done | grep \"Kernel panic - not syncing\" | grep -vc \"end Kernel panic\"; true");

    /// <summary>Quantas falhas nativas guardadas pertencem a cada processo.</summary>
    public static DeviceCommand ReadTombstoneProcesses() =>
        Shell("android.read-tombstone-processes", DeviceRisk.Leitura,
            "dumpsys -t 20 dropbox --print SYSTEM_TOMBSTONE 2>/dev/null | grep -oE \">>> [^ ]+ <<<\" | sort | uniq -c");

    /// <summary>
    /// Hora da última falha nativa e hora do telemóvel. O Android só guarda os últimos
    /// registos: a contagem não desce quando a causa desaparece, a hora sim.
    /// </summary>
    public static DeviceCommand ReadLastTombstoneTime() =>
        Shell("android.read-last-tombstone-time", DeviceRisk.Leitura,
            "dumpsys dropbox 2>/dev/null | grep \"SYSTEM_TOMBSTONE \" | tail -n 1 | cut -c1-19; date \"+%Y-%m-%d %H:%M:%S\"");

    public static DeviceCommand CountProcesses() =>
        Shell("android.count-processes", DeviceRisk.Leitura,
            "ps -A 2>/dev/null | wc -l");

    public static DeviceCommand ProbeBatteryLive() =>
        Shell("android.probe.battery-live", DeviceRisk.Leitura,
            "for f in current_now voltage_now temp status capacity; do cat /sys/class/power_supply/battery/$f 2>/dev/null || echo _; done");

    public static DeviceCommand ProbeThermalZones() =>
        Shell("android.probe.thermal-zones", DeviceRisk.Leitura,
            "for z in /sys/class/thermal/thermal_zone*; do echo $(cat $z/type 2>/dev/null):$(cat $z/temp 2>/dev/null); done");

    public static DeviceCommand ProbeCpuFrequencies() =>
        Shell("android.probe.cpu-frequencies", DeviceRisk.Leitura,
            "for c in /sys/devices/system/cpu/cpu[0-9]*/cpufreq/scaling_cur_freq; do cat $c 2>/dev/null; done");

    public static DeviceCommand ProbeScreenState() =>
        Shell("android.probe.screen-state", DeviceRisk.Leitura,
            "settings get system screen_brightness; settings get system screen_brightness_mode; settings get global stay_on_while_plugged_in");

    public static DeviceCommand ResolveHomeActivity(bool useCmdPackage = true) =>
        Shell(useCmdPackage ? "android.resolve-home.cmd" : "android.resolve-home.pm", DeviceRisk.Leitura,
            useCmdPackage
                ? "cmd package resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME"
                : "pm resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME");


    public static DeviceCommand DumpsysWebViewUpdate() =>
        Shell("android.dumpsys.webviewupdate", DeviceRisk.Leitura, "dumpsys webviewupdate");

    public static DeviceCommand ResolveImageCapture() =>
        Shell("android.resolve-image-capture", DeviceRisk.Leitura,
            "cmd package resolve-activity --brief -a android.media.action.IMAGE_CAPTURE --user 0");

    public static DeviceCommand QueryLauncherActivities() =>
        Shell("android.query-launcher-activities", DeviceRisk.Leitura,
            "pm query-activities --components -a android.intent.action.MAIN -c android.intent.category.LAUNCHER");

    public static DeviceCommand LogcatTag(string tag)
    {
        if (!DeviceValidation.IsValidPropName(tag))
            throw new ArgumentException("Tag de logcat inválida.", nameof(tag));
        return Cmd("android.logcat-tag", DeviceRisk.Leitura,
            ["logcat", "-d", "-s", tag + ":*"], Audit(("tag", tag)));
    }

    public static DeviceCommand ClearLogcat() =>
        Cmd("android.logcat-clear", DeviceRisk.Reversivel, ["logcat", "-c"]);

    internal static DeviceCommand Bugreport(string localPath)
    {
        localPath = DeviceValidation.RequireLocalPath(localPath);
        return Cmd("android.bugreport", DeviceRisk.Leitura, ["bugreport", localPath],
            Audit(("localPath", localPath)));
    }

    /// <summary>Os relatórios que o Android guarda no próprio telemóvel, um nome por linha.</summary>
    internal static DeviceCommand ListPhoneBugreports() =>
        Shell("android.bugreport.list", DeviceRisk.Leitura, "ls /bugreports/");

    /// <summary>Apaga um ficheiro de relatório pelo nome exato, nunca uma pasta nem um padrão.</summary>
    internal static DeviceCommand RemovePhoneBugreport(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"\A(?:dumpstate|bugreport)-[A-Za-z0-9._-]+\.(?:zip|txt|tmp)\z"))
            throw new ArgumentException("Nome de relatório inesperado.", nameof(name));
        return Shell("android.bugreport.remove", DeviceRisk.Reversivel, $"rm -f /bugreports/{name}",
            Audit(("name", name)));
    }

    /// <summary>Estado do serviço que gera o zip — um cliente adb morto não o mata.</summary>
    internal static DeviceCommand ProbeDumpstate() =>
        Shell("android.probe.dumpstate", DeviceRisk.Leitura,
            "echo running=$(getprop dumpstate.is_running); echo svcz=$(getprop init.svc.dumpstatez); echo svc=$(getprop init.svc.dumpstate); ps -A -o ARGS 2>/dev/null | grep \"[d]umpstate -S\"");

    /// <summary>
    /// Pede ao init a paragem do serviço de bugreport — o mesmo mecanismo que o
    /// BugreportManager do Android usa para cancelar. Abortar perde apenas essa
    /// recolha de diagnóstico; deixar um dumpstate órfão vivo bloqueia todos os
    /// bugreports seguintes até o serviço sair (o A10 real ficou assim >1 h).
    /// </summary>
    internal static DeviceCommand StopDumpstate() =>
        Shell("android.stop-dumpstate", DeviceRisk.Reversivel,
            "setprop ctl.stop dumpstatez 2>/dev/null; setprop ctl.stop dumpstate 2>/dev/null");

    // ---- escrita / controlo ----

    public static DeviceCommand Install(string apkPath)
    {
        apkPath = DeviceValidation.RequireLocalPath(apkPath);
        return Cmd("android.install", DeviceRisk.Reversivel, ["install", "-r", apkPath],
            Audit(("apkPath", apkPath)));
    }

    public static DeviceCommand Uninstall(string package, bool keepData = true)
    {
        package = RequirePackage(package);
        var args = new List<string> { "shell", "pm", "uninstall" };
        if (keepData) args.Add("-k");
        args.AddRange(["--user", "0", package]);
        return Cmd("android.uninstall", DeviceRisk.Destrutivo, args,
            Audit(("package", package), ("keepData", keepData ? "true" : "false")));
    }

    public static DeviceCommand DisableUser(string package)
    {
        package = RequirePackage(package);
        return Cmd("android.disable-user", DeviceRisk.Reversivel,
            ShellTokens("pm", "disable-user", "--user", "0", package), Audit(("package", package)));
    }

    public static DeviceCommand Enable(string package)
    {
        package = RequirePackage(package);
        return Cmd("android.enable", DeviceRisk.Reversivel,
            ShellTokens("pm", "enable", "--user", "0", package), Audit(("package", package)));
    }

    public static DeviceCommand InstallExisting(string package)
    {
        package = RequirePackage(package);
        return Cmd("android.install-existing", DeviceRisk.Reversivel,
            ShellTokens("cmd", "package", "install-existing", "--user", "0", package), Audit(("package", package)));
    }

    public static DeviceCommand ForceStop(string package, bool userZero = true)
    {
        package = RequirePackage(package);
        var args = new List<string> { "shell", "am", "force-stop" };
        if (userZero) args.AddRange(["--user", "0"]);
        args.Add(package);
        return Cmd("android.force-stop", DeviceRisk.Reversivel, args,
            Audit(("package", package), ("userZero", userZero ? "true" : "false")));
    }

    public static DeviceCommand TrimCaches() =>
        Shell("android.trim-caches", DeviceRisk.Reversivel, "pm trim-caches 512G");

    /// <summary>
    /// O `--cache-only` só existe a partir do Android 13 (SDK 33). Antes disso o `pm clear`
    /// ignora a opção, apaga TODOS os dados da app e responde «Success». A versão é lida no
    /// próprio telemóvel, na mesma linha do comando; por ler ou antiga, não se limpa nada.
    /// </summary>
    public static DeviceCommand ClearCacheOnly(string package)
    {
        package = RequirePackage(package);
        return Shell("android.clear-cache-only", DeviceRisk.Reversivel,
            "if [ \"$(getprop ro.build.version.sdk)\" -ge 33 ]; then pm clear --cache-only " + package
            + "; else echo 'precisa de Android 13 ou superior, nada foi apagado'; exit 1; fi",
            Audit(("package", package)));
    }

    public static DeviceCommand SettingsPut(string ns, string key, string value)
    {
        ns = DeviceValidation.RequireSettingsNamespace(ns);
        key = DeviceValidation.RequireSettingsKey(key);
        value = DeviceValidation.RequireSettingValue(value);
        return Cmd("android.settings.put", DeviceRisk.Reversivel,
            ShellTokens("settings", "put", ns, key, value),
            Audit(("namespace", ns), ("key", key), ("value", value)));
    }

    public static DeviceCommand SettingsDelete(string ns, string key)
    {
        ns = DeviceValidation.RequireSettingsNamespace(ns);
        key = DeviceValidation.RequireSettingsKey(key);
        return Cmd("android.settings.delete", DeviceRisk.Reversivel,
            ShellTokens("settings", "delete", ns, key), Audit(("namespace", ns), ("key", key)));
    }

    public static DeviceCommand AppOpsGet(string package, string op)
    {
        package = RequirePackage(package);
        if (!DeviceValidation.IsValidAppOp(op))
            throw new ArgumentException("App-op inválido.", nameof(op));
        return Cmd("android.appops.get", DeviceRisk.Leitura,
            ShellTokens("cmd", "appops", "get", package, op),
            Audit(("package", package), ("op", op)));
    }

    public static DeviceCommand AppOpsSet(string package, string op, string mode)
    {
        package = RequirePackage(package);
        if (!DeviceValidation.IsValidAppOp(op))
            throw new ArgumentException("App-op inválido.", nameof(op));
        if (!DeviceValidation.IsValidAppOpsMode(mode))
            throw new ArgumentException("Modo app-op inválido.", nameof(mode));
        return Cmd("android.appops.set", DeviceRisk.Reversivel,
            ShellTokens("cmd", "appops", "set", package, op, mode),
            Audit(("package", package), ("op", op), ("mode", mode)));
    }

    public static DeviceCommand PmGrant(string package, string permission)
    {
        package = RequirePackage(package);
        if (!DeviceValidation.IsValidPermission(permission))
            throw new ArgumentException("Permissão Android inválida.", nameof(permission));
        return Cmd("android.pm.grant", DeviceRisk.Reversivel,
            ShellTokens("pm", "grant", package, permission),
            Audit(("package", package), ("permission", permission)));
    }

    public static DeviceCommand AddRoleHolder(string role, string package)
    {
        role = DeviceValidation.NormalizeRoleName(role);
        package = RequirePackage(package);
        return Cmd("android.role.add-holder", DeviceRisk.Reversivel,
            ShellTokens("cmd", "role", "add-role-holder", role, package),
            Audit(("role", role), ("package", package)));
    }

    public static DeviceCommand RemoveRoleHolder(string role, string package)
    {
        role = DeviceValidation.NormalizeRoleName(role);
        package = RequirePackage(package);
        return Cmd("android.role.remove-holder", DeviceRisk.Reversivel,
            ShellTokens("cmd", "role", "remove-role-holder", role, package),
            Audit(("role", role), ("package", package)));
    }

    public static DeviceCommand SetHomeActivity(string component)
    {
        component = DeviceValidation.RequireComponent(component);
        return Cmd("android.set-home-activity", DeviceRisk.Reversivel,
            ShellTokens("cmd", "package", "set-home-activity", "--user", "0", component),
            Audit(("component", component)));
    }

    internal static DeviceCommand Push(string localPath, string remotePath)
    {
        localPath = DeviceValidation.RequireLocalPath(localPath);
        remotePath = DeviceValidation.RequireRemoteTmpPath(remotePath);
        return Cmd("android.push", DeviceRisk.Reversivel, ["push", localPath, remotePath],
            Audit(("localPath", localPath), ("remotePath", remotePath)));
    }

    public static DeviceCommand Broadcast(string action, string? component = null,
        IReadOnlyList<BroadcastExtra>? extras = null)
    {
        if (!DeviceValidation.IsValidAndroidAction(action))
            throw new ArgumentException("Ação de broadcast inválida.", nameof(action));
        var args = new List<string> { "shell", "am", "broadcast", "-a", action };
        if (component is not null)
        {
            component = DeviceValidation.RequireComponent(component);
            args.AddRange(["-n", component]);
        }
        foreach (var extra in extras ?? [])
            args.AddRange([extra.Type, extra.Name, extra.Value]);
        var audit = new Dictionary<string, string?>
        {
            ["action"] = action,
            ["component"] = component,
            ["extras"] = extras is null or { Count: 0 } ? null : string.Join(",", extras.Select(e => e.Name)),
        };
        return Cmd("android.broadcast", DeviceRisk.Reversivel, args, audit);
    }


    public static DeviceCommand StartActivity(string component)
    {
        component = DeviceValidation.RequireComponent(component);
        return Cmd("android.start-activity", DeviceRisk.Reversivel,
            ShellTokens("am", "start", "--user", "0", "-n", component), Audit(("component", component)));
    }

    /// <summary>A página onde a pessoa descarrega a voz para falar sem Internet.</summary>
    public static DeviceCommand OpenVoiceDownload() =>
        Shell("android.open-voice-download", DeviceRisk.Reversivel,
            "am start -a android.speech.tts.engine.INSTALL_TTS_DATA -p " + AndroidProtectedPackages.GoogleVoice);

    public static DeviceCommand DisableLockSettings() =>
        Shell("android.locksettings.disable", DeviceRisk.Reversivel, "locksettings set-disabled true");

    public static DeviceCommand EnableThreeButtonOverlay() =>
        Shell("android.overlay.enable-three-button", DeviceRisk.Reversivel,
            "cmd overlay enable com.android.internal.systemui.navbar.threebutton");

    public static DeviceCommand SetAppLinksAllowed(string package, bool allowed)
    {
        package = RequirePackage(package);
        return Cmd("android.app-links.allowed", DeviceRisk.Reversivel,
            ShellTokens("pm", "set-app-links-allowed", "--user", "0", "--package", package, allowed ? "true" : "false"),
            Audit(("package", package), ("allowed", allowed ? "true" : "false")));
    }

    public static DeviceCommand NotificationAllowDnd(string package)
    {
        package = RequirePackage(package);
        return Cmd("android.notification.allow-dnd", DeviceRisk.Reversivel,
            ShellTokens("cmd", "notification", "allow_dnd", package), Audit(("package", package)));
    }

    public static DeviceCommand DeviceIdleWhitelistAdd(string package)
    {
        package = RequirePackage(package);
        return Cmd("android.deviceidle.whitelist-add", DeviceRisk.Reversivel,
            ShellTokens("dumpsys", "deviceidle", "whitelist", "+" + package), Audit(("package", package)));
    }

    public static DeviceCommand RemoveRemoteTmpPath(string remotePath)
    {
        remotePath = DeviceValidation.RequireRemoteTmpPath(remotePath);
        return Cmd("android.remote-tmp.remove", DeviceRisk.Destrutivo,
            ShellTokens("rm", "-rf", remotePath), Audit(("remotePath", remotePath)));
    }

    public static DeviceCommand MakeRemoteTmpPath(string remotePath)
    {
        remotePath = DeviceValidation.RequireRemoteTmpPath(remotePath);
        return Cmd("android.remote-tmp.mkdir", DeviceRisk.Reversivel,
            ShellTokens("mkdir", "-p", remotePath), Audit(("remotePath", remotePath)));
    }

    public static DeviceCommand ChangeRemoteTmpMode(string remotePath, string mode)
    {
        remotePath = DeviceValidation.RequireRemoteTmpPath(remotePath);
        if (mode is not ("644" or "755"))
            throw new ArgumentException("Modo remoto não permitido.", nameof(mode));
        return Cmd("android.remote-tmp.chmod", DeviceRisk.Reversivel,
            ShellTokens("chmod", mode, remotePath), Audit(("remotePath", remotePath), ("mode", mode)));
    }

    public static DeviceCommand BroadcastCorujaTime(string component, long epochMs)
    {
        component = DeviceValidation.RequireComponent(component);
        return Broadcast("org.abueloos.os.SYNC_TIME", component,
            [BroadcastExtra.Int64("epoch_ms", epochMs)]);
    }

    /// <summary>Contactos e opções da Coruja. O registo só guarda que foi enviado, nunca o conteúdo.</summary>
    internal static DeviceCommand BroadcastCorujaConfig(string component, System.Text.Json.Nodes.JsonObject config) =>
        Broadcast("org.abueloos.os.SET_LOCAL_CONFIG", component, [BroadcastExtra.Json("json", config)]);

    public static DeviceCommand ReverseAdd(int port)
    {
        port = DeviceValidation.RequirePort(port);
        return Cmd("adb.reverse.add", DeviceRisk.Reversivel,
            ["reverse", $"tcp:{port}", $"tcp:{port}"], Audit(("port", port.ToString())));
    }

    public static DeviceCommand ReverseRemove(int port)
    {
        port = DeviceValidation.RequirePort(port);
        return Cmd("adb.reverse.remove", DeviceRisk.Reversivel,
            ["reverse", "--remove", $"tcp:{port}"], Audit(("port", port.ToString())));
    }

    public static DeviceCommand Connect(string host, int port)
    {
        host = DeviceValidation.RequireHost(host);
        port = DeviceValidation.RequirePort(port);
        return Cmd("adb.connect", DeviceRisk.Reversivel, ["connect", Endpoint(host, port)],
            Audit(("host", host), ("port", port.ToString())), requiresTarget: false);
    }

    public static DeviceCommand Pair(string host, int port, string code)
    {
        host = DeviceValidation.RequireHost(host);
        port = DeviceValidation.RequirePort(port);
        if (!DeviceValidation.IsValidPairingCode(code))
            throw new ArgumentException("Código de pairing inválido — 6 dígitos.", nameof(code));
        return Cmd("adb.pair", DeviceRisk.Reversivel, ["pair", Endpoint(host, port), code],
            Audit(("host", host), ("port", port.ToString())), requiresTarget: false);
    }

    /// <summary>adb exige IPv6 entre parênteses retos para separar o endereço da porta.</summary>
    private static string Endpoint(string host, int port)
    {
        var printableHost = System.Net.IPAddress.TryParse(host, out var ip)
            && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{host}]"
            : host;
        return $"{printableHost}:{port}";
    }

    public static DeviceCommand SetDeviceOwner(string component)
    {
        component = DeviceValidation.RequireComponent(component);
        return Cmd("android.set-device-owner", DeviceRisk.Destrutivo,
            ShellTokens("dpm", "set-device-owner", component), Audit(("component", component)));
    }

    /// <summary>Reinicia um Samsung no modo em que recebe o sistema. Não altera nada: sai-se dele com os botões.</summary>
    public static DeviceCommand RebootToDownloadMode() =>
        Cmd("adb.reboot-download", DeviceRisk.Reversivel, ["reboot", "download"]);

    public static DeviceCommand KeyEvent(string keyEvent)
    {
        if (keyEvent is not ("KEYCODE_WAKEUP" or "KEYCODE_SLEEP"))
            throw new ArgumentException("Key event não permitido.", nameof(keyEvent));
        return Cmd("android.keyevent", DeviceRisk.Reversivel,
            ShellTokens("input", "keyevent", keyEvent), Audit(("keyEvent", keyEvent)));
    }

    public static DeviceCommand SetStayAwake(bool enabled) =>
        Cmd("android.stay-awake", DeviceRisk.Reversivel,
            ShellTokens("svc", "power", "stayon", enabled ? "true" : "false"),
            Audit(("enabled", enabled ? "true" : "false")));

    public static DeviceCommand DumpsysNfc() =>
        Cmd("android.dumpsys.nfc", DeviceRisk.Leitura, ShellTokens("dumpsys", "nfc"));

    public static DeviceCommand SetNfc(bool enabled) =>
        Cmd("android.set-nfc", DeviceRisk.Reversivel,
            ShellTokens("svc", "nfc", enabled ? "enable" : "disable"),
            Audit(("enabled", enabled ? "true" : "false")));

    public static DeviceCommand KillBackgroundApps() =>
        Shell("android.kill-background-apps", DeviceRisk.Reversivel, "am kill-all");

    public static DeviceCommand OpenBatteryOptimizationSettings() =>
        Cmd("android.open-battery-optimization", DeviceRisk.Reversivel,
            ShellTokens("am", "start", "-a", "android.settings.IGNORE_BATTERY_OPTIMIZATION_SETTINGS"));

    public static DeviceCommand OpenUrl(string url)
    {
        if (!DeviceValidation.IsSafeUrlForShell(url))
            throw new ArgumentException("URL inválido ou inseguro para abrir no dispositivo.", nameof(url));
        var uri = new Uri(url);
        var auditUrl = $"{uri.Scheme}://{uri.Authority}/";
        return Shell("android.open-url", DeviceRisk.Reversivel,
            $"am start -a android.intent.action.VIEW -d '{url}'",
            Audit(("url", auditUrl)));
    }

    /// <summary>Estado composto da bancada de perfil — valores booleanos/números fixos.</summary>
    public static DeviceCommand ApplyScreenStressState()
        => Shell("android.screen-stress.apply", DeviceRisk.Reversivel,
            "input keyevent KEYCODE_WAKEUP; svc power stayon true; settings put system screen_brightness_mode 0; settings put system screen_brightness 255");

    /// <summary>Saída da bancada antiga — volta a brilho automático e dorme.</summary>
    public static DeviceCommand ResetBenchScreenState()
        => Shell("android.screen-state.reset-bench", DeviceRisk.Reversivel,
            "settings put system screen_brightness_mode 1; svc power stayon false; input keyevent KEYCODE_SLEEP");

    /// <summary>Saída segura quando a leitura inicial do perfil falhou.</summary>
    public static DeviceCommand ResetScreenStateFallback()
        => Shell("android.screen-state.reset-fallback", DeviceRisk.Reversivel,
            "svc power stayon false; input keyevent KEYCODE_SLEEP");

    /// <summary>Repor o estado do ecrã — valores validados como números fechados.</summary>
    public static DeviceCommand RestoreScreenState(string? brightness, string? brightnessMode, string? stayOn)
    {
        static string Number(string value, string name, int min, int max)
        {
            if (!int.TryParse(value, out var n) || n < min || n > max)
                throw new ArgumentException("Valor de restauro inválido.", name);
            return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var parts = new List<string>();
        if (brightness is not null)
            parts.Add($"settings put system screen_brightness {Number(brightness, nameof(brightness), 0, int.MaxValue)}");
        if (brightnessMode is not null)
            parts.Add($"settings put system screen_brightness_mode {Number(brightnessMode, nameof(brightnessMode), 0, 1)}");
        if (stayOn is not null)
            parts.Add($"settings put global stay_on_while_plugged_in {Number(stayOn, nameof(stayOn), 0, int.MaxValue)}");
        else
            parts.Add("svc power stayon false");
        parts.Add("input keyevent KEYCODE_SLEEP");
        return Shell("android.screen-state.restore", DeviceRisk.Reversivel, string.Join("; ", parts), Audit(
            ("brightness", brightness), ("brightnessMode", brightnessMode), ("stayOn", stayOn)));
    }
}
