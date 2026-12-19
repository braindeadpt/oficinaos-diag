using System.Globalization;
using System.Text.Json;

namespace OficinaDiag.Recipes;

/// <summary>
/// Loader fechado de manifestos JSON. Interpretar só acontece depois da
/// validação estrutural e das regras de segurança; qualquer violação recusa a
/// receita inteira com <see cref="RecipeValidationException"/>.
/// </summary>
public static class RecipeLoader
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>Carrega um manifesto local/embutido. Receitas pagas exigem o loader assinado do bloco 4.</summary>
    public static Recipe Load(string json, RecipeActionRegistry? registry = null)
    {
        registry ??= RecipeActionRegistry.Default;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw Bad("o manifesto tem de ser um objeto JSON");
        RejectUnknown(root, "manifesto",
            "schemaVersion", "id", "version", "product", "platforms", "minSdk", "profiles",
            "inputs", "prechecks", "steps", "confirmations", "pointOfNoReturn", "revert",
            "title", "summary", "estimatedSeconds");

        var schema = RequiredInt(root, "schemaVersion", "manifesto");
        if (schema != CurrentSchemaVersion)
            throw Bad($"schemaVersion {schema} não suportado — esperado {CurrentSchemaVersion}");

        var id = RequiredId(root, "id", "manifesto");
        var version = RequiredString(root, "version", "manifesto");
        if (version.Length > 64) throw Bad("version demasiado longa");
        string? product = null;
        if (root.TryGetProperty("product", out var productEl) && productEl.ValueKind != JsonValueKind.Null)
        {
            if (productEl.ValueKind != JsonValueKind.String) throw Bad("product tem de ser string ou null");
            product = RequireIdText(productEl.GetString()!, "product");
        }

        var platforms = RequiredArray(root, "platforms", "manifesto")
            .Select((el, i) => ParsePlatform(el, $"platforms[{i}]")).Distinct().ToList();
        if (platforms.Count == 0) throw Bad("platforms não pode ser vazio");
        int? minSdk = null;
        if (root.TryGetProperty("minSdk", out var minSdkEl) && minSdkEl.ValueKind != JsonValueKind.Null)
        {
            if (minSdkEl.ValueKind != JsonValueKind.Number || !minSdkEl.TryGetInt32(out var sdk) || sdk <= 0)
                throw Bad("minSdk tem de ser um inteiro positivo");
            minSdk = sdk;
        }

        var profiles = StringArray(root, "profiles", required: false);
        var inputs = ParseInputs(root, registry);
        var prechecks = ParsePrechecks(root, registry);
        var steps = ParseSteps(root, registry, inputs);
        var confirmations = StringArray(root, "confirmations", required: false);
        if (confirmations.Distinct(StringComparer.Ordinal).Count() != confirmations.Count)
            throw Bad("confirmations tem chaves repetidas");
        foreach (var key in confirmations) RequireL10n(key, "confirmations");

        int? pnr = null;
        if (root.TryGetProperty("pointOfNoReturn", out var pnrEl) && pnrEl.ValueKind != JsonValueKind.Null)
        {
            if (pnrEl.ValueKind != JsonValueKind.Number || !pnrEl.TryGetInt32(out var index) || index < 0)
                throw Bad("pointOfNoReturn tem de ser um índice inteiro ≥ 0");
            pnr = index;
        }

        var revert = ParseRevert(root);
        var title = RequiredString(root, "title", "manifesto");
        var summary = RequiredString(root, "summary", "manifesto");
        RequireL10n(title, "title");
        RequireL10n(summary, "summary");
        var estimated = RequiredInt(root, "estimatedSeconds", "manifesto");
        if (estimated <= 0) throw Bad("estimatedSeconds tem de ser positivo");

        ValidateCrossRules(steps, confirmations, pnr, registry);
        return new Recipe(
            schema, id, version, product, platforms, minSdk, profiles, inputs, prechecks,
            steps, confirmations, pnr, revert, title, summary, estimated);
    }

    private static void ValidateCrossRules(
        IReadOnlyList<RecipeStep> steps,
        IReadOnlyList<string> confirmations,
        int? pointOfNoReturn,
        RecipeActionRegistry registry)
    {
        if (steps.Count == 0) throw Bad("a receita precisa de pelo menos um passo");
        var firstDestructive = steps
            .Select((step, index) => (step, index))
            .Where(x => registry.Require(x.step.Action).Risk == Devices.Exec.DeviceRisk.Destrutivo)
            .Select(x => (int?)x.index)
            .FirstOrDefault();

        foreach (var (step, index) in steps.Select((s, i) => (s, i)))
        {
            if (step.ConfirmKey is not null && !confirmations.Contains(step.ConfirmKey, StringComparer.Ordinal))
                throw Bad($"steps[{index}]: confirmKey «{step.ConfirmKey}» não está em confirmations");
        }

        if (firstDestructive is not null)
        {
            if (pointOfNoReturn is null)
                throw Bad("um passo Destrutivo exige pointOfNoReturn");
            if (pointOfNoReturn >= steps.Count)
                throw Bad("pointOfNoReturn fora da lista de passos");
            if (firstDestructive < pointOfNoReturn)
                throw Bad("pointOfNoReturn tem de vir antes de qualquer passo Destrutivo");
        }
        else if (pointOfNoReturn is not null && pointOfNoReturn >= steps.Count)
            throw Bad("pointOfNoReturn fora da lista de passos");
    }

    private static List<RecipeInput> ParseInputs(JsonElement root, RecipeActionRegistry registry)
    {
        if (!root.TryGetProperty("inputs", out var arr) || arr.ValueKind == JsonValueKind.Null)
            return [];
        if (arr.ValueKind != JsonValueKind.Array) throw Bad("inputs tem de ser uma lista");
        var inputs = new List<RecipeInput>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var el in arr.EnumerateArray())
        {
            var path = $"inputs[{index}]";
            if (el.ValueKind != JsonValueKind.Object) throw Bad($"{path} tem de ser objeto");
            RejectUnknown(el, path, "id", "type", "required", "multiple", "choices", "label", "default", "min", "max",
                "hidden", "optionsFrom", "sensitive");
            var id = RequiredId(el, "id", path);
            if (!seen.Add(id)) throw Bad($"{path}: id repetido «{id}»");
            var typeText = RequiredString(el, "type", path);
            var type = typeText switch
            {
                "text" => RecipeInputType.Text,
                "choice" => RecipeInputType.Choice,
                "file" => RecipeInputType.File,
                "number" => RecipeInputType.Number,
                "boolean" => RecipeInputType.Boolean,
                _ => throw Bad($"{path}.type desconhecido «{typeText}»"),
            };
            var required = OptionalBool(el, "required", true, path);
            var multiple = OptionalBool(el, "multiple", false, path);
            if (multiple && type != RecipeInputType.Choice)
                throw Bad($"{path}: só entradas choice podem ser múltiplas");
            var choices = StringArray(el, "choices", required: false, path);
            if (type == RecipeInputType.Choice && !multiple && choices.Count == 0)
                throw Bad($"{path}: choice simples precisa de choices");
            var label = OptionalString(el, "label", path);
            if (label is not null) RequireL10n(label, path + ".label");
            var defaultValue = OptionalString(el, "default", path);
            if (defaultValue is not null && choices.Count > 0 && !choices.Contains(defaultValue, StringComparer.Ordinal))
                throw Bad($"{path}: default fora das choices");
            double? min = null, max = null;
            if (el.TryGetProperty("min", out var minEl))
            {
                if (minEl.ValueKind != JsonValueKind.Number || !minEl.TryGetDouble(out var d) || !double.IsFinite(d))
                    throw Bad($"{path}.min tem de ser número finito");
                min = d;
            }
            if (el.TryGetProperty("max", out var maxEl))
            {
                if (maxEl.ValueKind != JsonValueKind.Number || !maxEl.TryGetDouble(out var d) || !double.IsFinite(d))
                    throw Bad($"{path}.max tem de ser número finito");
                max = d;
            }
            if (type != RecipeInputType.Number && (min is not null || max is not null))
                throw Bad($"{path}: min/max só existem em number");
            if (min is not null && max is not null && min > max)
                throw Bad($"{path}: min maior que max");
            if (type == RecipeInputType.Number && defaultValue is not null)
            {
                if (!double.TryParse(defaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var numberDefault)
                    || !double.IsFinite(numberDefault))
                    throw Bad($"{path}.default tem de ser número finito");
                if ((min is not null && numberDefault < min) || (max is not null && numberDefault > max))
                    throw Bad($"{path}.default fora de min/max");
            }
            if (type == RecipeInputType.Boolean && defaultValue is not null &&
                defaultValue is not "true" and not "false")
                throw Bad($"{path}.default booleano tem de ser true ou false");
            if (type == RecipeInputType.Boolean && choices.Count > 0)
                throw Bad($"{path}: boolean não tem choices");
            var hidden = OptionalBool(el, "hidden", false, path);
            RecipeOptionsSource? optionsFrom = null;
            if (el.TryGetProperty("optionsFrom", out var optionsEl) && optionsEl.ValueKind != JsonValueKind.Null)
            {
                if (type != RecipeInputType.Choice)
                    throw Bad($"{path}.optionsFrom só existe em choice");
                if (optionsEl.ValueKind != JsonValueKind.Object) throw Bad($"{path}.optionsFrom tem de ser objeto");
                RejectUnknown(optionsEl, path + ".optionsFrom", "action", "params", "stripPrefix");
                var optionsActionId = RequiredString(optionsEl, "action", path + ".optionsFrom");
                var optionsAction = registry.Require(optionsActionId);
                if (optionsAction.Risk != Devices.Exec.DeviceRisk.Leitura)
                    throw Bad($"{path}.optionsFrom: «{optionsActionId}» não é de leitura");
                var optionsParams = Params(optionsEl, optionsAction, path + ".optionsFrom");
                var stripPrefix = OptionalString(optionsEl, "stripPrefix", path + ".optionsFrom");
                optionsFrom = new RecipeOptionsSource(optionsActionId, optionsParams, stripPrefix);
            }
            inputs.Add(new RecipeInput(id, type, required, multiple, choices, label, defaultValue, min, max,
                hidden, optionsFrom, OptionalBool(el, "sensitive", false, path)));
            index++;
        }
        return inputs;
    }

    private static List<RecipePrecheck> ParsePrechecks(JsonElement root, RecipeActionRegistry registry)
    {
        if (!root.TryGetProperty("prechecks", out var arr) || arr.ValueKind == JsonValueKind.Null)
            return [];
        if (arr.ValueKind != JsonValueKind.Array) throw Bad("prechecks tem de ser uma lista");
        var result = new List<RecipePrecheck>();
        var index = 0;
        foreach (var el in arr.EnumerateArray())
        {
            var path = $"prechecks[{index}]";
            if (el.ValueKind != JsonValueKind.Object) throw Bad($"{path} tem de ser objeto");
            RejectUnknown(el, path, "action", "params", "label", "expect", "blocking");
            var actionId = RequiredString(el, "action", path);
            var action = registry.Require(actionId);
            if (action.Risk != Devices.Exec.DeviceRisk.Leitura)
                throw Bad($"{path}: precheck «{actionId}» não é de leitura");
            var parameters = Params(el, action, path);
            var label = RequiredString(el, "label", path);
            RequireL10n(label, path + ".label");
            var expect = el.TryGetProperty("expect", out var expectEl) && expectEl.ValueKind != JsonValueKind.Null
                ? ParseExpect(expectEl, path + ".expect")
                : null;
            result.Add(new RecipePrecheck(actionId, parameters, label, expect,
                OptionalBool(el, "blocking", true, path)));
            index++;
        }
        return result;
    }

    private static RecipeCondition ParseCondition(
        JsonElement whenEl, string path, IReadOnlyList<RecipeInput> inputs)
    {
        RejectUnknown(whenEl, path, "input", "capture", "equals", "exists");
        var input = OptionalString(whenEl, "input", path);
        var capture = OptionalString(whenEl, "capture", path);
        if ((input is null) == (capture is null))
            throw Bad($"{path} precisa exatamente de input ou capture");
        var exists = OptionalBool(whenEl, "exists", false, path);
        string? equals = null;
        if (whenEl.TryGetProperty("equals", out var equalsEl))
        {
            if (equalsEl.ValueKind != JsonValueKind.String) throw Bad($"{path}.equals tem de ser string");
            equals = equalsEl.GetString();
        }
        if (exists == (equals is not null))
            throw Bad($"{path} precisa exatamente de equals ou exists");
        if (exists && input is not null)
            throw Bad($"{path}.exists só existe para capturas");
        if (input is not null && inputs.All(i => i.Id != input))
            throw Bad($"{path}: input desconhecido «{input}»");
        return new RecipeCondition(input is not null ? "input" : "capture", input ?? capture!, equals, exists);
    }

    private static List<RecipeStep> ParseSteps(
        JsonElement root,
        RecipeActionRegistry registry,
        IReadOnlyList<RecipeInput> inputs)
    {
        var arr = RequiredArray(root, "steps", "manifesto");
        var result = new List<RecipeStep>();
        var index = 0;
        foreach (var el in arr)
        {
            var path = $"steps[{index}]";
            if (el.ValueKind != JsonValueKind.Object) throw Bad($"{path} tem de ser objeto");
            RejectUnknown(el, path,
                "action", "params", "label", "explain", "verify", "onFail", "timeoutMs", "confirmKey",
                "undo", "when", "foreach", "captures", "requiresCaptures", "expect");
            var actionId = RequiredString(el, "action", path);
            var action = registry.Require(actionId);
            var parameters = Params(el, action, path);
            var label = RequiredString(el, "label", path);
            RequireL10n(label, path + ".label");
            var explain = OptionalString(el, "explain", path);
            if (explain is not null) RequireL10n(explain, path + ".explain");

            RecipeVerify? verify = null;
            if (el.TryGetProperty("verify", out var verifyEl) && verifyEl.ValueKind != JsonValueKind.Null)
            {
                if (verifyEl.ValueKind != JsonValueKind.Object) throw Bad($"{path}.verify tem de ser objeto");
                RejectUnknown(verifyEl, path + ".verify", "action", "params", "expect");
                var verifyActionId = RequiredString(verifyEl, "action", path + ".verify");
                var verifyAction = registry.Require(verifyActionId);
                if (verifyAction.Risk != Devices.Exec.DeviceRisk.Leitura)
                    throw Bad($"{path}.verify: «{verifyActionId}» não é de leitura");
                var verifyParams = Params(verifyEl, verifyAction, path + ".verify");
                if (!verifyEl.TryGetProperty("expect", out var expectEl))
                    throw Bad($"{path}.verify.expect é obrigatório");
                verify = new RecipeVerify(verifyActionId, verifyParams, ParseExpect(expectEl, path + ".verify.expect"));
            }

            var onFail = ParseOnFail(OptionalString(el, "onFail", path) ?? "stop", path);
            var timeout = OptionalInt(el, "timeoutMs", 8000, path);
            if (timeout <= 0) throw Bad($"{path}.timeoutMs tem de ser positivo");
            var confirmKey = OptionalString(el, "confirmKey", path);
            if (confirmKey is not null) RequireL10n(confirmKey, path + ".confirmKey");
            if (action.Risk == Devices.Exec.DeviceRisk.Destrutivo && confirmKey is null)
                throw Bad($"{path}: passo Destrutivo exige confirmKey");

            RecipeUndo? undo = null;
            if (el.TryGetProperty("undo", out var undoEl) && undoEl.ValueKind != JsonValueKind.Null)
            {
                if (undoEl.ValueKind != JsonValueKind.Object) throw Bad($"{path}.undo tem de ser objeto");
                RejectUnknown(undoEl, path + ".undo", "action", "params");
                var undoActionId = RequiredString(undoEl, "action", path + ".undo");
                var undoAction = registry.Require(undoActionId);
                if (undoAction.Risk == Devices.Exec.DeviceRisk.Destrutivo)
                    throw Bad($"{path}.undo: ação destrutiva não pode ser executada sem confirmação própria");
                var undoParams = Params(undoEl, undoAction, path + ".undo");
                undo = new RecipeUndo(undoActionId, undoParams);
            }

            var when = new List<RecipeCondition>();
            if (el.TryGetProperty("when", out var whenEl) && whenEl.ValueKind != JsonValueKind.Null)
            {
                // Objeto único ou lista — com lista, TODAS as condições têm de
                // se cumprir (ex.: input ligado E captura lida). É a forma
                /// declarativa da regra «sem snapshot restaurável não escreve».
                if (whenEl.ValueKind == JsonValueKind.Object)
                {
                    when.Add(ParseCondition(whenEl, path + ".when", inputs));
                }
                else if (whenEl.ValueKind == JsonValueKind.Array)
                {
                    var condIndex = 0;
                    foreach (var condEl in whenEl.EnumerateArray())
                    {
                        if (condEl.ValueKind != JsonValueKind.Object)
                            throw Bad($"{path}.when[{condIndex}] tem de ser objeto");
                        when.Add(ParseCondition(condEl, $"{path}.when[{condIndex}]", inputs));
                        condIndex++;
                    }
                    if (when.Count == 0) throw Bad($"{path}.when não pode ser uma lista vazia");
                }
                else throw Bad($"{path}.when tem de ser objeto ou lista");
            }

            string? foreachInput = null;
            if (el.TryGetProperty("foreach", out var foreachEl) && foreachEl.ValueKind != JsonValueKind.Null)
            {
                if (foreachEl.ValueKind != JsonValueKind.String) throw Bad($"{path}.foreach tem de ser string");
                foreachInput = RequireIdText(foreachEl.GetString()!, path + ".foreach");
                var input = inputs.FirstOrDefault(i => i.Id == foreachInput);
                if (input is null) throw Bad($"{path}.foreach: input desconhecido «{foreachInput}»");
                if (input.Type != RecipeInputType.Choice || !input.Multiple)
                    throw Bad($"{path}.foreach: «{foreachInput}» tem de ser choice múltipla");
            }

            var captures = new Dictionary<string, RecipeCapture>(StringComparer.Ordinal);
            if (el.TryGetProperty("captures", out var capturesEl) && capturesEl.ValueKind != JsonValueKind.Null)
            {
                if (capturesEl.ValueKind != JsonValueKind.Object) throw Bad($"{path}.captures tem de ser objeto");
                foreach (var prop in capturesEl.EnumerateObject())
                {
                    RequireIdText(prop.Name, path + ".captures");
                    if (prop.Value.ValueKind == JsonValueKind.Number)
                    {
                        if (!prop.Value.TryGetInt32(out var line) || line < 0)
                            throw Bad($"{path}.captures.{prop.Name} tem de ser uma linha inteira ≥ 0");
                        captures[prop.Name] = new RecipeCapture(line, null);
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        RejectUnknown(prop.Value, $"{path}.captures.{prop.Name}", "contains");
                        var contains = RequiredString(prop.Value, "contains", $"{path}.captures.{prop.Name}");
                        captures[prop.Name] = new RecipeCapture(null, contains);
                    }
                    else throw Bad($"{path}.captures.{prop.Name} tem de ser uma linha ou um objeto com contains");
                }
            }
            var requires = StringArray(el, "requiresCaptures", required: false, path);
            foreach (var capture in requires) RequireIdText(capture, path + ".requiresCaptures");

            RecipeExpectation? expect = null;
            if (el.TryGetProperty("expect", out var stepExpectEl) && stepExpectEl.ValueKind != JsonValueKind.Null)
                expect = ParseExpect(stepExpectEl, path + ".expect");

            result.Add(new RecipeStep(
                actionId, parameters, label, explain, verify, onFail, timeout, confirmKey,
                undo, when, foreachInput, captures, requires, expect));
            index++;
        }
        return result;
    }

    private static IReadOnlyDictionary<string, JsonElement> Params(
        JsonElement obj, RecipeActionDefinition action, string path)
    {
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (obj.TryGetProperty("params", out var el) && el.ValueKind != JsonValueKind.Null)
        {
            if (el.ValueKind != JsonValueKind.Object) throw Bad($"{path}.params tem de ser objeto");
            foreach (var prop in el.EnumerateObject()) dict[prop.Name] = prop.Value.Clone();
        }
        action.ValidateParams(dict, allowTemplates: true);
        return dict;
    }

    private static RecipeExpectation ParseExpect(JsonElement el, string path)
    {
        if (el.ValueKind != JsonValueKind.Object) throw Bad($"{path} tem de ser objeto");
        RejectUnknown(el, path, "op", "value");
        var op = RequiredString(el, "op", path);
        // Sem prova positiva de contas vivas — nos Samsung o dumpsys não as
        // mostra (CR-3), por isso «sem contas» nunca se prova por ausência de
        // formato; esta opção falha só quando o formato AOSP afirma contas.
        if (op == "noAccountsDetected") return new RecipeExpectation(RecipeExpectationKind.NoAccountsDetected);
        if (!el.TryGetProperty("value", out var value)) throw Bad($"{path}.value é obrigatório");
        return op switch
        {
            "equals" => new RecipeExpectation(RecipeExpectationKind.Equals, RequireStringValue(value, path)),
            "contains" => new RecipeExpectation(RecipeExpectationKind.Contains, RequireStringValue(value, path)),
            "numberEquals" => new RecipeExpectation(RecipeExpectationKind.NumberEquals, Number: RequireNumberValue(value, path)),
            "numberAtLeast" => new RecipeExpectation(RecipeExpectationKind.NumberAtLeast, Number: RequireNumberValue(value, path)),
            "numberAtMost" => new RecipeExpectation(RecipeExpectationKind.NumberAtMost, Number: RequireNumberValue(value, path)),
            _ => throw Bad($"{path}.op desconhecido «{op}»"),
        };
    }

    private static string RequireStringValue(JsonElement value, string path) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Bad($"{path}.value tem de ser string");

    private static double RequireNumberValue(JsonElement value, string path) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d)
            ? d
            : throw Bad($"{path}.value tem de ser número");

    private static RecipeOnFail ParseOnFail(string text, string path)
    {
        if (text == "stop") return RecipeOnFail.Stop;
        if (text == "warn") return RecipeOnFail.Warn;
        if (text.StartsWith("retry(", StringComparison.Ordinal) && text.EndsWith(')')
            && int.TryParse(text[6..^1], out var retries) && retries is >= 1 and <= 5)
            return RecipeOnFail.Retry(retries);
        throw Bad($"{path}.onFail inválido — stop, warn ou retry(1..5)");
    }

    private static RecipeRevert ParseRevert(JsonElement root)
    {
        if (!root.TryGetProperty("revert", out var el) || el.ValueKind == JsonValueKind.Null)
            return RecipeRevert.Automatic;
        if (el.ValueKind != JsonValueKind.Object) throw Bad("revert tem de ser objeto ou null");
        RejectUnknown(el, "revert", "manualKey");
        var key = OptionalString(el, "manualKey", "revert");
        if (key is not null) RequireL10n(key, "revert.manualKey");
        return new RecipeRevert(key);
    }

    private static RecipePlatform ParsePlatform(JsonElement el, string path)
    {
        if (el.ValueKind != JsonValueKind.String) throw Bad($"{path} tem de ser string");
        return el.GetString() switch
        {
            "android" => RecipePlatform.Android,
            "ios" => RecipePlatform.Ios,
            var other => throw Bad($"{path} desconhecida «{other}»"),
        };
    }

    private static void RequireL10n(string key, string path)
    {
        if (!L10n.HasKeyInPtAndEn(key))
            throw Bad($"{path}: chave L10n «{key}» tem de existir em pt e en");
    }

    private static void RejectUnknown(JsonElement obj, string path, params string[] allowed)
    {
        foreach (var prop in obj.EnumerateObject())
            if (!allowed.Contains(prop.Name, StringComparer.Ordinal))
                throw Bad($"{path}: campo desconhecido «{prop.Name}»");
    }

    private static string RequiredString(JsonElement obj, string name, string path)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
            throw Bad($"{path}.{name} é obrigatório e tem de ser string");
        var value = el.GetString() ?? "";
        return value.Length > 0 ? value : throw Bad($"{path}.{name} não pode ser vazio");
    }

    private static string? OptionalString(JsonElement obj, string name, string path)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.String) throw Bad($"{path}.{name} tem de ser string");
        return el.GetString();
    }

    private static string RequiredId(JsonElement obj, string name, string path) =>
        RequireIdText(RequiredString(obj, name, path), path + "." + name);

    private static string RequireIdText(string value, string path)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._:-]{0,127}\z"))
            throw Bad($"{path}: id inválido «{value}»");
        return value;
    }

    private static int RequiredInt(JsonElement obj, string name, string path)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var value))
            throw Bad($"{path}.{name} é obrigatório e tem de ser inteiro");
        return value;
    }

    private static int OptionalInt(JsonElement obj, string name, int fallback, string path)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return fallback;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var value))
            throw Bad($"{path}.{name} tem de ser inteiro");
        return value;
    }

    private static bool OptionalBool(JsonElement obj, string name, bool fallback, string path)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return fallback;
        if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Bad($"{path}.{name} tem de ser booleano");
        return el.GetBoolean();
    }

    private static JsonElement.ArrayEnumerator RequiredArray(JsonElement obj, string name, string path)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array)
            throw Bad($"{path}.{name} é obrigatório e tem de ser lista");
        return el.EnumerateArray();
    }

    private static List<string> StringArray(JsonElement obj, string name, bool required, string? path = null)
    {
        path ??= name;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            if (required) throw Bad($"{path} é obrigatório");
            return [];
        }
        if (el.ValueKind != JsonValueKind.Array) throw Bad($"{path} tem de ser lista");
        var result = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw Bad($"{path} só aceita strings não vazias");
            result.Add(item.GetString()!);
        }
        return result;
    }

    private static RecipeValidationException Bad(string message) => new(message);
}
