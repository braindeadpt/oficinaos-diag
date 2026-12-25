using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>Posse do slot de bugreport por marcador — órfão nosso vs recolha alheia.</summary>
public sealed class BugreportSlotOwnershipTests
{
    private static bool Vivo(int pid) => pid == 1111 || pid == 2222;

    [Fact]
    public void Marcadores_InstanciaVivaAlheia_Ocupado()
    {
        var files = new[] { @"C:\t\slot-SER-2222.active" };
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.BusyOther,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_PidMorto_OrdaoConfirmado()
    {
        var files = new[] { @"C:\t\slot-SER-7777.active" }; // 7777 não está vivo
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.OwnOrphan,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_ProprioPid_OrdaoConfirmado()
    {
        var files = new[] { @"C:\t\slot-SER-9999.active" };
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.OwnOrphan,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_Nenhum_SemProvaDePosse()
    {
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.NoMarkers,
            AndroidCollector.ClassifyBugreportMarkers(Array.Empty<string>(), ourPid: 9999, Vivo));
    }

    [Fact]
    public void Marcadores_MisturaVivoEMorto_OcupadoGanha()
    {
        var files = new[] { @"C:\t\slot-SER-7777.active", @"C:\t\slot-SER-1111.active" };
        Assert.Equal(AndroidCollector.BugreportSlotVerdict.BusyOther,
            AndroidCollector.ClassifyBugreportMarkers(files, ourPid: 9999, Vivo));
    }

    [Fact]
    public async Task RelatorioDestaLeitura_SaiDoTelemovel_OsOutrosFicam()
    {
        var dir = Directory.CreateTempSubdirectory("oficinadiag-br-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        var pedido = false;
        var apagados = new List<string>();
        try
        {
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                ToolProcessResult Ok(string output) => new(output, "", 0, false, false, true);
                if (line.Contains("rm -f /bugreports/")) { lock (apagados) apagados.Add(line.Split('/')[^1]); return Ok(""); }
                if (line.Contains("ls /bugreports/"))
                    return Ok("dumpstate-antigo.zip\n" + (pedido ? "dumpstate-novo.zip\ndumpstate-novo-dumpstate_log-1.txt\ndumpstate-novo.tmp\ndumpstate-stats.txt\n" : ""));
                if (line.Contains("dumpstate.is_running")) return Ok("running=0\nsvcz=stopped\nsvc=stopped\n");
                if (arguments.Contains("bugreport")) { pedido = true; return Ok(""); }
                if (line.Contains("getprop"))
                    return Ok("[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n");
                return Ok("");
            });

            await new AndroidCollector(exec, securityAudit: false, bugreportConsent: true)
                .CollectAsync("BRLIMPA1", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

            Assert.True(pedido);
            Assert.Equal(["dumpstate-novo-dumpstate_log-1.txt", "dumpstate-novo.tmp", "dumpstate-novo.zip"], apagados.Order(StringComparer.Ordinal));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Orfao_StopFalha_MarcadorMortoSobrevive()
    {
        // PR-Agent: os marcadores órfãos eram apagados ANTES do stop — se o
        // stop falhasse, o dumpstate ficava vivo sem prova de posse e o scan
        // seguinte classificava-o como alheio para sempre. Agora só se apagam
        // depois de o serviço desaparecer.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-slot-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        const string serial = "SLOTORD1";
        var marcadorMorto = AndroidCollector.BugreportMarkerPath(serial, 3999996); // pid morto
        try
        {
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                    // Sempre vivo: o stop nunca consegue terminar o serviço.
                    return new ToolProcessResult("running=1\nsvcz=running\nsvc=stopped\n", "", 0, false, false, true);
                if (line.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            Directory.CreateDirectory(Path.GetDirectoryName(marcadorMorto)!);
            File.WriteAllText(marcadorMorto, "");
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true);

            await collector.CollectAsync(serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.True(File.Exists(marcadorMorto), "o marcador órfão não podia ser apagado com o stop falhado");
        }
        finally
        {
            try { File.Delete(marcadorMorto); } catch { }
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task LimpezaFalha_ProprioMarcadorSobreviveParaOScanSeguinte()
    {
        // PR-Agent: o finally apagava o marcador de posse mesmo quando a
        // limpeza não conseguia parar o dumpstate — a prova de posse morria
        // com ela e o nosso próprio dumpstate ficava «alheio» para sempre.
        var dir = Directory.CreateTempSubdirectory("oficinadiag-slot-");
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        const string serial = "SLOTORD2";
        var marcadorProprio = AndroidCollector.BugreportMarkerPath(serial, Environment.ProcessId);
        try
        {
            var sondas = 0;
            var exec = new DeviceExec(adb, null, (_, arguments, _, _, _) =>
            {
                var line = string.Join(' ', arguments);
                if (line.Contains("dumpstate.is_running"))
                {
                    sondas++;
                    // 1.ª sonda (verificação do slot à entrada): livre.
                    // Todas as seguintes (limpeza): o serviço não morre.
                    return sondas == 1
                        ? new ToolProcessResult("running=0\nsvcz=stopped\nsvc=stopped\n", "", 0, false, false, true)
                        : new ToolProcessResult("running=1\nsvcz=running\nsvc=stopped\n", "", 0, false, false, true);
                }
                if (line.Contains("getprop"))
                    return new ToolProcessResult(
                        "[ro.product.brand]: [samsung]\n[ro.product.model]: [SM-A105F]\n[ro.build.version.release]: [11]\n",
                        "", 0, false, false, true);
                if (line.Contains("bugreport"))
                    return new ToolProcessResult("", "", 0, false, false, true);
                return new ToolProcessResult("", "", 0, false, false, true);
            });
            try { File.Delete(marcadorProprio); } catch { }
            var collector = new AndroidCollector(exec, securityAudit: false, bugreportConsent: true);

            await collector.CollectAsync(serial, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.True(File.Exists(marcadorProprio),
                "com a limpeza falhada o marcador de posse tem de sobreviver para o scan seguinte o libertar");
        }
        finally
        {
            try { File.Delete(marcadorProprio); } catch { }
            dir.Delete(true);
        }
    }
}
