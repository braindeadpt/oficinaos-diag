using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// O audit log é provado como contrato de privacidade: cada escrita fica em
/// JSON Lines, mascarada, com undo quando existe; rotação e retenção são
/// mecânicas locais, sem UI nem telefone.
/// </summary>
public sealed class AuditLogTests
{
    [Fact]
    public async Task DeviceExec_AuditaSoEscritasETransportaOUndo()
    {
        var entries = new List<DeviceAuditEntry>();
        var sink = new Sink(entries);
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-exec-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        try
        {
            var exec = new DeviceExec(adb, sink, (_, _, _, _, _) =>
                new ToolProcessResult("", "", 0, false, false, true));
            var undoCommand = AdbCommands.SettingsPut("global", "low_power", "0");
            var undo = new DeviceAuditUndo(undoCommand.Id, undoCommand.AuditArguments);

            await exec.ExecuteAsync("SERIALTESTE1", AdbCommands.GetProp("ro.build.version.sdk"));
            await exec.ExecuteAsync("SERIALTESTE1", AdbCommands.SettingsPut("global", "low_power", "1"), undo: undo);

            var entry = Assert.Single(entries);
            Assert.Equal("android.settings.put", entry.CommandId);
            Assert.Equal("SERIALTESTE1", entry.Target);
            Assert.Equal("android.settings.put", entry.Undo!.CommandId);
            Assert.Equal("0", entry.Undo.Arguments["value"]);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Write_GravaJsonLinesMascaradoComResultadoEUndo()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-");
        try
        {
            var log = new AuditLog(dir.FullName);
            var command = AdbCommands.SettingsPut("global", "low_power", "1");
            var undoCommand = AdbCommands.SettingsPut("global", "low_power", "0");
            log.Write(new DeviceAuditEntry(
                DateTimeOffset.UtcNow,
                command.Id,
                command.Risk,
                "SERIALTESTE1",
                new Dictionary<string, string?>
                {
                    ["package"] = "com.exemplo.app",
                    ["imei"] = "490154203237518",
                    ["contact"] = "cliente@example.com",
                },
                Completed: true,
                ExitCode: 0,
                TimedOut: false,
                Cancelled: false,
                Rejected: false,
                RejectReason: null,
                Undo: new DeviceAuditUndo(undoCommand.Id, undoCommand.AuditArguments)));

            var line = Assert.Single(File.ReadLines(log.ActiveFile));
            Assert.DoesNotContain("SERIALTESTE1", line);
            Assert.DoesNotContain("490154203237518", line);
            Assert.DoesNotContain("cliente@example.com", line);
            Assert.Contains("SE", line);
            Assert.Contains("STE1", line);

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            Assert.Equal("android.settings.put", root.GetProperty("command").GetString());
            Assert.Equal("Reversivel", root.GetProperty("risk").GetString());
            Assert.True(root.GetProperty("result").GetProperty("completed").GetBoolean());
            Assert.Equal("0", root.GetProperty("undo").GetProperty("arguments").GetProperty("value").GetString());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Write_RodaPorTamanhoEMantemALinhaNovaNoAtivo()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-rotate-");
        try
        {
            var log = new AuditLog(dir.FullName);
            Directory.CreateDirectory(dir.FullName);
            var at = DateTimeOffset.UtcNow.ToString("O");
            var padding = new string('x', 380);
            var line = $"{{\"at\":\"{at}\",\"padding\":\"{padding}\"}}";
            File.WriteAllLines(log.ActiveFile,
                Enumerable.Repeat(line, (int)(AuditLog.MaxFileBytes / line.Length) + 2));

            log.Write(Entry());

            Assert.True(File.Exists(log.ActiveFile));
            Assert.Single(File.ReadLines(log.ActiveFile));
            Assert.NotEmpty(Directory.GetFiles(dir.FullName, "audit-*.jsonl"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Write_PodaEntradasAlemDaRetencao()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-retention-");
        try
        {
            var log = new AuditLog(dir.FullName) { RetentionDays = 30 };
            Directory.CreateDirectory(dir.FullName);
            var oldLine = JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow.AddDays(-31),
                command = "android.settings.put",
                arguments = new { value = "velho" },
            });
            File.WriteAllText(log.ActiveFile, oldLine + Environment.NewLine);

            log.Write(Entry());

            var lines = File.ReadLines(log.ActiveFile).ToList();
            Assert.Single(lines);
            Assert.DoesNotContain("velho", lines[0]);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Write_RetencaoZeroNaoPoda()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-keep-");
        try
        {
            var log = new AuditLog(dir.FullName) { RetentionDays = 0 };
            Directory.CreateDirectory(dir.FullName);
            var oldLine = JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow.AddYears(-3),
                command = "android.settings.put",
            });
            File.WriteAllText(log.ActiveFile, oldLine + Environment.NewLine);

            log.Write(Entry());

            Assert.Equal(2, File.ReadLines(log.ActiveFile).Count());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Write_ReparaLimiteDepoisDeLinhaIncompleta()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-boundary-");
        try
        {
            var log = new AuditLog(dir.FullName) { RetentionDays = 0 };
            Directory.CreateDirectory(dir.FullName);
            File.WriteAllText(log.ActiveFile, "{\"at\":\"" + DateTimeOffset.UtcNow.ToString("O") + "\"");

            log.Write(Entry());

            var lines = File.ReadLines(log.ActiveFile).ToList();
            Assert.Equal(2, lines.Count);
            using var doc = JsonDocument.Parse(lines[1]);
            Assert.Equal("android.settings.put", doc.RootElement.GetProperty("command").GetString());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void PruneNow_PodaSemNovaAcaoERemoveArtefactosInterrompidos()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-prune-");
        try
        {
            var log = new AuditLog(dir.FullName) { RetentionDays = 30 };
            Directory.CreateDirectory(dir.FullName);
            var oldLine = JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow.AddDays(-31),
                command = "android.settings.put",
                arguments = new { value = "velho" },
            });
            var recentLine = JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow,
                command = "android.settings.put",
                arguments = new { value = "novo" },
            });
            File.WriteAllText(log.ActiveFile,
                oldLine + Environment.NewLine + recentLine + Environment.NewLine);
            var tmp = log.ActiveFile + ".tmp";
            File.WriteAllText(tmp, oldLine + Environment.NewLine);

            log.PruneNow();

            var line = Assert.Single(File.ReadLines(log.ActiveFile));
            Assert.Contains("novo", line);
            Assert.Equal((byte)'{', File.ReadAllBytes(log.ActiveFile)[0]);
            Assert.False(File.Exists(tmp));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Write_FalhaDeDiscoNaoLanca()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-audit-io-");
        try
        {
            var notADirectory = Path.Combine(dir.FullName, "ficheiro");
            File.WriteAllText(notADirectory, "ocupado");
            var log = new AuditLog(notADirectory);

            log.Write(Entry());
        }
        finally { dir.Delete(true); }
    }

    private static DeviceAuditEntry Entry()
    {
        var command = AdbCommands.SettingsPut("global", "low_power", "1");
        return new DeviceAuditEntry(
            DateTimeOffset.UtcNow, command.Id, command.Risk, "SERIALTESTE1", command.AuditArguments,
            true, 0, false, false, false, null, null);
    }

    private sealed class Sink(List<DeviceAuditEntry> entries) : IDeviceAuditSink
    {
        public void Write(DeviceAuditEntry entry) => entries.Add(entry);
    }
}
