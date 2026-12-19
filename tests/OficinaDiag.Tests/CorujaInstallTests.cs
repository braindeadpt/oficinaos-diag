using System.Text.Json;
using OficinaDiag.Devices;
using OficinaDiag.Devices.Exec;
using OficinaDiag.Install;
using OficinaDiag.Recipes;
using Xunit;

namespace OficinaDiag.Tests;

/// <summary>
/// DG-6b: contratos que não dependem de emulador — a receita real, a seleção
/// segura da limpeza, o payload anónimo de compatibilidade e o sigilo dos inputs.
/// </summary>
public sealed class CorujaInstallTests
{
    [Fact]
    public void ReceitaReal_CarregaTem35PassosEPontoSemRetornoNoOwner()
    {
        var recipe = RecipeLoader.Load(Repo.Read("recipes", "coruja.android.json"));

        Assert.Equal("coruja.android", recipe.Id);
        Assert.Equal("coruja", recipe.Product);
        Assert.Equal(35, recipe.Steps.Count);
        Assert.Equal(1, recipe.PointOfNoReturn);
        Assert.Equal("coruja.set-device-owner", recipe.Steps[1].Action);
        Assert.Equal("coruja.step.owner", recipe.Steps[1].LabelKey);
        Assert.Contains(recipe.Inputs, i => i.Id == "nuvem_key" && i.Sensitive);
        Assert.Contains(recipe.Inputs, i => i.Id == "owner_created_estimate" && i.Hidden);
        Assert.DoesNotContain(recipe.Steps, s => s.Action.Contains("shell", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(recipe.Steps, s => s.Action == "coruja.cleanup.apply");
        Assert.Contains(recipe.Steps, s => s.Action == "coruja.verify-sms");
    }

    [Fact]
    public async Task Simulacao_ProtecaoGanhaEAppDoUtilizadorNuncaSaiSemOwnerNovo()
    {
        var executor = FakeCleanupExecutor();

        var inventory = await CorujaCleanup.SimulateAsync(executor, ownerCreatedInThisRun: false);

        Assert.Contains("com.facebook.katana", inventory.FactoryRemovals);
        Assert.DoesNotContain("com.microsoft.office.word", inventory.FactoryRemovals);
        Assert.Contains("com.microsoft.office.word", inventory.ProtectedInList);
        Assert.Contains("com.instagram.android", inventory.UserCopiesKept);
        Assert.Empty(inventory.FreshUserRemovals);
        Assert.DoesNotContain(CorujaCleanup.CorujaPackage, inventory.FactoryRemovals);
    }

    [Fact]
    public async Task Simulacao_ComOwnerCriadoNestaExecucao_RemoveCopiaDoUtilizadorSemDados()
    {
        var executor = FakeCleanupExecutor();

        var inventory = await CorujaCleanup.SimulateAsync(executor, ownerCreatedInThisRun: true);

        Assert.Contains("com.instagram.android", inventory.FreshUserRemovals);
        Assert.Empty(inventory.UserCopiesKept);
    }

    [Fact]
    public async Task Aplicacao_RemoveUmPacoteComMenosK_EGravaRegistoReversivel()
    {
        using var dir = new TempDir();
        var calls = new List<string>();
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
        {
            var line = string.Join(' ', command.Arguments);
            calls.Add(command.Id + "|" + line);
            var output = command.Id switch
            {
                "android.uninstall" or "android.disable-user" => "Success",
                "android.dumpsys.role" => RoleDump,
                "android.read-meminfo" => "MemAvailable:       1024000 kB\n",
                "android.df-data" => "Filesystem 1K-blocks Used Available Use% Mounted on\n/dev/block/dm-4 10000000 5000000 5000000 50% /data\n",
                "android.count-processes" => "120\n",
                "android.dumpsys.package" => "android.permission.SEND_SMS: granted=true",
                _ => "",
            };
            return Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = 0,
                StandardOutput = output,
            });
        };
        var inventory = new CorujaCleanupInventory(
            ["com.facebook.katana"], [], [], [], [], [], []);

        var result = await CorujaCleanup.ApplyAsync(executor, inventory, "SM-TESTE", dir.FullName);

        Assert.True(result.Success, result.Output);
        var uninstall = Assert.Single(calls, c => c.StartsWith("android.uninstall|", StringComparison.Ordinal));
        Assert.Contains("pm uninstall -k --user 0 com.facebook.katana", uninstall);
        Assert.True(File.Exists(result.RegistryPath));
        var registry = File.ReadAllText(result.RegistryPath!);
        Assert.Contains("removido com.facebook.katana", registry);
        Assert.Contains("limpeza.ramAntesKb=1024000", result.Output);
        Assert.Contains("limpeza.processosDepois=120", result.Output);
    }

