using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

public sealed class AndroidAppsTests
{
    private static string Text(DeviceCommand command)
    {
        var args = command.Arguments;
        return args.Count > 0 && args[0] == "shell"
            ? args.Count == 2 ? args[1] : string.Join(' ', args.Skip(1))
            : string.Join(' ', args);
    }

    private static AndroidAppManager Manager(
        Func<string, DeviceCommand, int, CancellationToken, Task<string?>> shell) =>
        new(new DeviceExec("adb"), shell);

    private static DeviceAction Action(AndroidAppActionKind kind, string package)
    {
        var command = AndroidAppRules.CommandFor(kind, package);
        return new DeviceAction(AndroidAppRules.IdFor(kind), command.Risk, command);
    }

    [Fact]
    public void ParsePackageLines_PathComPaddingEPacoteComInstaller()
    {
        const string output =
            "package:/data/app/~~abc==/com.exemplo-xyz==/base.apk=com.exemplo.app installer=com.android.packageinstaller\r\n" +
            "package:com.sem.path installer=null\r\n" +
            "lixo\r\n";

        var found = AndroidAppParsing.ParsePackageLines(output);

        Assert.Equal(2, found.Count);
        Assert.Equal("com.exemplo.app", found[0].Package);
        Assert.Equal("com.android.packageinstaller", found[0].Installer);
        Assert.Equal("com.sem.path", found[1].Package);
        Assert.Null(found[1].Installer);
    }

    [Fact]
    public void ParseHomePackage_ComponenteEPackageSemBarra()
    {
        Assert.Equal("com.google.android.apps.nexuslauncher",
            AndroidAppParsing.ParseHomePackage(
                "priority=0 preferredOrder=0 match=0x108000\n" +
                "com.google.android.apps.nexuslauncher/.NexusLauncherActivity\n"));
        Assert.Equal("com.android.launcher3",
            AndroidAppParsing.ParseHomePackage("com.android.launcher3\n"));
        Assert.Null(AndroidAppParsing.ParseHomePackage("No activity found\n"));
    }

    [Fact]
    public void Actions_UserEnabled_DesinstalaEForcaParagem()
    {
        var e = new AndroidAppEntry
        {
            PackageName = "com.exemplo.app",
            Kind = AndroidAppKind.User,
            State = AndroidAppState.Enabled,
        };

        var kinds = AndroidAppRules.ActionsFor(e, null, 28).Select(AndroidAppRules.KindOf).ToList();

        Assert.Equal([AndroidAppActionKind.Uninstall, AndroidAppActionKind.ForceStop], kinds);
        Assert.Null(AndroidAppRules.ActionsFor(e, null, 28)[0].Desfazer);
    }

    [Fact]
    public void Actions_SystemEnabled_DesativaComUndoEnable()
    {
        var e = new AndroidAppEntry
        {
            PackageName = "com.oem.bloat",
            Kind = AndroidAppKind.System,
            State = AndroidAppState.Enabled,
        };

        var disable = Assert.Single(AndroidAppRules.ActionsFor(e, null, 28),
            a => AndroidAppRules.KindOf(a) == AndroidAppActionKind.Disable);

        Assert.Equal("pm disable-user --user 0 com.oem.bloat", Text(disable.Comando));
        Assert.Equal(AndroidAppActionKind.Enable, AndroidAppRules.KindOf(disable.Desfazer!));
        Assert.Equal("pm enable --user 0 com.oem.bloat", Text(disable.Desfazer!.Comando));
    }

    [Fact]
    public void Actions_PacoteProtegidoOuLauncher_NaoTemAcoes()
    {
        AndroidAppEntry Entry(string p) => new()
        {
            PackageName = p,
            Kind = AndroidAppKind.System,
            State = AndroidAppState.Enabled,
        };

        Assert.Empty(AndroidAppRules.ActionsFor(Entry("com.android.systemui"), null, 28));
        Assert.Empty(AndroidAppRules.ActionsFor(Entry("com.google.android.gms"), null, 28));
        Assert.Empty(AndroidAppRules.ActionsFor(Entry("com.launcher.atual"), "com.launcher.atual", 28));
    }

    [Fact]
    public void Actions_SystemUninstalled_ReporComUndoUninstall()
    {
        var e = new AndroidAppEntry
        {
            PackageName = "com.oem.removido",
            Kind = AndroidAppKind.System,
            State = AndroidAppState.Uninstalled,
        };

        var restore = Assert.Single(AndroidAppRules.ActionsFor(e, null, 28));

        Assert.Equal(AndroidAppActionKind.Restore, AndroidAppRules.KindOf(restore));
        Assert.Equal("cmd package install-existing --user 0 com.oem.removido", Text(restore.Comando));
        Assert.Equal(AndroidAppActionKind.Uninstall, AndroidAppRules.KindOf(restore.Desfazer!));
    }

    [Fact]
    public void Actions_SystemUninstalled_Android7SemRestore()
    {
        var e = new AndroidAppEntry
        {
            PackageName = "com.oem.removido",
            Kind = AndroidAppKind.System,
            State = AndroidAppState.Uninstalled,
        };

        Assert.Empty(AndroidAppRules.ActionsFor(e, null, 25));
    }

