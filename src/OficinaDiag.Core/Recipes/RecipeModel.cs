using System.Text.Json;

namespace OficinaDiag.Recipes;

/// <summary>Plataforma a que uma receita se aplica.</summary>
public enum RecipePlatform
{
    Android,
    Ios,
}

/// <summary>Tipo fechado de entrada pedida ao utilizador antes da execução.</summary>
public enum RecipeInputType
{
    Text,
    Choice,
    File,
    Number,
}

/// <summary>Entrada tipada do manifesto. Em `choice` múltipla o valor é uma lista de strings.</summary>
public sealed record RecipeInput(
    string Id,
    RecipeInputType Type,
    bool Required,
    bool Multiple,
    IReadOnlyList<string> Choices,
    string? LabelKey,
    string? DefaultValue,
    double? Min,
    double? Max);

/// <summary>Como tratar uma falha de passo: parar, repetir N vezes ou registar aviso e seguir.</summary>
public sealed record RecipeOnFail(RecipeOnFailKind Kind, int Retries = 0)
{
    public static RecipeOnFail Stop { get; } = new(RecipeOnFailKind.Stop);
    public static RecipeOnFail Warn { get; } = new(RecipeOnFailKind.Warn);
    public static RecipeOnFail Retry(int retries) => new(RecipeOnFailKind.Retry, retries);
}

public enum RecipeOnFailKind
{
    Stop,
    Retry,
    Warn,
}

/// <summary>Expectativa simples sobre o stdout da ação de verificação.</summary>
public sealed record RecipeExpectation(
    RecipeExpectationKind Kind,
    string? Value = null,
    double? Number = null);

public enum RecipeExpectationKind
{
    Equals,
    Contains,
    NumberEquals,
    NumberAtLeast,
    NumberAtMost,
}

/// <summary>Verificação de leitura associada a um passo.</summary>
public sealed record RecipeVerify(
    string Action,
    IReadOnlyDictionary<string, JsonElement> Params,
    RecipeExpectation Expect);

/// <summary>Ação de desfazer declarada no manifesto, com os mesmos templates dos passos.</summary>
public sealed record RecipeUndo(
    string Action,
    IReadOnlyDictionary<string, JsonElement> Params);

/// <summary>Condição simples sobre uma entrada ou captura já lida do aparelho.</summary>
public sealed record RecipeCondition(
    string Source,
    string Name,
    string EqualsValue)
{
    public bool IsInput => Source == "input";
    public bool IsCapture => Source == "capture";
}

/// <summary>
/// Passo declarativo. Nunca contém shell: `Action` é um id do catálogo e
/// `Params` são validados pela fábrica tipada desse id.
/// </summary>
public sealed record RecipeStep(
    string Action,
    IReadOnlyDictionary<string, JsonElement> Params,
    string LabelKey,
    string? ExplainKey,
    RecipeVerify? Verify,
    RecipeOnFail OnFail,
    int TimeoutMs,
    string? ConfirmKey,
    RecipeUndo? Undo,
    RecipeCondition? When,
    string? ForeachInput,
    IReadOnlyDictionary<string, int> Captures,
    IReadOnlyList<string> RequiresCaptures);

/// <summary>Passo de pré-verificação — sempre de leitura, validado no carregamento.</summary>
public sealed record RecipePrecheck(
    string Action,
    IReadOnlyDictionary<string, JsonElement> Params,
    string LabelKey,
    RecipeExpectation? Expect,
    bool Blocking);

/// <summary>Instrução manual de reversão quando a receita não consegue desfazer sozinha.</summary>
public sealed record RecipeRevert(string? ManualTextKey)
{
    public static RecipeRevert Automatic { get; } = new((string?)null);
}

/// <summary>Manifesto declarativo de uma receita, já validado contra o catálogo de ações.</summary>
public sealed record Recipe(
    int SchemaVersion,
    string Id,
    string Version,
    string? Product,
    IReadOnlyList<RecipePlatform> Platforms,
    int? MinSdk,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<RecipeInput> Inputs,
    IReadOnlyList<RecipePrecheck> Prechecks,
    IReadOnlyList<RecipeStep> Steps,
    IReadOnlyList<string> Confirmations,
    int? PointOfNoReturn,
    RecipeRevert Revert,
    string TitleKey,
    string SummaryKey,
    int EstimatedSeconds)
{
    public bool IsPaid => Product is not null;
}

/// <summary>Erro de validação de manifesto — a receita nunca carrega parcialmente.</summary>
public sealed class RecipeValidationException : Exception
{
    public RecipeValidationException(string message) : base(message) { }
}