    [Fact]
    public void CompatPayload_TemContratoExatoDaCloudSemSerialNemSegredos()
    {
        var payload = CorujaCompat.BuildPayload(
            "samsung", "SM-A105FN", "Galaxy A10", 29, "3.4.2", "1.2.3", 3072,
            new Dictionary<string, string>
            {
                ["home"] = "ok",
                ["dialer"] = "ok",
                ["sms"] = "ok",
                ["quiosque"] = "ok",
                ["limpeza"] = "nao_aplicavel",
            },
            new Dictionary<string, CorujaProofAnswer>
            {
                ["ligar_favorito"] = new(CorujaProofOutcome.NaoFuncionou, "chamada_nao_saiu"),
                ["receber_chamada"] = new(CorujaProofOutcome.Funcionou, null),
                ["ver_foto"] = new(CorujaProofOutcome.NaoTestei, null),
                ["pedir_ajuda"] = new(CorujaProofOutcome.Funcionou, "motivo_inventado"),
            });
        var json = JsonSerializer.Serialize(payload);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("coruja", root.GetProperty("produto").GetString());
        Assert.Equal("samsung", root.GetProperty("fabricante").GetString());
        Assert.Equal("SM-A105FN", root.GetProperty("modelo").GetString());
        Assert.Equal(29, root.GetProperty("sdk").GetInt32());
        Assert.Equal("3.4.2", root.GetProperty("versaoApp").GetString());
        Assert.Equal("1.2.3", root.GetProperty("versaoDiag").GetString());
        Assert.Equal("nao_funcionou", root.GetProperty("confirmacao").GetProperty("ligar_favorito").GetProperty("resultado").GetString());
        Assert.Equal("chamada_nao_saiu", root.GetProperty("confirmacao").GetProperty("ligar_favorito").GetProperty("motivo").GetString());
        Assert.False(root.GetProperty("confirmacao").GetProperty("pedir_ajuda").TryGetProperty("motivo", out _));
        Assert.Equal(["dialer", "home", "limpeza", "quiosque", "sms"],
            root.GetProperty("verificacoes").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["ligar_favorito", "pedir_ajuda", "receber_chamada", "ver_foto"],
            root.GetProperty("confirmacao").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("serial", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("imei", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("install", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParsersDasPreVerificacoes_LeemSaidasReais()
    {
        Assert.Equal(28, CorujaInstallPrechecks.ParseSdk("28\n"));
        Assert.Null(CorujaInstallPrechecks.ParseSdk(""));
        Assert.Equal(0, CorujaInstallPrechecks.ParseAccountsCount("Accounts: 0\n"));
        Assert.Equal(2, CorujaInstallPrechecks.ParseAccountsCount("  Accounts: 2\n"));
        // Saída real de um Samsung Galaxy A10 (SM-A105FN, capturada 2026-12-19):
        // sem linha «Accounts:» nenhuma — nos Samsung o dumpsys não mostra as
        // contas vivas, só histórico e serviços. Null = «não sei», nunca zero.
        Assert.Null(CorujaInstallPrechecks.ParseAccountsCount(
            "User UserInfo{0:Proprietário:c13}:\n" +
            "  \n" +
            "  AccountId, Action_Type, timestamp, UID, TableName, Key\n" +
            "  Accounts History\n" +
            "  \n" +
            "  Active Sessions: 0\n" +
            "  \n" +
            "  RegisteredServicesCache: 8 services\n" +
            "    ServiceInfo: AuthenticatorDescription {type=com.google}, ComponentInfo{com.google.android.gms/...}, uid 10095\n"));
        Assert.Equal("com.exemplo.owner", CorujaInstallPrechecks.ParseDeviceOwnerPackage(
            "Current Device Policy Manager state:\n  Device Owner:\n    admin=ComponentInfo{com.exemplo.owner/com.exemplo.owner.Admin}\n"));
        Assert.Null(CorujaInstallPrechecks.ParseDeviceOwnerPackage("no owner"));
    }

    [Fact]
    public async Task Papel_SemServicoRoleAntesDoAndroid10_ENaoAplicavelENuncaFalha()
    {
        // API 28 (Android 9): o RoleManager só existe a partir do Android 10.
        // A Coruja device owner põe-se a si mesma como início — o papel não é
        // uma falha da instalação, é genuinamente não aplicável.
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
            Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = 20,
                // A forma real do adb em API 28: stdout vazio, o erro vai em stderr.
                StandardOutput = "",
                StandardError = command.Id == "android.role.add-holder"
                    ? "cmd: Can't find service: role\n"
                    : "",
            });
        using var doc = JsonDocument.Parse("{\"role\":\"DIALER\",\"package\":\"pt.oficinaos.coruja\"}");
        var values = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var context = new RecipeActionContext
        {
            ExecuteCommand = (cmd, timeout, ct) => executor(cmd, timeout, ct),
        };

        var result = await CorujaRecipeActions.EnsureRoleAsync("SERIALTESTE1", values, context, CancellationToken.None);

        Assert.True(result.ExitOk, result.Output);
        Assert.Contains("nao_aplicavel", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Owner_QuandoDPegar_DesinstalaOApkAntesDeFalhar()
    {
        // O dpm falha (contas no aparelho, outro owner, erro de plataforma) e
        // o device-policy não mostra o componente: o APK não pode ficar no
        // telemóvel — uma Coruja sem owner é inútil e confunde a tentativa
        // seguinte. A limpeza é sem -k: nada de restos.
        var calls = new List<string>();
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
        {
            calls.Add(command.Id + "|" + string.Join(' ', command.Arguments));
            var output = command.Id switch
            {
                // A forma real do erro com contas presentes (AOSP 11).
                "android.set-device-owner" => "java.lang.IllegalStateException: Not allowed to set the device owner because there are already some accounts on the device\n",
                "android.dumpsys.device-policy" => "Current Device Policy Manager state:\n  Device Owner Type: -1\n",
                "android.uninstall" => "Success\n",
                _ => "",
            };
            return Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = command.Id == "android.set-device-owner" ? 255 : 0,
                StandardOutput = output,
            });
        };
        using var doc = JsonDocument.Parse(
            "{\"component\":\"pt.oficinaos.coruja/org.abueloos.os.AbueloDeviceAdminReceiver\"}");
        var values = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var context = new RecipeActionContext
        {
            ExecuteCommand = (cmd, timeout, ct) => executor(cmd, timeout, ct),
        };

        var result = await CorujaRecipeActions.SetDeviceOwnerAsync(
            "SERIALTESTE1", values, context, CancellationToken.None);

        Assert.False(result.ExitOk);
        Assert.Contains("apk desinstalado", result.Output, StringComparison.Ordinal);
        var uninstall = Assert.Single(calls, c => c.StartsWith("android.uninstall|", StringComparison.Ordinal));
        Assert.Contains("pm uninstall --user 0 pt.oficinaos.coruja", uninstall);
        Assert.DoesNotContain("-k", uninstall);
    }

    [Fact]
    public async Task Owner_QuandoPega_NaoDesinstalaNada()
    {
        var calls = new List<string>();
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
        {
            calls.Add(command.Id);
            var output = command.Id switch
            {
                "android.set-device-owner" => "Success: device owner set\n",
                "android.dumpsys.device-policy" =>
                    "Current Device Policy Manager state:\n  Device Owner:\n" +
                    "    admin=ComponentInfo{pt.oficinaos.coruja/org.abueloos.os.AbueloDeviceAdminReceiver}\n",
                _ => "",
            };
            return Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = 0,
                StandardOutput = output,
            });
        };
        using var doc = JsonDocument.Parse(
            "{\"component\":\"pt.oficinaos.coruja/org.abueloos.os.AbueloDeviceAdminReceiver\"}");
        var values = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var context = new RecipeActionContext
        {
            ExecuteCommand = (cmd, timeout, ct) => executor(cmd, timeout, ct),
        };

        var result = await CorujaRecipeActions.SetDeviceOwnerAsync(
            "SERIALTESTE1", values, context, CancellationToken.None);

        Assert.True(result.ExitOk, result.Output);
        Assert.DoesNotContain(calls, c => c == "android.uninstall");
    }

    [Fact]
    public async Task Papel_ComServico_ExigeVerificacaoReal()
    {
        // Com o serviço presente, um papel que nunca aparece no dumpsys falha —
        // é o comportamento que não deixa entregar um telemóvel sem DIALER.
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
            Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = 0,
                StandardOutput = "",
            });
        using var doc = JsonDocument.Parse("{\"role\":\"DIALER\",\"package\":\"pt.oficinaos.coruja\"}");
        var values = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var context = new RecipeActionContext
        {
            ExecuteCommand = (cmd, timeout, ct) => executor(cmd, timeout, ct),
        };