    [Fact]
    public async Task Manager_ListaUserSystemDisabledEUninstalled()
    {
        var calls = new List<string>();
        var manager = Manager(async (serial, command, _, _) =>
        {
            var text = Text(command);
            calls.Add(text);
            return text switch
            {
                "pm list packages -3 -i -f --user 0" =>
                    "package:/data/app/x=br.com.app installer=com.android.packageinstaller\n",
                "pm list packages -s -i -f --user 0" =>
                    "package:/system/app/y=com.android.systemui\n" +
                    "package:/system/app/z=com.oem.bloat\n",
                "pm list packages -d -i -f --user 0" =>
                    "package:com.oem.off\n",
                "pm list packages -s -u -i -f --user 0" =>
                    "package:/system/app/z=com.oem.bloat\n" +
                    "package:com.oem.removido\n",
                "cmd package resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME" =>
                    "priority=0\ncom.oem.launcher/.Home\n",
                "getprop ro.build.version.sdk" => "28\n",
                _ => "",
            };
        });

        var inv = await manager.ListAsync("SERIAL1");

        Assert.Null(inv.Error);
        Assert.Equal("com.oem.launcher", inv.HomePackage);
        var user = Assert.Single(inv.Apps, a => a.PackageName == "br.com.app");
        Assert.Equal(AndroidAppKind.User, user.Kind);
        Assert.Contains(user.Actions, a => AndroidAppRules.KindOf(a) == AndroidAppActionKind.Uninstall);
        var bloat = Assert.Single(inv.Apps, a => a.PackageName == "com.oem.bloat");
        Assert.Equal(AndroidAppState.Enabled, bloat.State);
        Assert.Contains(bloat.Actions, a => AndroidAppRules.KindOf(a) == AndroidAppActionKind.Disable);
        var off = Assert.Single(inv.Apps, a => a.PackageName == "com.oem.off");
        Assert.Equal(AndroidAppState.Disabled, off.State);
        var removed = Assert.Single(inv.Apps, a => a.PackageName == "com.oem.removido");
        Assert.Equal(AndroidAppState.Uninstalled, removed.State);
        Assert.Equal("critical",
            Assert.Single(inv.Apps, a => a.PackageName == "com.android.systemui").ProtectionReason);
    }

    [Fact]
    public async Task Manager_LauncherSemCmd_UsaPm()
    {
        var manager = Manager((_, command, _, _) => Task.FromResult<string?>(
            Text(command).StartsWith("pm list", StringComparison.Ordinal) ? ""
            : Text(command) == "getprop ro.build.version.sdk" ? "23\n"
            : Text(command) == "pm resolve-activity --brief --user 0 -a android.intent.action.MAIN -c android.intent.category.HOME"
                ? "com.oem.launcher/.Home\n"
            : null));

        var inv = await manager.ListAsync("SERIAL1");

        Assert.Null(inv.Error);
        Assert.Equal("com.oem.launcher", inv.HomePackage);
    }

    [Fact]
    public async Task RunAsync_SucessoDevolveUndo()
    {
        var manager = Manager((_, command, _, _) =>
            Task.FromResult<string?>(Text(command) == "pm disable-user --user 0 com.oem.bloat" ? "Success" : null));
        var undoCommand = AndroidAppRules.CommandFor(AndroidAppActionKind.Enable, "com.oem.bloat");
        var undo = new DeviceAction(AndroidAppRules.IdFor(AndroidAppActionKind.Enable),
            undoCommand.Risk, undoCommand);
        var command = AndroidAppRules.CommandFor(AndroidAppActionKind.Disable, "com.oem.bloat");
        var action = new DeviceAction(AndroidAppRules.IdFor(AndroidAppActionKind.Disable),
            command.Risk, command, Desfazer: undo);

        var r = await manager.RunAsync("SERIAL1", action);

        Assert.True(r.Ok);
        Assert.Equal(AndroidAppActionKind.Enable, AndroidAppRules.KindOf(r.Undo!));
    }

    [Fact]
    public async Task RunAsync_PacoteProtegidoNaoExecutaAdb()
    {
        var calls = 0;
        var manager = Manager((_, _, _, _) =>
        {
            calls++;
            return Task.FromResult<string?>("Success");
        });
        var action = Action(AndroidAppActionKind.ForceStop, "com.android.systemui");

        var r = await manager.RunAsync("SERIAL1", action);

        Assert.False(r.Ok);
        Assert.Equal("protected", r.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task RunAsync_FailureDoPmNaoEDesfeito()
    {
        var manager = Manager((_, _, _, _) =>
            Task.FromResult<string?>("Failure [DELETE_FAILED_INTERNAL_ERROR]"));
        var action = Action(AndroidAppActionKind.Uninstall, "br.com.app");

        var r = await manager.RunAsync("SERIAL1", action);

        Assert.False(r.Ok);
        Assert.Contains("DELETE_FAILED", r.Error);
    }
}
