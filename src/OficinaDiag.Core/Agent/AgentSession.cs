using System.Text.Json.Nodes;
using OficinaDiag.Security;

namespace OficinaDiag.Agent;

public sealed record AgentCall(string Id, string Name, JsonObject Args);

/// <summary>Resposta do servidor a uma volta. <see cref="ErrorCode"/> só vem quando falhou.</summary>
public sealed record AgentTurn(
    bool Ok, string Text, IReadOnlyList<AgentCall> Calls, string? Job, string? ErrorCode = null);

/// <remarks><c>Hushed</c>: chegou alguém. Quem chama apaga a conversa do ecrã e não diz porquê.</remarks>
public enum AgentEnd { WaitingForPerson, Finished, ServerFailed, TooLong, Hushed }

/// <summary>
/// O ciclo do agente: a IA decide, o programa faz, a IA vê o resultado e
/// continua até acabar ou precisar da pessoa. A conversa vive só aqui; o
/// servidor recebe-a em cada volta, já sem identificadores.
/// </summary>
public sealed class AgentSession(
    AgentToolbox tools,
    Func<JsonArray, string?, CancellationToken, Task<AgentTurn>> think,
    IReadOnlyCollection<string?> sensitiveValues)
{
    internal const int MaxRounds = 60;
    private const int KeepRecent = 12;

    // Falhas de passagem do servidor: repetir não mexe no telemóvel.
    private static readonly HashSet<string> Transient = new(StringComparer.Ordinal)
    {
        "AI_BUSY", "AI_BAD_RESPONSE", "network",
        // Quando é o caminho até ao servidor a responder, o código dele perde-se.
        "http_502", "http_503", "http_504",
    };

    private readonly List<JsonObject> _messages = [];
    private string? _job;

    public event Action<string>? Said;
    public event Action<AgentCall>? Working;

    /// <summary>Uma ferramenta acabou: qual foi, se resultou e quanto demorou.</summary>
    public event Action<string, bool, TimeSpan>? Worked;

    /// <summary>A partir daqui encurtam-se as leituras antigas; a oferta aceita conversas mais curtas.</summary>
    public int MaxChars { get; init; } = 110_000;

    /// <summary>
    /// O servidor dá um prazo a cada conversa. Verdade para abrir outra senha e
    /// seguir com o que já se disse, em vez de pedir à pessoa que repita.
    /// </summary>
    public bool RenewsJob { get; init; }

    /// <summary>Quantas vezes a IA já respondeu nesta conversa.</summary>
    public int Rounds { get; private set; }

    /// <summary>Resultado declarado pela IA em «concluir»; null enquanto não acabou.</summary>
    public string? Outcome { get; private set; }

    /// <summary>Código da última falha do servidor.</summary>
    public string? LastError { get; private set; }

    /// <summary>O servidor falhou de passagem e vai-se tentar outra vez. Leva o código da falha.</summary>
    public event Action<string>? Retrying;

    // Uma falha de passagem dura mais do que uns segundos: visto a meio de uma instalação.
    internal const int MaxAttempts = 5;

    public Func<int, CancellationToken, Task> RetryDelay { get; init; } =
        (attempt, ct) => Task.Delay(TimeSpan.FromSeconds(3 * attempt), ct);

    /// <summary>Junta o que a pessoa disse e trabalha até acabar, falhar ou precisar dela.</summary>
    public async Task<AgentEnd> RunAsync(string personText, CancellationToken ct)
    {
        Outcome = null;
        Add("user", tools.KeepPrivate(personText));
        for (var round = 0; round < MaxRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            var turn = await ThinkAsync(firstRound: round == 0, ct);
            if (!turn.Ok)
            {
                LastError = turn.ErrorCode;
                return AgentEnd.ServerFailed;
            }
            Rounds++;
            _job = turn.Job ?? _job;
            // Antes de mostrar seja o que for: até o texto que vem com ela pode denunciar a pessoa.
            if (turn.Calls.Any(c => c.Name == AgentToolbox.HushTool) && tools.Names.Contains(AgentToolbox.HushTool))
                return AgentEnd.Hushed;
            AddAssistant(turn);
            if (turn.Text.Length > 0) Said?.Invoke(turn.Text);
            if (turn.Calls.Count == 0) return AgentEnd.WaitingForPerson;
            await RunCallsAsync(turn.Calls, ct);
            if (Outcome is not null) return AgentEnd.Finished;
        }
        return AgentEnd.TooLong;
    }

    private async Task<AgentTurn> ThinkAsync(bool firstRound, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var turn = await think(Snapshot(), _job, ct);
            // Esgotar as voltas a meio de um trabalho é um ciclo sem fim: só se renova com uma mensagem nova.
            if (RenewsJob && _job is not null
                && (turn.ErrorCode == "JOB_INVALID" || firstRound && turn.ErrorCode == "JOB_TOO_LONG"))
            {
                _job = null;
                continue;
            }
            if (turn.Ok || attempt == MaxAttempts || !Transient.Contains(turn.ErrorCode ?? "")) return turn;
            Retrying?.Invoke(turn.ErrorCode!);
            await RetryDelay(attempt, ct);
        }
    }

    private async Task RunCallsAsync(IReadOnlyList<AgentCall> calls, CancellationToken ct)
    {
        var answered = 0;
        try
        {
            foreach (var call in calls)
            {
                ct.ThrowIfCancellationRequested();
                AgentToolResult result;
                if (call.Name == "concluir")
                {
                    Outcome = (string?)call.Args["resultado"] ?? "parcial";
                    foreach (var key in new[] { "resumo", "falta" })
                        if (call.Args[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Trim().Length > 0)
                            Said?.Invoke(text.Trim());
                    result = new(true, "terminado");
                }
                else
                {
                    Working?.Invoke(call);
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    result = await tools.RunAsync(call.Name, call.Args, ct);
                    Worked?.Invoke(call.Name, result.Ok, started.Elapsed);
                }
                Add("tool", (result.Ok ? "" : "[falhou] ") + result.Text, call.Id);
                answered++;
            }
        }
        finally
        {
            // Uma ferramenta sem resposta estraga a conversa para o modelo:
            // depois de parar, a pessoa tem de poder continuar daqui.
            foreach (var call in calls.Skip(answered))
                Add("tool", "[falhou] interrompido pela pessoa; não se sabe se chegou a ser feito", call.Id);
        }
    }

    private void Add(string role, string text, string? callId = null)
    {
        var message = new JsonObject { ["role"] = role, ["text"] = Redactor.RedactText(text, sensitiveValues, tools.PublicValues) };
        if (callId is not null) message["callId"] = callId;
        _messages.Add(message);
    }

    private void AddAssistant(AgentTurn turn)
    {
        var message = new JsonObject { ["role"] = "assistant", ["text"] = turn.Text };
        if (turn.Calls.Count > 0)
            message["calls"] = new JsonArray(turn.Calls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["name"] = c.Name, ["args"] = c.Args.DeepClone(),
            }).ToArray());
        _messages.Add(message);
    }

    /// <summary>Numa conversa comprida encurtam-se as leituras antigas, nunca o pedido nem o que é recente.</summary>
    private JsonArray Snapshot()
    {
        var total = _messages.Sum(m => ((string?)m["text"])?.Length ?? 0);
        for (var i = 1; i < _messages.Count - KeepRecent && total > MaxChars; i++)
        {
            if ((string?)_messages[i]["role"] != "tool" || (string?)_messages[i]["text"] is not { Length: > 300 } text) continue;
            total -= text.Length - 300;
            _messages[i]["text"] = text[..280] + "\n(leitura antiga)";
        }
        return new JsonArray(_messages.Select(m => m.DeepClone()).ToArray());
    }
}