        var result = await CorujaRecipeActions.EnsureRoleAsync("SERIALTESTE1", values, context, CancellationToken.None);

        Assert.False(result.ExitOk);
        Assert.Contains("papel não verificado", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InputSensivel_NaoVaiParaOJournalDoRun()
    {
        using var dir = new TempDir();
        var adb = Path.Combine(dir.FullName, "adb.exe");
        File.WriteAllText(adb, "fake");
        var exec = new DeviceExec(adb, null, (_, _, _, _, _) =>
            new ToolProcessResult("qualcomm", "", 0, false, false, true));
        var journalFile = Path.Combine(dir.FullName, "runs.jsonl");
        var journal = new RecipeRunJournal(journalFile);
        var engine = new RecipeEngine(exec, journal: journal, probe: new AlwaysPresentProbe());
        var recipe = RecipeLoader.Load(SensitiveManifest);
        const string segredo = "segredo-super-importante";

        var result = await engine.RunAsync(recipe, new RecipeRunRequest
        {
            TargetSerial = "SERIALTESTE1",
            Model = "PixelTeste",
            Platform = RecipePlatform.Android,
            Inputs = new Dictionary<string, object?> { ["nuvem_key"] = segredo },
        }, new AlwaysConfirm());

        Assert.True(result.Success, result.Error);
        var journalText = File.ReadAllText(journalFile);
        Assert.DoesNotContain(segredo, journalText);
        Assert.Contains("[redacted]", journalText);
    }

    [Fact]
    public void ExperimenteAgora_SemRespostas_NaoAvanca()
    {
        var vazio = new Dictionary<string, CorujaProofAnswer?>(StringComparer.Ordinal);
        Assert.False(CorujaCompat.ProvasCompletas(vazio));

        // Responder a três das quatro provas também não chega.
        var parcial = CorujaCompat.ProofIds.Skip(1)
            .ToDictionary(id => id, _ => (CorujaProofAnswer?)new CorujaProofAnswer(CorujaProofOutcome.Funcionou, null), StringComparer.Ordinal);
        Assert.False(CorujaCompat.ProvasCompletas(parcial));
    }

    [Fact]
    public void ExperimenteAgora_TodasRespondidas_MesmoQueNaoTestei_Avanca()
    {
        var completo = CorujaCompat.ProofIds
            .ToDictionary(id => id, _ => (CorujaProofAnswer?)new CorujaProofAnswer(CorujaProofOutcome.NaoTestei, null), StringComparer.Ordinal);
        Assert.True(CorujaCompat.ProvasCompletas(completo));

        completo["ligar_favorito"] = new CorujaProofAnswer(CorujaProofOutcome.NaoFuncionou, "chamada_nao_saiu");
        completo["ver_foto"] = new CorujaProofAnswer(CorujaProofOutcome.Funcionou, null);
        Assert.True(CorujaCompat.ProvasCompletas(completo));
    }

    [Fact]
    public void ExperimenteAgora_NaoFuncionouSemMotivoEscolhido_NaoAvanca()
    {
        var completo = CorujaCompat.ProofIds
            .ToDictionary(id => id, _ => (CorujaProofAnswer?)new CorujaProofAnswer(CorujaProofOutcome.Funcionou, null), StringComparer.Ordinal);
        completo["receber_chamada"] = new CorujaProofAnswer(CorujaProofOutcome.NaoFuncionou, null);
        Assert.False(CorujaCompat.ProvasCompletas(completo));

        // Um motivo fora da lista fixa também não serve — tem de ser escolhido da lista.
        completo["receber_chamada"] = new CorujaProofAnswer(CorujaProofOutcome.NaoFuncionou, "motivo_inventado");
        Assert.False(CorujaCompat.ProvasCompletas(completo));

        completo["receber_chamada"] = new CorujaProofAnswer(CorujaProofOutcome.NaoFuncionou, "nao_tocou");
        Assert.True(CorujaCompat.ProvasCompletas(completo));
    }

    [Fact]
    public void VersaoInstalada_VersionNameRealGanhaAoCatalogo()
    {
        var artifacts = new[] { new RecipeArtifactEntry("coruja-apk", "https://x", "1.0.0", "a", "b") };
        var dump = "versionCode=42 minSdk=28\n    versionName=3.4.2 targetSdk=34\n";

        var resolution = CorujaCompletionBuilder.ResolveInstalledVersion(
            CorujaCompletionBuilder.ParseVersionName(dump), artifacts);

        Assert.Equal("3.4.2", resolution.VersionToReport);
        Assert.False(resolution.UsedCatalogFallback);
        Assert.Equal("1.0.0", resolution.CatalogVersion);
    }

    [Fact]
    public void VersaoInstalada_SemLeituraOuFormatoEstranho_CaiParaOCatalogo()
    {
        var artifacts = new[] { new RecipeArtifactEntry("coruja-apk", "https://x", "1.0.0", "a", "b") };

        Assert.Null(CorujaCompletionBuilder.ParseVersionName(""));
        Assert.Null(CorujaCompletionBuilder.ParseVersionName("sem linha de versão"));

        // A Cloud exige x.y.z — um versionName fora desse formato não pode ir no complete.
        var estranho = CorujaCompletionBuilder.ResolveInstalledVersion("3.4-beta", artifacts);
        Assert.True(estranho.UsedCatalogFallback);
        Assert.Equal("1.0.0", estranho.VersionToReport);

        var ilegivel = CorujaCompletionBuilder.ResolveInstalledVersion(null, artifacts);
        Assert.True(ilegivel.UsedCatalogFallback);
        Assert.Equal("1.0.0", ilegivel.VersionToReport);
    }

    [Fact]
    public async Task Limpeza_InventarioVazio_EmiteMedicoesParaAsCapturas()
    {
        // Num aparelho já limpo (ou emulador sem bloatware) não há nada para
        // remover — mas as medições antes/depois fazem parte do contrato do
        // passo e as capturas da receita contam com elas.
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
        {
            var output = command.Id switch
            {
                "android.list-packages" => "package:android\n",
                "android.read-meminfo" => "MemAvailable:       1024000 kB\n",
                "android.df-data" => "Filesystem 1K-blocks Used Available Use% Mounted on\n/dev/block/dm-4 10000000 5000000 5000000 50% /data\n",
                "android.count-processes" => "120\n",
                _ => "",
            };
            return Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = 0,
                StandardOutput = output,
            });
        };
        using var doc = JsonDocument.Parse("{\"ownerCreated\":\"false\",\"model\":\"SM-TESTE\"}");
        var values = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var context = new RecipeActionContext
        {
            ExecuteCommand = (cmd, timeout, ct) => executor(cmd, timeout, ct),
        };

