using System.Globalization;
using System.Text.Json;
using OficinaDiag.Security;

namespace OficinaDiag.Cloud;

/// <summary>
/// Resultado de uma tentativa de envio da fila durável: distingue entrega
/// confirmada, falha transitória (rede/timeout/5xx — pára e volta a tentar) e
/// recusa definitiva (4xx — quarentena para não travar os envios válidos).
/// </summary>
public enum OutboxDeliveryStatus
{
    Sent,
    RetryLater,
    PermanentFailure,
}

/// <summary>
/// Fila durável dos envios à loja. Sem rede no momento, o relatório não se
/// perde: fica em disco com o corpo <em>já construído</em> e a chave de
/// idempotência que ia no pedido, e sai quando a ligação voltar.
///
/// Guardar o corpo e não o <c>DeviceReport</c> é o que permite fechar a app
/// sem perder o que o técnico preencheu no diálogo (nome, telefone, email).
/// </summary>
public sealed class CloudOutbox
{
    /// <summary>Um envio à espera. O corpo é o JSON do /intake, tal como sairia.</summary>
    public sealed record Envio(
        string ShopCode, string Corpo, string Chave, DateTimeOffset CriadoEm, int Tentativas,
        string? CloudDestino = null);

    public delegate Task<(bool ok, string mensagem)> Enviador(
        string shopCode, string corpo, string chave, CancellationToken ct);

    public delegate Task<OutboxDeliveryStatus> EnviadorDetalhado(
        string shopCode, string corpo, string chave, CancellationToken ct);

    /// <summary>Depois disto o envio já não interessa — e são dados de cliente.</summary>
    public const int IdadeMaximaDias = 30;

    /// <summary>Teto da fila: uma loja sem rede uma semana não enche o disco.</summary>
    public const int Maximo = 50;

    private readonly string _dir;
    private readonly EnviadorDetalhado _enviar;
    private readonly Func<DateTimeOffset> _agora;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CloudOutbox(string dir, Enviador enviar, Func<DateTimeOffset>? agora = null)
        : this(dir, Adaptar(enviar), agora) { }

    public CloudOutbox(string dir, EnviadorDetalhado enviar, Func<DateTimeOffset>? agora = null)
    {
        _dir = dir;
        _enviar = enviar;
        _agora = agora ?? (() => DateTimeOffset.UtcNow);
        MigrarExistentes();
    }

    private static EnviadorDetalhado Adaptar(Enviador enviar) =>
        async (shopCode, corpo, chave, ct) =>
        {
            var (ok, _) = await enviar(shopCode, corpo, chave, ct);
            return ok ? OutboxDeliveryStatus.Sent : OutboxDeliveryStatus.RetryLater;
        };

