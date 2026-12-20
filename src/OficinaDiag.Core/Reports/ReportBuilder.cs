using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using OficinaDiag.Devices;
using OficinaDiag.Maintenance;
using OficinaDiag.Security;
using OficinaDiag.Templates;

namespace OficinaDiag.Reports;

/// <summary>
/// Renders a DeviceReport as a self-contained retro-styled HTML file
/// (printable → PDF) plus the raw JSON that the cloud endpoints accept.
/// </summary>
public static class ReportBuilder
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Pipeline do relatório IA: CommonMark como antes, mas com HTML em bruto desligado.</summary>
    internal static readonly Markdig.MarkdownPipeline AiMarkdownPipeline =
        new Markdig.MarkdownPipelineBuilder().DisableHtml().Build();

    public static string ToJson(DeviceReport r) => JsonSerializer.Serialize(r, JsonOpts);

    /// <summary>
    /// Só http(s)/mailto passam; `javascript:`, `vbscript:`, `data:`, `file:`
    /// e relativas caem para "#". O esquema é comparado sem espaços nem
    /// caracteres de controlo ("java\tscript:" contornava um StartsWith).
    /// </summary>
    public static string SafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "#";
        var compact = string.Concat(url.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)))
            .ToLowerInvariant();
        return compact.StartsWith("https://", StringComparison.Ordinal)
            || compact.StartsWith("http://", StringComparison.Ordinal)
            || compact.StartsWith("mailto:", StringComparison.Ordinal)
            ? url
            : "#";
    }

    /// <summary>Reescreve todos os links do documento antes de renderizar.</summary>
    private static void SanitizeLinks(MarkdownDocument doc)
    {
        foreach (var link in doc.Descendants<LinkInline>())
            link.Url = SafeUrl(link.Url);
    }

    /// <summary>Estados e graus que o CSS conhece — tudo o resto cai no fallback.</summary>
    private static readonly HashSet<string> CssTokens = new(StringComparer.Ordinal)
    {
        "pass", "warn", "fail", "info", "skipped", "unavailable",
        "a", "b", "c", "d",
        "grade-a", "grade-b", "grade-c", "grade-d",
    };

    /// <summary>
    /// Token de CSS por allowlist: filtrar caracteres não bastava —
    /// `"><script>` virava `script` e entrava como classe.
    /// </summary>
    public static string SafeCssToken(string? status, string fallback = "info")
    {
        var token = status?.Trim().ToLowerInvariant();
        return token is not null && CssTokens.Contains(token) ? token : fallback;
    }

    /// <summary>
    /// Nome de ficheiro seguro: serials `192.168.1.50:5555` ou `ABC!` rebentavam
    /// o SaveFileDialog do Windows. Substitui o que o SO proíbe e os caracteres
    /// que quebram paths, em qualquer plataforma.
    /// </summary>
    public static string SafeFileToken(string? raw, string fallback = "device")
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Trim().Length);
        foreach (var ch in raw.Trim())
            sb.Append(invalid.Contains(ch) || ch is ':' or '/' or '\\' or '*' or '?' or '"' or '<' or '>' or '|'
                ? '_'
                : ch);
        var token = sb.ToString().TrimEnd('.', ' ');
        if (token.Length == 0) return fallback;
        return token.Length > 80 ? token[..80] : token;
    }

    /// <summary>
    /// Payload for cloud /reports/diagnostic (AI report, shop-side).
    /// <paramref name="purpose"/> overrides the report purpose for one call —
    /// "maintenance" is an AI-report mode, not an intake purpose stored on the report.
    /// </summary>
    public static string ToCloudJson(DeviceReport r, string lang = "pt", string? purpose = null)
    {
        // "maintenance" é modo do relatório IA, não propósito de intake: só sai
        // quando o pedido o passa explicitamente, nunca a partir de r.Purpose.
        var cloudPurpose = purpose is "sale" or "repair" or "maintenance"
            ? purpose
            : r.Purpose is "sale" or "repair" ? r.Purpose : null;
        var payload = new
        {
            lang,
            // "repair" | "sale" | "maintenance" — o mesmo contrato da Cloud.
            purpose = cloudPurpose,
            device = new { brand = r.Device.Brand, model = r.Device.Model, os = r.Device.Os, osVersion = r.Device.OsVersion },
            results = r.Results,
            logs = r.LogsText,
            notes = r.Notes,
            // Limpeza/otimização medida — campo aditivo: o schema zod da cloud
            // ignora chaves desconhecidas, por isso versões antigas não quebram.
            maintenance = r.Maintenance,
        };
        var json = JsonSerializer.Serialize(payload, JsonOpts);
        // O relatório de IA não precisa de identificar a pessoa nem o cartão:
        // mantém contexto técnico, mas os identificadores saem mascarados em
        // todos os campos livres e estruturados do payload.
        return Redactor.RedactJson(json, CloudSensitiveValues(r), JsonOpts);
    }

    /// <summary>Valores conhecidos pela estrutura — regex nenhuma distingue serial Android de texto técnico.</summary>
    private static IEnumerable<string?> CloudSensitiveValues(DeviceReport r)
    {
        yield return r.Device.Serial;
        foreach (var key in new[]
        {
            "identity.serial", "identity.imei", "identity.iccid", "battery.serial",
            "device.wifi", "device.bluetooth", "device.name",
        })
        {
            if (r.Results.TryGetValue(key, out var result))
                yield return result.Value;
        }
    }

    /// <summary>Payload for cloud POST /intake/:shopCode (customer → shop).</summary>
    public static string ToIntakeJson(DeviceReport r, string name, string phone, string? email, string? aiReport, string? purpose)
    {
        var payload = new
        {
            customerName = name,
            customerPhone = phone,
            customerEmail = email,
            aiReport,
            purpose,
            device = new
            {
                brand = r.Device.Brand,
                model = r.Device.Model,
                // Nome comercial ("iPhone 14 Pro") — a Cloud aceita-o desde
                // oficinaos-cloud#61 e a app usa-o para o pré-orçamento.
                marketingName = r.Device.MarketingName,
                os = r.Device.Os,
                osVersion = r.Device.OsVersion,
                serial = r.Device.Serial,
            },
            results = r.Results,
            notes = r.Notes,
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    /// <summary>
    /// Secção do serviço aplicado (Fase E.6): o checklist tpl.* do template
    /// escolhido, na ordem definida pelo template — não alfabética como a
    /// grelha geral. Os itens verificados viajam no JSON em results como
    /// qualquer check; aqui ganham título e rótulos legíveis.
    /// </summary>
    private static void AppendService(StringBuilder sb, DeviceReport r)
    {
        if (!r.Results.TryGetValue(ServiceTemplates.AppliedKey, out var svc)
            || svc.Value is null) return;
        var tpl = ServiceTemplates.Find(svc.Value);
        var title = tpl?.LabelPt ?? svc.Detail ?? svc.Value;
        sb.AppendLine($"<h1 style=\"font-size:1em\">SERVIÇO — {System.Net.WebUtility.HtmlEncode(title)}</h1>");

        var prefix = $"{ServiceTemplates.Prefix}{svc.Value}.";
        // Otimização não tem checklist tpl.* — o serviço são as medições da
        // secção LIMPEZA E OTIMIZAÇÃO, renderizada logo a seguir. Sem esta
        // saída a tabela saía só com o cabeçalho.
        if (tpl?.OpensMaintenanceDialog == true
            && !r.Results.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            sb.AppendLine("<p>limpeza e otimização medidas — ver a secção seguinte.</p>");
            return;
        }
        sb.AppendLine("<table><tr><th>verificação</th><th>estado</th><th>valor</th><th>detalhe</th></tr>");
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tpl is not null)
            foreach (var item in tpl.Items)
            {
                var key = ServiceTemplates.CheckKey(tpl.Id, item.Key);
                if (!r.Results.TryGetValue(key, out var c)) continue;
                shown.Add(key);
                AppendServiceRow(sb, key, c);
            }
        // Chaves tpl.* fora do catálogo actual (template editado depois do
        // atendimento) não se perdem — caem no fim, por ordem alfabética.
        foreach (var (key, c) in r.Results
            .Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                      && !shown.Contains(kv.Key))
            .OrderBy(kv => kv.Key))
            AppendServiceRow(sb, key, c);
        sb.AppendLine("</table>");
    }

    private static void AppendServiceRow(StringBuilder sb, string key, CheckResult c)
    {
        var label = ServiceTemplates.LabelPtFor(key);
        // A primeira coluna mostra o rótulo legível do item; a do detalhe só
        // quando traz algo além desse rótulo (medição, p.ex. — não repete).
        var first = label ?? key;
        var detail = label is not null && string.Equals(c.Detail, label, StringComparison.Ordinal)
            ? ""
            : c.Detail ?? "";
        sb.AppendLine($"<tr><td>{System.Net.WebUtility.HtmlEncode(first)}</td>" +
            $"<td class=\"{SafeCssToken(c.Status)}\">{c.Status.ToUpperInvariant()}</td>" +
            $"<td>{System.Net.WebUtility.HtmlEncode(c.Value ?? "—")}</td>" +
            $"<td>{System.Net.WebUtility.HtmlEncode(detail)}</td></tr>");
    }

    /// <summary>
    /// CSS do relatório por tema da app — o documento entregue ao cliente sai
    /// no mesmo design único da app (claro/escuro). Preferências legadas e
    /// valores desconhecidos caem no claro: é a variante segura para impressão.
    /// </summary>
    private static string CssFor(string? theme) => theme switch
    {
        "escuro" => """
        body{background:#0C1528;color:#E8EEF8;font-family:'Segoe UI Variable Text','Segoe UI',system-ui,sans-serif;max-width:760px;margin:2em auto;padding:0 1em}
        h1{border-bottom:2px solid #8AB0FF;padding-bottom:.4em;font-size:1.5em}
        h2,h3{color:#8AB0FF;font-size:1.05em;margin-top:1.6em}
        .meta{color:#A3B1C8;font-size:.85em;margin-bottom:2em}
        table{width:100%;border-collapse:collapse;background:#14213B}
        td,th{border:1px solid #26365A;padding:.45em .7em;text-align:left;font-size:.9em}
        th{background:#1B2D55}
        .pass{color:#6FD8A6}.warn{color:#F0A24A}.fail{color:#F06A70}.info{color:#A3B1C8}.skipped{color:#65769A}.unavailable{color:#65769A}
        li{margin:.3em 0}
        .footer{margin-top:3em;font-size:.75em;color:#A3B1C8}
        @media print{body{background:#fff;color:#000}.meta,.footer,h2,h3{color:#555}table{background:#fff}th{background:#eee}.pass,.info{color:#000}.warn{color:#a60}.fail{color:#c00}}
        """,
        _ => """
        body{background:#F3F3F3;color:#0E1B33;font-family:'Segoe UI Variable Text','Segoe UI',system-ui,sans-serif;max-width:760px;margin:2em auto;padding:0 1em}
        h1{border-bottom:2px solid #1F56D6;padding-bottom:.4em;font-size:1.5em}
        h2,h3{color:#1F56D6;font-size:1.05em;margin-top:1.6em}
        .meta{color:#4E5D75;font-size:.85em;margin-bottom:2em}
        table{width:100%;border-collapse:collapse;background:#fff}
        td,th{border:1px solid #D5DDEA;padding:.45em .7em;text-align:left;font-size:.9em}
        th{background:#E6EEFF}
        .pass{color:#157A52}.warn{color:#A65A00}.fail{color:#C0262D}.info{color:#4E5D75}.skipped{color:#65769A}.unavailable{color:#65769A}
        li{margin:.3em 0}
        .footer{margin-top:3em;font-size:.75em;color:#4E5D75}
        @media print{body{background:#fff}}
        """,
    };

    /// <summary>
    /// Secção de limpeza/otimização medida — ações executadas e o antes/depois
    /// das métricas. Sem números inventados: o que o adb não leu fica "—".
    /// </summary>
    private static void AppendMaintenance(StringBuilder sb, DeviceReport r)
    {
        var m = r.Maintenance;
        if (m is null) return;
        sb.AppendLine("<h1 style=\"font-size:1em\">LIMPEZA E OTIMIZAÇÃO (medida)</h1>");

        if (m.Actions.Count > 0)
        {
            sb.AppendLine("<table><tr><th>ação</th><th>estado</th><th>detalhe</th></tr>");
            foreach (var a in m.Actions)
            {
                var (cls, txt) = a.Status switch
                {
                    "ok" => ("pass", "OK"),
                    "partial" => ("warn", "PARCIAL"),
                    "fail" => ("fail", "FALHA"),
                    _ => ("skipped", "IGNORADO"),
                };
                sb.AppendLine($"<tr><td>{System.Net.WebUtility.HtmlEncode(a.LabelPt)}</td>" +
                    $"<td class=\"{cls}\">{txt}</td>" +
                    $"<td>{System.Net.WebUtility.HtmlEncode(a.Detail ?? "")}</td></tr>");
            }
            sb.AppendLine("</table>");
        }

        if (m.Deltas.Count > 0)
        {
            sb.AppendLine("<table><tr><th>métrica</th><th>antes</th><th>depois</th><th>variação</th></tr>");
            foreach (var d in m.Deltas)
            {
                var (cls, arrow) = DeltaStyle(d);
                sb.AppendLine($"<tr><td>{System.Net.WebUtility.HtmlEncode(d.LabelPt)}</td>" +
                    $"<td>{System.Net.WebUtility.HtmlEncode(d.Before ?? "—")}</td>" +
                    $"<td>{System.Net.WebUtility.HtmlEncode(d.After ?? "—")}</td>" +
                    $"<td class=\"{cls}\">{arrow} {System.Net.WebUtility.HtmlEncode(d.Delta ?? "—")}</td></tr>");
            }
            sb.AppendLine("</table>");
        }
    }

    /// <summary>
    /// Cor + seta da variação: a cor diz se a mudança foi boa para o telemóvel
    /// (Direction), a seta diz para que lado mexeu. Delta nulo ou neutro fica sem cor.
    /// </summary>
    private static (string Cls, string Arrow) DeltaStyle(MetricDelta d)
    {
        if (d.Delta is null || d.Direction == "neutral") return ("", "—");
        var decreased = d.Delta.StartsWith('-');
        // O Delta é formatado ("+512 MB", "-23", "+0.5") — o número termina no
        // primeiro espaço (a unidade vem depois). Sem número legível não se
        // inventa cor nem seta: a célula mostra a variação como está.
        var num = d.Delta.TrimStart('+', '-');
        var space = num.IndexOf(' ');
        if (space >= 0) num = num[..space];
        if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v == 0)
            return ("", "");
        var improved = d.Direction == "up-good" ? !decreased : decreased;
        return (improved ? "pass" : "fail", decreased ? "▼" : "▲");
    }

    /// <summary>
    /// A mesma limpeza na vista cliente — sem chaves técnicas, com estados
    /// em linguagem simples. Só aparece quando houve manutenção neste relatório.
    /// </summary>
    private static void AppendClientMaintenance(StringBuilder sb, DeviceReport r, Func<string?, string> e)
    {
        var m = r.Maintenance;
        if (m is null || (m.Actions.Count == 0 && m.Deltas.Count == 0)) return;

        sb.AppendLine("<h2>Manutenção realizada</h2>");
        if (m.Actions.Count > 0)
        {
            sb.AppendLine("<table><tr><th>Ação</th><th>Estado</th></tr>");
            foreach (var a in m.Actions)
            {
                var (cls, txt) = a.Status switch
                {
                    "ok" => ("ok", "Feito"),
                    "partial" => ("attention", "Parcial"),
                    "fail" => ("problem", "Não foi possível"),
                    _ => ("unknown", "Não aplicado"),
                };
                var detail = string.IsNullOrWhiteSpace(a.Detail) ? "" : $" — {a.Detail}";
                sb.AppendLine($"<tr><td>{e(a.LabelPt)}{e(detail)}</td>" +
                    $"<td class=\"{cls}\">{txt}</td></tr>");
            }
            sb.AppendLine("</table>");
        }
        if (m.Deltas.Count > 0)
        {
            sb.AppendLine("<table><tr><th>Medição</th><th>Antes</th><th>Depois</th><th>Variação</th></tr>");
            foreach (var d in m.Deltas)
            {
                var (cls, arrow) = DeltaStyle(d);
                var clsClient = cls switch { "pass" => "ok", "fail" => "problem", _ => "" };
                sb.AppendLine($"<tr><td>{e(d.LabelPt)}</td>" +
                    $"<td>{e(d.Before ?? "—")}</td><td>{e(d.After ?? "—")}</td>" +
                    $"<td class=\"{clsClient}\">{arrow} {e(d.Delta ?? "—")}</td></tr>");
            }
            sb.AppendLine("</table>");
        }
    }

    public static string ToHtml(DeviceReport r, string? theme = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("""
        <!DOCTYPE html><html lang="pt"><head><meta charset="utf-8">
        <title>OficinaDiag — relatório</title><style>
        """ + CssFor(theme) + """
        </style></head><body>
        """);

        sb.AppendLine("<h1>OficinaOS Diag</h1>");
        sb.AppendLine($"<div class=\"meta\">{System.Net.WebUtility.HtmlEncode(r.Device.Brand)} " +
            $"{System.Net.WebUtility.HtmlEncode(r.Device.Model)} — {System.Net.WebUtility.HtmlEncode(r.Device.Os)} " +
            $"{System.Net.WebUtility.HtmlEncode(r.Device.OsVersion)} — s/n {System.Net.WebUtility.HtmlEncode(r.Device.Serial)}<br>" +
            $"recolhido {r.CollectedAt:dd-MM-yyyy HH:mm} UTC — tool v{r.ToolVersion}</div>");

        // Bloco de grau + veredicto no topo — a frase de fecho que a loja lê primeiro.
        if (r.Results.TryGetValue("grade.overall", out var g))
        {
            var gradeClass = g.Status == "fail" ? "fail" : g.Status == "warn" ? "warn" : "pass";
            sb.AppendLine($"<div style=\"border:2px solid;padding:.8em;margin-bottom:1.5em\" class=\"{gradeClass}\">" +
                $"<b style=\"font-size:1.6em\">Grau {System.Net.WebUtility.HtmlEncode(g.Value)}</b><br>" +
                $"{System.Net.WebUtility.HtmlEncode(g.Detail ?? "")}</div>");
        }

        // Health score 0–100 — marketing/UX complementar ao grau; o detalhe
        // traz o breakdown por categoria ("Saudável — bateria 92, …").
        if (r.Results.TryGetValue("health.score", out var hs) && hs.Status != "skipped")
        {
            var healthClass = hs.Status == "fail" ? "fail" : hs.Status == "warn" ? "warn" : "pass";
            sb.AppendLine($"<div style=\"border:2px solid;padding:.8em;margin-bottom:1.5em\" class=\"{healthClass}\">" +
                $"<b>SAÚDE {System.Net.WebUtility.HtmlEncode(hs.Value)}</b><br>" +
                $"{System.Net.WebUtility.HtmlEncode(hs.Detail ?? "")}</div>");
        }

        sb.AppendLine("<table><tr><th>verificação</th><th>estado</th><th>valor</th><th>detalhe</th></tr>");
        // Com secção de serviço dedicada (SERVIÇO — …) os checks tpl.* e a
        // chave service.template não se repetem nesta grelha — a chave
        // técnica não diz nada a quem lê o relatório.
        var temServico = r.Results.ContainsKey(ServiceTemplates.AppliedKey);
        foreach (var (key, c) in r.Results.OrderBy(kv => kv.Key))
        {
            if (temServico
                && (key.StartsWith(ServiceTemplates.Prefix, StringComparison.Ordinal)
                    || key == ServiceTemplates.AppliedKey))
                continue;
            sb.AppendLine($"<tr><td>{System.Net.WebUtility.HtmlEncode(key)}</td>" +
                $"<td class=\"{SafeCssToken(c.Status)}\">{c.Status.ToUpperInvariant()}</td>" +
                $"<td>{System.Net.WebUtility.HtmlEncode(c.Value ?? "—")}</td>" +
                $"<td>{System.Net.WebUtility.HtmlEncode(c.Detail ?? "")}</td></tr>");
        }
        sb.AppendLine("</table>");
        AppendService(sb, r);
        AppendMaintenance(sb, r);
        if (!string.IsNullOrWhiteSpace(r.LogsText))
            sb.AppendLine($"<h1 style=\"font-size:1em\">Logs de crash/panic</h1>" +
                $"<pre style=\"font-size:.75em;white-space:pre-wrap;max-height:300px;overflow:auto\">" +
                $"{System.Net.WebUtility.HtmlEncode(r.LogsText)}</pre>");
        if (!string.IsNullOrWhiteSpace(r.Notes))
            sb.AppendLine($"<h1 style=\"font-size:1em\">Notas</h1><p>{System.Net.WebUtility.HtmlEncode(r.Notes)}</p>");
        AppendPhotos(sb, r);
        sb.AppendLine("<div class=\"footer\">OficinaOS Diag — open source (MIT) — relatório gerado localmente</div></body></html>");
        return ReportIntegrity.Marcar(sb.ToString());
    }

    /// <summary>
    /// Base64 das fotos legíveis e quantas ficaram de fora. Um sítio só: as
    /// duas vistas do relatório tinham cada uma a sua cópia do ciclo, e a
    /// contagem existia só numa — a prova que desaparecia ia calada para o
    /// técnico e para a seguradora.
    /// </summary>
    private static (string Imgs, int Ilegiveis) FotosEmbutidas(DeviceReport r)
    {
        var imgs = new StringBuilder();
        var ilegiveis = 0;
        foreach (var path in r.PhotoPaths)
        {
            try
            {
                if (!File.Exists(path)) { ilegiveis++; continue; }
                var ext = Path.GetExtension(path).ToLowerInvariant();
                var mime = ext is ".png" ? "image/png" : ext is ".webp" ? "image/webp" : "image/jpeg";
                var b64 = Convert.ToBase64String(File.ReadAllBytes(path));
                imgs.Append($"<img src=\"data:{mime};base64,{b64}\" " +
                    "style=\"max-width:230px;margin:4px;border:1px solid #1d4a1d\">");
            }
            catch { ilegiveis++; }
        }
        return (imgs.ToString(), ilegiveis);
    }

    /// <summary>Fotos de bancada embutidas em base64 — o HTML fica autocontido.</summary>
    private static void AppendPhotos(StringBuilder sb, DeviceReport r)
    {
        if (r.PhotoPaths.Count == 0) return;
        var (imgs, ilegiveis) = FotosEmbutidas(r);
        if (imgs.Length > 0)
            sb.AppendLine($"<h1 style=\"font-size:1em\">FOTOS DE BANCADA</h1><div>{imgs}</div>");
        if (ilegiveis > 0)
            sb.AppendLine($"<p>{ilegiveis} foto(s) do levantamento não puderam ser incluídas — o ficheiro não estava legível.</p>");
    }

    /// <summary>
    /// Renders the AI-generated markdown report as a self-contained HTML file
    /// with the same retro style — printable/handable to the customer.
    /// </summary>
    public static string AiReportToHtml(DeviceReport r, string markdown, string? theme = null)
    {
        // O texto vem de um LLM alimentado por dados do dispositivo (nome,
        // crash logs) → possível prompt injection. Sem HTML em bruto: tags
        // e blocos HTML saem escapados, nunca como <script>/<img onerror>.
        // O texto vem de um LLM alimentado com dados do aparelho (nome Wi-Fi,
        // crash logs) → um link [x](javascript:...) no markdown virava script
        // no HTML que a app abre no browser. Só http(s)/mailto passam.
        var doc = Markdig.Markdown.Parse(markdown, AiMarkdownPipeline);
        SanitizeLinks(doc);
        var body = Markdig.Markdown.ToHtml(doc, AiMarkdownPipeline);
        return $$"""
        <!DOCTYPE html><html lang="pt"><head><meta charset="utf-8">
        <title>OficinaDiag — relatório IA</title><style>
        {{CssFor(theme)}}
        </style></head><body>
        <h1>OficinaOS Diag — Relatório IA</h1>
        <div class="meta">{{System.Net.WebUtility.HtmlEncode(r.Device.Brand)}} {{System.Net.WebUtility.HtmlEncode(r.Device.Model)}} — {{System.Net.WebUtility.HtmlEncode(r.Device.Os)}} {{System.Net.WebUtility.HtmlEncode(r.Device.OsVersion)}} — s/n {{System.Net.WebUtility.HtmlEncode(r.Device.Serial)}}<br>
        gerado {{r.CollectedAt:dd-MM-yyyy HH:mm}} UTC — tool v{{r.ToolVersion}} — via OficinaOS Cloud</div>
        {{body}}
        <div class="footer">OficinaOS Diag — relatório gerado por IA — valida sempre com inspeção física</div></body></html>
        """;
    }

    /// <summary>Chave técnica → rótulo legível para o documento da seguradora.</summary>
    private static string FriendlyLabel(string key)
    {
        // Checks de template de serviço (tpl.<id>.<item>) resolvem o rótulo
        // do catálogo — a chave crua não diz nada a quem lê o relatório.
        if (key.StartsWith("tpl.", StringComparison.Ordinal))
            return ServiceTemplates.LabelPtFor(key) ?? key;
        if (key == ServiceTemplates.AppliedKey)
            return "Tipo de serviço";
        return FriendlyLabelCore(key);
    }

    private static string FriendlyLabelCore(string key) => key switch
    {
        "battery.capacity" => "Bateria — capacidade",
        "battery.capacity_learned" => "Bateria — capacidade estimada",
        "battery.charge_now" => "Bateria — carga atual",
        "battery.charger" => "Bateria — carregador",
        "battery.current" => "Bateria — corrente",
        "battery.cycles" => "Bateria — ciclos",
        "battery.health" => "Bateria — estado de saúde",
        "battery.level" => "Bateria — nível",
        "battery.mfg" => "Bateria — fabricante",
        "battery.serial" => "Bateria — nº de série",
        "battery.status" => "Bateria — estado",
        "battery.technology" => "Bateria — tecnologia",
        "battery.temp" or "battery.temperature" => "Bateria — temperatura",
        "battery.voltage" => "Bateria — tensão",
        "checklist.frame" => "Inspeção física — moldura / corpo",
        "checklist.backglass" => "Inspeção física — vidro traseiro",
        "checklist.screen_visual" => "Inspeção física — ecrã (riscos / manchas)",
        "checklist.buttons" => "Inspeção física — botões",
        "checklist.sim_tray" => "Inspeção física — gaveta SIM",
        "checklist.charge_port" => "Inspeção física — porta de carga",
        "checklist.speaker" => "Inspeção física — altifalante",
        "checklist.earpiece" => "Inspeção física — auricular",
        "checklist.biometrics" => "Inspeção física — biometria (Face/Touch ID)",
        "checklist.cameras" => "Inspeção física — câmaras",
        "checklist.liquid" => "Inspeção física — sinais de líquido / humidade",
        "checklist.mic" => "Inspeção física — microfone",
        "device.activation" => "Bloqueio de ativação (iCloud)",
        "device.baseband" => "Modem (baseband)",
        "device.bluetooth" => "Bluetooth",
        "device.sim" => "Cartão SIM",
        "device.telephony" => "Rede móvel",
        "device.wifi" => "Wi-Fi",
        "display" or "screen.specs" => "Ecrã",
        "grade.overall" => "Classificação geral (grau)",
        "identity.color" => "Cor",
        "identity.fingerprint" => "Fingerprint do sistema",
        "identity.iccid" => "ICCID",
        "identity.imei" => "IMEI",
        "identity.model" => "Modelo",
        "identity.partno" => "Part number",
        "identity.region" => "Região",
        "identity.regmodel" => "Modelo regulamentar",
        "identity.serial" => "Nº de série",
        "ios.apps.count" => "Apps instaladas",
        "ios.apps.space" => "Apps — espaço ocupado",
        "ios.apps.top" => "Apps — maiores consumidores",
        "logs.crashes" => "Registos de crash",
        "logs.panics" => "Registos de panic (hardware)",
        "memory" => "Memória",
        "os.version" => "Versão do sistema operativo",
        "perf.battery" => "Autonomia sob stress",
        "perf.current" => "Corrente sob stress",
        "perf.session" => "Sessão de perfil",
        "perf.thermal" => "Temperatura sob stress",
        "perf.throttle" => "Throttling de CPU",
        "perf.usb" => "Ligação USB — perfil",
        "perf.workload" => "Stress no aparelho",
        "power.charge" => "Carregamento",
        "power.resistance" => "Resistência de carga",
        "power.session" => "Sessão de potência",
        "power.temp" => "Temperatura em carga",
        "power.thermal" => "Aquecimento — célula vs SoC",
        "scan" => "Diagnóstico",
        "service.delivery" => "Entrega ao cliente",
        "service.quote.screen" => "Orçamento — ecrã",
        "service.quote.port" => "Orçamento — porta de carga",
        "service.quote.battery" => "Orçamento — bateria",
        "security.accounts" => "Contas no aparelho",
        "security.audit.accessibility" => "Auditoria de apps — acessibilidade",
        "security.audit.disabled" => "Auditoria de apps — apps desativadas",
        "security.audit.installpackages" => "Auditoria de apps — instalação de APKs",
        "security.audit.permissions" => "Auditoria de apps — permissões sensíveis",
        "security.audit.sideload" => "Auditoria de apps — origem dos installs",
        "security.audit.verifier" => "Auditoria de apps — verificação (Play Protect)",
        "security.bootloader" => "Bootloader",
        "security.build" => "Build do sistema",
        "security.crypto" => "Encriptação",
        "security.findmy" => "Find My iPhone",
        "security.mdm" => "Gestão MDM",
        "security.oemunlock" => "Desbloqueio OEM",
        "security.password" => "Código de bloqueio",
        "security.root" => "Root / jailbreak",
        "security.selinux" => "SELinux",
        "security.warranty" => "Bit de garantia (Knox)",
        "sensors" => "Sensores",
        "sensor.accel" => "Acelerómetro",
        "sensor.gyro" => "Giroscópio",
        "sensor.light" => "Sensor de luz ambiente",
        "sensor.multitouch" => "Multi-toque",
        "sensor.orient" => "Sensor de orientação",
        "sensor.vibrate" => "Motor de vibração",
        "sensor.speaker" => "Altifalante",
        "sensor.earpiece" => "Auricular",
        "sensor.mic" => "Microfone",
        "logs.thermal" => "Panics — thermalmonitord (flex/sensor térmico)",
        "battery.swap" => "Bateria — troca detectada no histórico",
        "storage" => "Armazenamento",
        "storage.wear" => "Armazenamento — desgaste (NAND)",
        "suggest.parts" => "Peças prováveis",
        "test.screen" => "Ecrã — teste visual",
        "test.touch" => "Toque — teste funcional",
        "test.edges" => "Toque — zonas de borda",
        "test.camera_front" => "Câmara frontal — teste no telefone",
        "test.camera_back" => "Câmara traseira — teste no telefone",
        "test.gpu" => "GPU — stress WebGL",
        "test.gps" => "Localização — geolocalização (GPS/Wi-Fi)",
        "test.brightness" => "Brilho — API do ecrã",
        "test.touchrate" => "Toque — taxa de amostragem",
        "usb.stability" => "Ligação USB — estabilidade",
        _ => key,
    };

    /// <summary>Estado legível para o cliente — sem jargão.</summary>
    private static string ClientStatus(string status) => status switch
    {
        "pass" => "OK",
        "warn" => "Atenção",
        "fail" => "Problema",
        "skipped" => "Não verificado",
        "unavailable" => "Não aplicável",
        _ => "Info",
    };

    /// <summary>
    /// Vista cliente do mesmo relatório — tema claro, grau e veredicto em
    /// destaque, checklist físico e fotos. Sem chaves técnicas nem logs:
    /// é o papel que sai com o cliente, não a grelha da bancada.
    /// </summary>
    public sealed record ClientDisclosure(bool Serial = false, bool Notes = false,
        bool Photos = false, bool Restricted = false);

    // Only measurements intended for customer delivery are included by default.
    private static bool IsPublicClientCheck(string key) =>
        key is "battery.capacity" or "battery.health" or "battery.cycles" or "battery.level"
            or "battery.temperature" or "battery.temp" or "battery.voltage"
            or "display.resolution" or "display.refresh" or "storage.total"
            or "storage.free" or "cpu.arch";

    // O cliente precisa de ver o resultado do toque e dos sensores. O valor livre
    // e o detalhe ficam de fora, mesmo que o operador tenha escrito dados pessoais.
    private static bool IsClientStatusOnly(string key) => key is
        "test.touch" or "test.screen" or "test.edges" or "test.touchrate"
        or "test.camera_front" or "test.camera_back" or "checklist.screen_visual"
        or "sensor.accel" or "sensor.gyro" or "sensor.light" or "sensor.multitouch"
        or "sensor.orient" or "sensor.vibrate" or "sensor.speaker" or "sensor.earpiece" or "sensor.mic";

    public static string ToClientHtml(DeviceReport r) =>
        ToClientHtml(r, new ClientDisclosure(true, true, true, true));

    public static string ToClientHtml(DeviceReport r, ClientDisclosure disclosure)
    {
        var sensitive = CloudSensitiveValues(r).ToArray();
        string e(string? s)
        {
            if (!disclosure.Restricted || !disclosure.Serial)
            {
                if (!disclosure.Serial && s is not null)
                    foreach (var value in sensitive.Where(v => !string.IsNullOrWhiteSpace(v) && v!.Length >= 3))
                        s = s.Replace(value!, "[omitido]", StringComparison.OrdinalIgnoreCase);
                s = Redactor.RedactText(s, sensitive);
            }
            return System.Net.WebUtility.HtmlEncode(s ?? "");
        }
        var model = string.IsNullOrWhiteSpace(r.Device.MarketingName)
            ? r.Device.Model
            : r.Device.MarketingName;
        var grade = r.Results.TryGetValue("grade.overall", out var g) ? g : null;
        var parts = r.Results.TryGetValue("suggest.parts", out var p) ? p.Value : null;

        var sb = new StringBuilder();
        sb.AppendLine("""
        <!DOCTYPE html><html lang="pt"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Relatório do equipamento</title><style>
        body{font-family:'Segoe UI',Arial,sans-serif;color:#1a1a1a;max-width:720px;margin:2em auto;padding:0 1.5em}
        h1{font-size:1.3em;border-bottom:2px solid #1a1a1a;padding-bottom:.4em}
        .meta{color:#555;font-size:.85em;margin-bottom:1.5em}
        .grade{border:2px solid #1a1a1a;padding:1em 1.2em;margin-bottom:1.5em}
        .grade .letter{font-size:2.4em;font-weight:bold}
        .grade .verdict{font-size:1em;margin-top:.4em}
        .grade-a{border-color:#1a7a1a;color:#1a7a1a}
        .grade-b{border-color:#9a6a00;color:#9a6a00}
        .grade-c{border-color:#b06a00;color:#b06a00}
        .grade-d{border-color:#b00;color:#b00}
        .verdict{color:#333}
        h2{font-size:.9em;text-transform:uppercase;letter-spacing:.06em;color:#444;border-bottom:1px solid #999;padding-bottom:.3em;margin:1.6em 0 .6em}
        table{width:100%;border-collapse:collapse;font-size:.9em}
        td,th{border:1px solid #bbb;padding:.35em .6em;text-align:left}
        th{background:#eee}
        .ok{color:#1a7a1a}.attention{color:#9a6a00}.problem{color:#b00;font-weight:bold}.unknown{color:#888}
        .photos img{width:220px;max-width:100%;margin:4px;border:1px solid #ccc}
        body{line-height:1.5;color:#14223d;overflow-wrap:anywhere}
        th{background:#edf3ff}td,th{border-color:#d6e0ef}
        @media screen and (max-width:540px){body{margin:1em auto;padding:0 12px}td,th{font-size:.92em;padding:.35em}table{table-layout:fixed}}
        .footer{margin-top:2.5em;font-size:.75em;color:#777;border-top:1px solid #ccc;padding-top:.8em}
        @media print{body{margin:0;max-width:none}@page{margin:15mm}}
        </style></head><body>
        """);

        sb.AppendLine("<h1>Relatório do equipamento</h1>");
        sb.AppendLine($"<div class=\"meta\">{e(r.Device.Brand)} {e(model)} — " +
            $"{(disclosure.Serial ? $"s/n {System.Net.WebUtility.HtmlEncode(r.Device.Serial)} — " : "")}inspecionado {r.CollectedAt:dd-MM-yyyy HH:mm}</div>");

        if (grade is not null)
        {
            var cls = $"grade-{SafeCssToken(grade.Value, "d")}";
            sb.AppendLine($"<div class=\"grade {cls}\"><span class=\"letter\">Grau {e(grade.Value)}</span>" +
                $"<div class=\"verdict\">{e(disclosure.Restricted ? grade.Detail : null)}</div></div>");
        }

        if (disclosure.Restricted && parts is not null)
            sb.AppendLine($"<p><b>Peças prováveis para reparação:</b> {e(parts)}</p>");

        // Saúde do aparelho — o número de vitrine vai proeminente; as linhas
        // health.* ficam fora da tabela (são derivadas, não verificações).
        if (r.Results.TryGetValue("health.score", out var health) && health.Status != "skipped")
            sb.AppendLine($"<p><b>Saúde do aparelho:</b> {e(health.Value)}{(disclosure.Restricted ? " — " + e(health.Detail) : "")}</p>");

        // Verificações relevantes para o cliente — agrupadas por estado.
        var shown = r.Results
            .Where(kv => (disclosure.Restricted || IsPublicClientCheck(kv.Key) || IsClientStatusOnly(kv.Key))
                      && !kv.Key.StartsWith("logs.", StringComparison.Ordinal)
                      && !kv.Key.StartsWith("grade.", StringComparison.Ordinal)
                      && !kv.Key.StartsWith("suggest.", StringComparison.Ordinal)
                      && !kv.Key.StartsWith("health.", StringComparison.Ordinal)
                      && kv.Key is not "identity.fingerprint" and not "security.selinux"
                             and not "security.build" and not "security.crypto"
                             and not "identity.iccid" and not "identity.partno"
                             and not "identity.regmodel" and not "identity.region"
                             // meta-dado do atendimento — os itens tpl.* já
                             // aparecem com os rótulos do serviço
                             and not "service.template")
            .OrderBy(kv => kv.Key)
            .ToList();
        if (shown.Count > 0)
        {
            sb.AppendLine("<h2>O que verificámos</h2>" +
                "<table><tr><th>Verificação</th><th>Resultado</th><th>Observação</th></tr>");
            foreach (var (key, c) in shown)
            {
                var cls = c.Status switch
                {
                    "pass" => "ok",
                    "warn" => "attention",
                    "fail" => "problem",
                    _ => "unknown",
                };
                var obs = !disclosure.Restricted && IsClientStatusOnly(key) ? "" :
                    string.Join(" — ", new[] { c.Value, disclosure.Restricted ? c.Detail : null }
                    .Where(s => !string.IsNullOrWhiteSpace(s)));
                sb.AppendLine($"<tr><td>{e(FriendlyLabel(key))}</td>" +
                    $"<td class=\"{cls}\">{ClientStatus(c.Status)}</td><td>{e(obs)}</td></tr>");
            }
            sb.AppendLine("</table>");
        }

        if (disclosure.Restricted) AppendClientMaintenance(sb, r, e);

        if (disclosure.Notes && !string.IsNullOrWhiteSpace(r.Notes))
            sb.AppendLine($"<h2>Notas do técnico</h2><p>{e(r.Notes)}</p>");

        if (disclosure.Photos && r.PhotoPaths.Count > 0)
        {
            var (imgs, ilegiveis) = FotosEmbutidas(r);
            if (imgs.Length > 0)
                sb.AppendLine($"<h2>Fotos</h2><div class=\"photos\">{imgs}</div>");
            // Uma foto em falta também conta: `continue` calava-a, e num
            // relatório de seguradora a prova que desaparece sem rasto é pior
            // do que a prova ausente.
            if (ilegiveis > 0)
                sb.AppendLine($"<p class=\"note\">{ilegiveis} foto(s) do levantamento não puderam ser incluídas — o ficheiro não estava legível.</p>");
        }

        sb.AppendLine("<div class=\"footer\">Inspeção realizada por OficinaOS Diag na data indicada. " +
            "Este documento descreve o estado observado do equipamento — não substitui garantia " +
            "nem certificação oficial.</div></body></html>");
        return ReportIntegrity.Marcar(sb.ToString());
    }

    private static string InsuranceStatus(string status) => status switch
    {
        "pass" => "Conforme",
        "warn" => "A verificar",
        "fail" => "Anomalia detetada",
        "skipped" => "Não verificado",
        "unavailable" => "Não aplicável",
        _ => "Observado",
    };

    /// <summary>
    /// Relatório formal A4 para seguradora — estado do equipamento, dano
    /// reportado, estimativa e carimbo da loja. Imprime → PDF no browser.
    /// </summary>
    public static string ToInsuranceHtml(DeviceReport r, InsuranceForm f)
    {
        var e = (string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
        var model = string.IsNullOrWhiteSpace(r.Device.MarketingName)
            ? r.Device.Model
            : $"{r.Device.MarketingName} ({r.Device.Model})";
        var shopLine = string.Join(" — ", new[]
        {
            f.ShopNif is null ? null : $"NIF {f.ShopNif}",
            f.ShopAddress,
            f.ShopPhone,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var serialTag = (r.Device.Serial ?? "dev").ToUpperInvariant();
        var docRef = $"SEG-{r.CollectedAt:yyyyMMdd}-{serialTag[..Math.Min(6, serialTag.Length)]}";

        var sb = new StringBuilder();
        sb.AppendLine("""
        <!DOCTYPE html><html lang="pt"><head><meta charset="utf-8">
        <title>Relatório técnico para seguradora</title><style>
        body{font-family:'Segoe UI',Arial,sans-serif;color:#1a1a1a;max-width:800px;margin:2em auto;padding:0 2em}
        .shop{border-bottom:3px double #1a1a1a;padding-bottom:.8em}
        .shop h1{font-size:1.5em;margin:0}
        .shop .contact{color:#444;font-size:.85em;margin-top:.3em}
        .doctitle{display:flex;justify-content:space-between;align-items:baseline;margin:1.2em 0 .6em}
        .doctitle h2{font-size:1.15em;margin:0;letter-spacing:.02em}
        .doctitle .ref{color:#666;font-size:.8em;font-family:Consolas,monospace}
        .subtitle{color:#555;font-size:.85em;margin-bottom:1.4em}
        h3{font-size:.8em;text-transform:uppercase;letter-spacing:.08em;color:#444;border-bottom:1px solid #999;padding-bottom:.3em;margin:1.8em 0 .7em}
        .kv{width:100%;border-collapse:collapse}
        .kv td{padding:.25em .4em;font-size:.92em;vertical-align:top}
        .kv td:first-child{color:#555;width:38%}
        .damage{background:#fafafa;border:1px solid #ccc;padding:.8em;font-size:.95em;white-space:pre-wrap}
        table.checks{width:100%;border-collapse:collapse;font-size:.82em}
        table.checks th{background:#eee;text-align:left}
        table.checks td,table.checks th{border:1px solid #bbb;padding:.35em .6em}
        .st-pass{color:#1a7a1a}.st-warn{color:#9a6a00}.st-fail{color:#b00;font-weight:bold}.st-skip{color:#888}
        .sign{margin-top:4em;display:flex;justify-content:space-between;font-size:.85em}
        .sign .line{border-top:1px solid #1a1a1a;width:45%;padding-top:.4em}
        .legal{margin-top:2em;font-size:.72em;color:#666;border-top:1px solid #ccc;padding-top:.8em}
        @media print{body{margin:0;max-width:none}@page{margin:15mm}}
        </style></head><body>
        """);

        sb.AppendLine($"<div class=\"shop\"><h1>{e(f.ShopName)}</h1>" +
            (string.IsNullOrWhiteSpace(shopLine) ? "" : $"<div class=\"contact\">{e(shopLine)}</div>") +
            "</div>");
        sb.AppendLine($"<div class=\"doctitle\"><h2>Relatório técnico de avaria</h2>" +
            $"<span class=\"ref\">{e(docRef)}</span></div>");
        sb.AppendLine("<div class=\"subtitle\">Documento emitido a pedido do segurado para efeitos de participação de sinistro.</div>");

        sb.AppendLine("<h3>Segurado</h3><table class=\"kv\">" +
            $"<tr><td>Nome</td><td>{e(f.InsuredName)}</td></tr>" +
            (f.Insurer is null ? "" : $"<tr><td>Seguradora</td><td>{e(f.Insurer)}</td></tr>") +
            (f.PolicyNo is null ? "" : $"<tr><td>Apólice / Sinistro</td><td>{e(f.PolicyNo)}</td></tr>") +
            "</table>");

        sb.AppendLine("<h3>Equipamento inspecionado</h3><table class=\"kv\">" +
            $"<tr><td>Marca / Modelo</td><td>{e(r.Device.Brand)} {e(model)}</td></tr>" +
            $"<tr><td>Sistema operativo</td><td>{e(r.Device.Os)} {e(r.Device.OsVersion)}</td></tr>" +
            $"<tr><td>Nº de série / IMEI</td><td>{e(r.Device.Serial)}</td></tr>" +
            $"<tr><td>Data da inspeção</td><td>{r.CollectedAt:dd-MM-yyyy HH:mm}</td></tr>" +
            "</table>");

        sb.AppendLine($"<h3>Dano reportado</h3><div class=\"damage\">{e(f.DamageDescription)}</div>");

        if (r.Results.Count > 0)
        {
            sb.AppendLine("<h3>Verificações técnicas</h3>" +
                "<table class=\"checks\"><tr><th>Verificação</th><th>Estado</th><th>Observação</th></tr>");
            // health.* é score derivado de marketing — não é verificação
            // técnica e não entra num documento formal de sinistro.
            foreach (var (key, c) in r.Results
                .Where(kv => !kv.Key.StartsWith("health.", StringComparison.Ordinal))
                .OrderBy(kv => kv.Key))
            {
                var obs = string.Join(" — ", new[] { c.Value, c.Detail }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var cls = c.Status switch
                {
                    "pass" => "st-pass",
                    "warn" => "st-warn",
                    "fail" => "st-fail",
                    _ => "st-skip",
                };
                sb.AppendLine($"<tr><td>{e(FriendlyLabel(key))}</td>" +
                    $"<td class=\"{cls}\">{InsuranceStatus(c.Status)}</td>" +
                    $"<td>{e(obs)}</td></tr>");
            }
            sb.AppendLine("</table>");
        }

        if (f.RepairEstimate is not null || f.EstimatedCost is not null)
        {
            sb.AppendLine("<h3>Estimativa de reparação</h3><table class=\"kv\">" +
                (f.RepairEstimate is null ? "" : $"<tr><td>Reparação proposta</td><td>{e(f.RepairEstimate)}</td></tr>") +
                (f.EstimatedCost is null ? "" : $"<tr><td>Custo estimado</td><td>{e(f.EstimatedCost)} €</td></tr>") +
                "</table>");
        }

        sb.AppendLine("<div class=\"sign\">" +
            $"<div class=\"line\">Local e data<br>{e(f.ShopAddress ?? "")}<br>{r.CollectedAt:dd-MM-yyyy}</div>" +
            $"<div class=\"line\">O técnico<br>{e(f.Technician ?? "")}</div>" +
            "</div>");

        sb.AppendLine("<div class=\"legal\">Relatório gerado a partir de verificações técnicas automatizadas " +
            "(OficinaOS Diag) complementadas por inspeção do técnico responsável. Descreve o estado " +
            "do equipamento observado à data da inspeção.</div>");
        sb.AppendLine("</body></html>");
        return ReportIntegrity.Marcar(sb.ToString());
    }
}