        var result = await CorujaRecipeActions.ApplyCleanupAsync("SERIALTESTE1", values, context, CancellationToken.None);

        Assert.True(result.ExitOk, result.Output);
        Assert.Contains("limpeza.ramAntesKb=1024000", result.Output, StringComparison.Ordinal);
        Assert.Contains("limpeza.espacoDepoisKb=5000000", result.Output, StringComparison.Ordinal);
        Assert.Contains("limpeza.processosAntes=120", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Limpeza_SemServicoRoleNoAndroid9_VerificaOwnerEmVezDeParar()
    {
        // Sem o serviço role (API 28) a verificação de HOME/DIALER degrada para
        // a prova de que a Coruja continua device owner — antes disto a limpeza
        // parava ao fim de um pacote em qualquer telemóvel Android 9 com bloatware.
        using var dir = new TempDir();
        CorujaCleanup.CommandExecutor executor = (command, _, _) =>
        {
            var output = command.Id switch
            {
                "android.uninstall" or "android.disable-user" => "Success",
                "android.dumpsys.device-policy" => "Device Owner: admin=ComponentInfo{pt.oficinaos.coruja/.receiver}\n",
                "android.read-meminfo" => "MemAvailable:       1024000 kB\n",
                "android.df-data" => "Filesystem 1K-blocks Used Available Use% Mounted on\n/dev/block/dm-4 10000000 5000000 5000000 50% /data\n",
                "android.count-processes" => "120\n",
                "android.dumpsys.package" => "android.permission.SEND_SMS: granted=true",
                _ => "",
            };
            return Task.FromResult(new DeviceExecResult
            {
                Started = true,
                Completed = true,
                ExitCode = command.Id == "android.dumpsys.role" ? 20 : 0,
                StandardOutput = output,
                StandardError = command.Id == "android.dumpsys.role" ? "cmd: Can't find service: role\n" : "",
            });
        };
        var inventory = new CorujaCleanupInventory(
            ["com.facebook.katana", "com.twitter.android"], [], [], [], [], [], []);

        var result = await CorujaCleanup.ApplyAsync(executor, inventory, "SM-TESTE", dir.FullName);

        Assert.True(result.Success, result.Output);
        Assert.Contains("removido com.facebook.katana", result.Output, StringComparison.Ordinal);
        Assert.Contains("removido com.twitter.android", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("papeis-perdidos", result.Output, StringComparison.Ordinal);
    }

    private static CorujaCleanup.CommandExecutor FakeCleanupExecutor() => (command, _, _) =>
    {
        var line = string.Join(' ', command.Arguments);
        var output = command.Id switch
        {
            "android.list-packages" when line.Contains(" -s ", StringComparison.Ordinal) =>
                "package:com.facebook.katana\npackage:com.microsoft.office.word\npackage:android\n",
            "android.list-packages" when line.Contains(" -3 ", StringComparison.Ordinal) =>
                "package:com.instagram.android\n",
            "android.list-packages" =>
                "package:com.facebook.katana\npackage:com.microsoft.office.word\npackage:com.instagram.android\npackage:android\n",
            "android.dumpsys.webviewupdate" => "Current WebView package: com.google.android.webview\n",
            "android.settings.get" when line.Contains("tts_default_synth", StringComparison.Ordinal) =>
                "com.microsoft.office.word\n",
            "android.settings.get" => "com.google.android.inputmethod.latin/.LatinIME\n",
            "android.resolve-image-capture" => "com.android.camera2/.CameraActivity\n",
            "android.query-launcher-activities" => "com.facebook.katana/.LoginActivity\n",
            _ => "",
        };
        return Task.FromResult(new DeviceExecResult
        {
            Started = true,
            Completed = true,
            ExitCode = 0,
            StandardOutput = output,
        });
    };

    private const string RoleDump = """
      name=android.app.role.HOME
        holders=pt.oficinaos.coruja
      name=android.app.role.DIALER
        holders=pt.oficinaos.coruja
    """;

    private const string SensitiveManifest = """
    {
      "schemaVersion": 1,
      "id": "test.sensitive",
      "version": "1.0.0",
      "product": null,
      "platforms": ["android"],
      "profiles": [],
      "inputs": [
        { "id": "nuvem_key", "type": "text", "required": true, "sensitive": true }
      ],
      "prechecks": [],
      "steps": [
        {
          "action": "android.getprop",
          "params": { "property": "ro.product.manufacturer" },
          "label": "maint.act.saver",
          "onFail": "stop",
          "timeoutMs": 8000
        }
      ],
      "confirmations": [],
      "title": "maint.title",
      "summary": "maint.desc",
      "estimatedSeconds": 30
    }
    """;

    private sealed class AlwaysPresentProbe : IRecipeDeviceProbe
    {
        public Task<string?> GetPresentTargetAsync(string expectedTarget, CancellationToken ct = default) =>
            Task.FromResult<string?>(expectedTarget);
    }

    private sealed class AlwaysConfirm : IRecipeConfirmer
    {
        public Task<bool> ConfirmAsync(RecipeConfirmationRequest request, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    private sealed class TempDir : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("oficinadiag-coruja-");
        public string FullName => _dir.FullName;
        public void Dispose()
        {
            try { _dir.Delete(true); } catch { }
        }
    }
}