    /// <summary>Pasta por omissão: ao lado do config, na AppData do utilizador.</summary>
    public static string PastaPorDefeito => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "OficinaDiag", "outbox");

    public string Pasta => _dir;

    public int Pendentes => Listar().Count;

    /// <summary>
    /// Grava um envio falhado. Escrita atómica (tmp + move): um corte de
    /// corrente a meio não deixa um JSON pela metade na fila.
    /// </summary>
    public async Task GuardarAsync(string shopCode, string corpo, string chave, CancellationToken ct = default,
        string? cloudDestino = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await ProcurarSemBloqueioAsync(shopCode, corpo, cloudDestino, ct) is not null) return;
            Directory.CreateDirectory(_dir);
            var agora = _agora();
            var nome = agora.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N")[..8] + ".json";
            var envio = new Envio(shopCode, corpo, chave, agora, 0, cloudDestino);
            var destino = Path.Combine(_dir, nome);
            var tmp = destino + ".tmp";
            await File.WriteAllTextAsync(tmp, SerializeProtected(envio), ct);
            File.Move(tmp, destino, true);
            Podar();
        }
        finally { _gate.Release(); }
    }

    public async Task<Envio?> ProcurarAsync(string shopCode, string corpo, string? cloudDestino,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await ProcurarSemBloqueioAsync(shopCode, corpo, cloudDestino, ct); }
        finally { _gate.Release(); }
    }

    private async Task<Envio?> ProcurarSemBloqueioAsync(string shopCode, string corpo,
        string? cloudDestino, CancellationToken ct)
    {
        foreach (var ficheiro in Listar())
        {
            Envio? envio;
            try { envio = DeserializeProtected(await File.ReadAllTextAsync(ficheiro, ct)); }
            catch (Exception) when (!ct.IsCancellationRequested) { continue; }
            if (envio is not null
                && _agora() - envio.CriadoEm <= TimeSpan.FromDays(IdadeMaximaDias)
                && string.Equals(envio.ShopCode.Trim(), shopCode.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(envio.CloudDestino, cloudDestino, StringComparison.Ordinal)
                && string.Equals(envio.Corpo, corpo, StringComparison.Ordinal))
                return envio;
        }
        return null;
    }

    /// <summary>
    /// Tenta enviar o que está em fila, do mais antigo para o mais recente, e
    /// devolve quantos saíram. Pára no primeiro falhanço transitório (rede em
    /// baixo), mas envia recusas definitivas (4xx) para quarentena para não
    /// travarem o resto da fila.
    /// </summary>
    public Task<int> DrenarAsync(CancellationToken ct = default, string? cloudDestino = null,
        Enviador? enviar = null) =>
        DrenarInternoAsync(ct, cloudDestino, enviar is null ? _enviar : Adaptar(enviar));

    public Task<int> DrenarAsync(EnviadorDetalhado enviar, CancellationToken ct = default,
        string? cloudDestino = null) =>
        DrenarInternoAsync(ct, cloudDestino, enviar);

    private async Task<int> DrenarInternoAsync(CancellationToken ct, string? cloudDestino,
        EnviadorDetalhado enviar)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var enviados = 0;
            foreach (var ficheiro in Listar())
            {
                Envio? envio;
                try { envio = DeserializeProtected(await File.ReadAllTextAsync(ficheiro, ct)); }
                catch (Exception) when (!ct.IsCancellationRequested) { envio = null; }

                // Um ficheiro estragado não pode travar os outros: sai da fila
                // para uma pasta de erro (fica para diagnóstico, não se apaga).
                if (envio is null) { Quarentena(ficheiro); continue; }

                if (_agora() - envio.CriadoEm > TimeSpan.FromDays(IdadeMaximaDias))
                {
                    Apagar(ficheiro);
                    continue;
                }

                // Uma alteração de configuração não pode entregar dados de clientes
                // à Cloud nova. Os itens antigos sem origem mantêm o comportamento anterior.
                if (envio.CloudDestino is not null &&
                    !string.Equals(envio.CloudDestino, cloudDestino, StringComparison.Ordinal))
                    continue;

                OutboxDeliveryStatus status;
                try { status = await enviar(envio.ShopCode, envio.Corpo, envio.Chave, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { status = OutboxDeliveryStatus.RetryLater; }

                if (status == OutboxDeliveryStatus.Sent) { Apagar(ficheiro); enviados++; continue; }

                // Recusa definitiva (ex. 400/402/404): repetir não muda o desfecho —
                // sai para quarentena para não bloquear os envios válidos atrás dele.
                if (status == OutboxDeliveryStatus.PermanentFailure)
                {
                    Quarentena(ficheiro);
                    continue;
                }

                var tmp = ficheiro + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(tmp,
                        SerializeProtected(envio with { Tentativas = envio.Tentativas + 1 }), ct);
                    File.Move(tmp, ficheiro, true);
                }
                catch
                {
                    Apagar(tmp);
                    /* sem escrita, fica como estava — não é motivo para perder o resto */
                }
                break;
            }
            return enviados;
        }
        finally { _gate.Release(); }
    }

    private static string SerializeProtected(Envio envio) =>
        LocalProtectedText.Protect(JsonSerializer.Serialize(envio));

    private static Envio? DeserializeProtected(string stored)
    {
        var plaintext = LocalProtectedText.Unprotect(stored);
        return plaintext is null ? null : JsonSerializer.Deserialize<Envio>(plaintext);
    }

    /// <summary>
    /// Converte filas antigas em claro para DPAPI. Inclui a quarentena: um
    /// JSON corrompido continua a conter PII mesmo quando já não consegue
    /// ser enviado. Valores inválidos ficam protegidos na mesma — a validação
    /// acontece na leitura, não na migração.
    /// </summary>
    private void MigrarExistentes()
    {
        if (!Directory.Exists(_dir)) return;
        var candidatos = new List<string>();
        // Cada enumeração é independente: uma quarentena com ACL estragada ou
        // bloqueada pelo antivírus não pode impedir a migração/uso da fila
        // principal (nem o construtor do outbox). A migração é best-effort.
        try { candidatos.AddRange(Directory.GetFiles(_dir, "*.json")); }
        catch { /* sem acesso à raiz — a fila continua utilizável */ }
        var erro = Path.Combine(_dir, "erro");
        try
        {
            if (Directory.Exists(erro)) candidatos.AddRange(Directory.GetFiles(erro, "*.json"));
        }
        catch { /* quarentena ilegível — não bloqueia os envios válidos */ }
        if (!OperatingSystem.IsWindows()) return;
        foreach (var ficheiro in candidatos)
        {
            try
            {
                var raw = File.ReadAllText(ficheiro);
                if (LocalProtectedText.IsProtected(raw)) continue;
                var tmp = ficheiro + ".tmp";
                File.WriteAllText(tmp, LocalProtectedText.Protect(raw));
                File.Move(tmp, ficheiro, true);
            }
            catch { /* migração best-effort — a escrita seguinte tenta de novo */ }
        }
    }

    private List<string> Listar() => Directory.Exists(_dir)
        ? Directory.GetFiles(_dir, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList()
        : [];

    /// <summary>Corta os mais antigos quando a fila passa do teto.</summary>
    private void Podar()
    {
        var ficheiros = Listar();
        for (var i = 0; i < ficheiros.Count - Maximo; i++) Apagar(ficheiros[i]);
    }

    private void Quarentena(string ficheiro)
    {
        try
        {
            var erro = Path.Combine(_dir, "erro");
            Directory.CreateDirectory(erro);
            File.Move(ficheiro, Path.Combine(erro, Path.GetFileName(ficheiro)), true);
            // A pasta de erro é para diagnóstico, não um arquivo: sem teto,
            // ficheiros corrompidos repetidos enchiam o disco ao longo de anos.
            var velhos = Directory.GetFiles(erro, "*.json")
                .OrderByDescending(File.GetLastWriteTimeUtc).Skip(10);
            foreach (var v in velhos) Apagar(v);
            // RGPD: mesmo dentro do teto, PII de clientes não fica em disco para
            // sempre — expira com a mesma idade máxima da fila principal.
            // A idade vem do nome (timestamp de criação do envio): a migração
            // DPAPI reescreve os ficheiros e refrescaria o LastWriteTime,
            // fazendo tudo parecer novo; sem timestamp no nome, cai para o
            // LastWriteTime — melhor que nada para ficheiros postos à mão.
            foreach (var f in Directory.GetFiles(erro, "*.json"))
            {
                var nome = Path.GetFileName(f);
                var criado = nome.Length >= 17
                    && DateTimeOffset.TryParseExact(nome[..17], "yyyyMMddHHmmssfff",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var doNome)
                    ? doNome
                    : new DateTimeOffset(File.GetLastWriteTimeUtc(f), TimeSpan.Zero);
                if (_agora() - criado > TimeSpan.FromDays(IdadeMaximaDias))
                    Apagar(f);
            }
        }
        catch { Apagar(ficheiro); }
    }

    private static void Apagar(string ficheiro)
    {
        try { File.Delete(ficheiro); } catch { /* já não está lá */ }
    }
}
