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
using OficinaDiag.Presentation;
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
    private static void AppendClientMaintenance(StringBuilder sb, DeviceReport r, ClientStrings cs, Func<string?, string> e)
    {
        var m = r.Maintenance;
        if (m is null || (m.Actions.Count == 0 && m.Deltas.Count == 0)) return;

        sb.AppendLine($"<h2>{e(cs.MaintenanceTitle)}</h2>");
        if (m.Actions.Count > 0)
        {
            sb.AppendLine($"<table><tr><th>{e(cs.ColAction)}</th><th>{e(cs.ColStatus)}</th></tr>");
            foreach (var a in m.Actions)
            {
                var (cls, txt) = ClientMaintenanceStatus(a.Status, cs);
                var detail = string.IsNullOrWhiteSpace(a.Detail) ? "" : $" — {a.Detail}";
                sb.AppendLine($"<tr><td>{e(a.LabelPt)}{e(detail)}</td>" +
                    $"<td class=\"{cls}\">{e(txt)}</td></tr>");
            }
            sb.AppendLine("</table>");
        }
        if (m.Deltas.Count > 0)
        {
            sb.AppendLine($"<table><tr><th>{e(cs.ColMetric)}</th><th>{e(cs.ColBefore)}</th><th>{e(cs.ColAfter)}</th><th>{e(cs.ColDelta)}</th></tr>");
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

    private static (string CssClass, string Label) ClientMaintenanceStatus(string status, ClientStrings cs) => status switch
    {
        "ok" => ("ok", cs.MaintDone),
        "partial" => ("attention", cs.MaintPartial),
        "fail" => ("problem", cs.MaintFailed),
        _ => ("unknown", cs.MaintSkipped),
    };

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
        sb.AppendLine($"<div class=\"meta\">{System.Net.WebUtility.HtmlEncode(DeviceNames.FullWithModelCode(r.Device))} — " +
            $"{System.Net.WebUtility.HtmlEncode(r.Device.Os)} {System.Net.WebUtility.HtmlEncode(r.Device.OsVersion)} — " +
            $"s/n {System.Net.WebUtility.HtmlEncode(r.Device.Serial)}<br>" +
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
        <div class="meta">{{System.Net.WebUtility.HtmlEncode(DeviceNames.FullWithModelCode(r.Device))}} — {{System.Net.WebUtility.HtmlEncode(r.Device.Os)}} {{System.Net.WebUtility.HtmlEncode(r.Device.OsVersion)}} — s/n {{System.Net.WebUtility.HtmlEncode(r.Device.Serial)}}<br>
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
        "thermal.status" => "Aviso de calor do Android",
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

    private sealed record ClientStrings(
        string HtmlLang,
        string Title,
        string SerialPrefix,
        string InspectedPrefix,
        string GradePrefix,
        string PartsLabel,
        string HealthLabel,
        string ComparisonTitle,
        string ColCheck,
        string ColBefore,
        string ColNow,
        string ColStatus,
        string ChecksTitle,
        string ColResult,
        string ColObservation,
        string MaintenanceTitle,
        string ColAction,
        string ColMetric,
        string ColAfter,
        string ColDelta,
        string MaintDone,
        string MaintPartial,
        string MaintFailed,
        string MaintSkipped,
        string NotesTitle,
        string PhotosTitle,
        string UnreadablePhotosFormat,
        string RedactedToken,
        string Footer,
        string StatusOk,
        string StatusWarn,
        string StatusFail,
        string StatusSkipped,
        string StatusUnavailable,
        string StatusInfo,
        string VerdictVerified,
        string VerdictImproved,
        string VerdictPersistent,
        string VerdictWorsened,
        string VerdictRetestNeeded,
        string VerdictNoComparison,
        string VerdictUnchanged);

    private static string NormalizeClientLang(string? lang)
    {
        var raw = (lang ?? L10n.Current).Trim().ToLowerInvariant();
        if (raw.StartsWith("en", StringComparison.Ordinal)) return "en";
        if (raw.StartsWith("es", StringComparison.Ordinal)) return "es";
        if (raw.StartsWith("fr", StringComparison.Ordinal)) return "fr";
        return "pt";
    }

    private static ClientStrings ClientStringsFor(string lang) => lang switch
    {
        "en" => new(
            HtmlLang: "en",
            Title: "Device report",
            SerialPrefix: "S/N",
            InspectedPrefix: "inspected",
            GradePrefix: "Grade",
            PartsLabel: "Likely repair parts:",
            HealthLabel: "Device health:",
            ComparisonTitle: "Before and now",
            ColCheck: "Check",
            ColBefore: "Before",
            ColNow: "Now",
            ColStatus: "Status",
            ChecksTitle: "What we checked",
            ColResult: "Result",
            ColObservation: "Observation",
            MaintenanceTitle: "Maintenance performed",
            ColAction: "Action",
            ColMetric: "Measurement",
            ColAfter: "After",
            ColDelta: "Change",
            MaintDone: "Done",
            MaintPartial: "Partial",
            MaintFailed: "Failed",
            MaintSkipped: "Not applied",
            NotesTitle: "Technician notes",
            PhotosTitle: "Photos",
            UnreadablePhotosFormat: "{0} photo(s) from the inspection could not be included — the file was not readable.",
            RedactedToken: "[omitted]",
            Footer: "Inspection performed with OficinaOS Diag on the date shown. This document describes the observed condition of the device — it does not replace a warranty or official certification.",
            StatusOk: "OK",
            StatusWarn: "Attention",
            StatusFail: "Issue",
            StatusSkipped: "Not checked",
            StatusUnavailable: "Not applicable",
            StatusInfo: "Info",
            VerdictVerified: "Verified",
            VerdictImproved: "Partial improvement",
            VerdictPersistent: "Issue persists",
            VerdictWorsened: "Worsened",
            VerdictRetestNeeded: "Retest needed",
            VerdictNoComparison: "No comparison",
            VerdictUnchanged: "Unchanged"),
        "es" => new(
            HtmlLang: "es",
            Title: "Informe del equipo",
            SerialPrefix: "n.º serie",
            InspectedPrefix: "inspeccionado",
            GradePrefix: "Grado",
            PartsLabel: "Piezas probables de reparación:",
            HealthLabel: "Salud del equipo:",
            ComparisonTitle: "Antes y ahora",
            ColCheck: "Verificación",
            ColBefore: "Antes",
            ColNow: "Ahora",
            ColStatus: "Estado",
            ChecksTitle: "Qué revisamos",
            ColResult: "Resultado",
            ColObservation: "Observación",
            MaintenanceTitle: "Mantenimiento realizado",
            ColAction: "Acción",
            ColMetric: "Medición",
            ColAfter: "Después",
            ColDelta: "Variación",
            MaintDone: "Hecho",
            MaintPartial: "Parcial",
            MaintFailed: "No fue posible",
            MaintSkipped: "No aplicado",
            NotesTitle: "Notas del técnico",
            PhotosTitle: "Fotos",
            UnreadablePhotosFormat: "{0} foto(s) de la inspección no pudieron incluirse — el archivo no era legible.",
            RedactedToken: "[omitido]",
            Footer: "Inspección realizada con OficinaOS Diag en la fecha indicada. Este documento describe el estado observado del equipo — no sustituye garantía ni certificación oficial.",
            StatusOk: "OK",
            StatusWarn: "Atención",
            StatusFail: "Problema",
            StatusSkipped: "No verificado",
            StatusUnavailable: "No aplicable",
            StatusInfo: "Info",
            VerdictVerified: "Resultado verificado",
            VerdictImproved: "Mejora parcial",
            VerdictPersistent: "El fallo persiste",
            VerdictWorsened: "Empeoramiento",
            VerdictRetestNeeded: "Falta repetir la prueba",
            VerdictNoComparison: "Sin comparación",
            VerdictUnchanged: "Sin cambios"),
        "fr" => new(
            HtmlLang: "fr",
            Title: "Rapport de l'appareil",
            SerialPrefix: "n° série",
            InspectedPrefix: "inspecté le",
            GradePrefix: "Note",
            PartsLabel: "Pièces probables à remplacer :",
            HealthLabel: "Santé de l'appareil :",
            ComparisonTitle: "Avant et maintenant",
            ColCheck: "Vérification",
            ColBefore: "Avant",
            ColNow: "Maintenant",
            ColStatus: "État",
            ChecksTitle: "Ce que nous avons vérifié",
            ColResult: "Résultat",
            ColObservation: "Observation",
            MaintenanceTitle: "Maintenance effectuée",
            ColAction: "Action",
            ColMetric: "Mesure",
            ColAfter: "Après",
            ColDelta: "Variation",
            MaintDone: "Effectué",
            MaintPartial: "Partiel",
            MaintFailed: "Échec",
            MaintSkipped: "Non appliqué",
            NotesTitle: "Notes du technicien",
            PhotosTitle: "Photos",
            UnreadablePhotosFormat: "{0} photo(s) de l'inspection n'ont pas pu être incluses — le fichier était illisible.",
            RedactedToken: "[omis]",
            Footer: "Inspection réalisée avec OficinaOS Diag à la date indiquée. Ce document décrit l'état observé de l'appareil — il ne remplace ni une garantie ni une certification officielle.",
            StatusOk: "OK",
            StatusWarn: "Attention",
            StatusFail: "Problème",
            StatusSkipped: "Non vérifié",
            StatusUnavailable: "Sans objet",
            StatusInfo: "Info",
            VerdictVerified: "Résultat vérifié",
            VerdictImproved: "Amélioration partielle",
            VerdictPersistent: "Le défaut persiste",
            VerdictWorsened: "Aggravation",
            VerdictRetestNeeded: "Test à répéter",
            VerdictNoComparison: "Sans comparaison",
            VerdictUnchanged: "Inchangé"),
        _ => new(
            HtmlLang: "pt-PT",
            Title: "Relatório do equipamento",
            SerialPrefix: "s/n",
            InspectedPrefix: "inspecionado",
            GradePrefix: "Grau",
            PartsLabel: "Peças prováveis para reparação:",
            HealthLabel: "Saúde do aparelho:",
            ComparisonTitle: "Antes e agora",
            ColCheck: "Verificação",
            ColBefore: "Anterior",
            ColNow: "Agora",
            ColStatus: "Estado",
            ChecksTitle: "O que verificámos",
            ColResult: "Resultado",
            ColObservation: "Observação",
            MaintenanceTitle: "Manutenção realizada",
            ColAction: "Ação",
            ColMetric: "Medição",
            ColAfter: "Depois",
            ColDelta: "Variação",
            MaintDone: "Feito",
            MaintPartial: "Parcial",
            MaintFailed: "Não foi possível",
            MaintSkipped: "Não aplicado",
            NotesTitle: "Notas do técnico",
            PhotosTitle: "Fotos",
            UnreadablePhotosFormat: "{0} foto(s) do levantamento não puderam ser incluídas — o ficheiro não estava legível.",
            RedactedToken: "[omitido]",
            Footer: "Inspeção realizada por OficinaOS Diag na data indicada. Este documento descreve o estado observado do equipamento — não substitui garantia nem certificação oficial.",
            StatusOk: "OK",
            StatusWarn: "Atenção",
            StatusFail: "Problema",
            StatusSkipped: "Não verificado",
            StatusUnavailable: "Não aplicável",
            StatusInfo: "Info",
            VerdictVerified: "Resultado verificado",
            VerdictImproved: "Melhoria parcial",
            VerdictPersistent: "A falha mantém-se",
            VerdictWorsened: "Agravamento",
            VerdictRetestNeeded: "Falta repetir o teste",
            VerdictNoComparison: "Sem comparação",
            VerdictUnchanged: "Sem alteração"),
    };

    /// <summary>Estado legível para o cliente — sem jargão, localizado.</summary>
    private static string ClientStatus(string status, ClientStrings cs) => status switch
    {
        "pass" => cs.StatusOk,
        "warn" => cs.StatusWarn,
        "fail" => cs.StatusFail,
        "skipped" => cs.StatusSkipped,
        "unavailable" => cs.StatusUnavailable,
        _ => cs.StatusInfo,
    };

    private static string ClientStatusKind(string status) => status switch
    {
        "pass" => "ok",
        "warn" => "attention",
        "fail" => "problem",
        _ => "unknown",
    };

    private static (string Label, string Kind) ComparisonVerdict(DeliveryVerdict verdict, ClientStrings cs) => verdict switch
    {
        DeliveryVerdict.Verified => (cs.VerdictVerified, "ok"),
        DeliveryVerdict.Improved => (cs.VerdictImproved, "ok"),
        DeliveryVerdict.Persistent => (cs.VerdictPersistent, "attention"),
        DeliveryVerdict.RetestNeeded => (cs.VerdictRetestNeeded, "attention"),
        DeliveryVerdict.Worsened => (cs.VerdictWorsened, "problem"),
        DeliveryVerdict.NoComparison => (cs.VerdictNoComparison, "unknown"),
        _ => (cs.VerdictUnchanged, "unknown"),
    };

    private static string ComparisonRowLabel(DeliveryRow row, string lang)
    {
        if (row.TestKey is not null)
            return ClientFriendlyLabel(row.TestKey, lang);
        return (row.LabelKey, lang) switch
        {
            ("delivery.row.screen", "en") => "Screen",
            ("delivery.row.screen", "es") => "Pantalla",
            ("delivery.row.screen", "fr") => "Écran",
            ("delivery.row.screen", _) => "Ecrã",
            ("delivery.row.temperature", "en") => "Temperature",
            ("delivery.row.temperature", "es") => "Temperatura",
            ("delivery.row.temperature", "fr") => "Température",
            ("delivery.row.temperature", _) => "Temperatura",
            ("delivery.row.battery", "en") => "Battery",
            ("delivery.row.battery", "es") => "Batería",
            ("delivery.row.battery", "fr") => "Batterie",
            ("delivery.row.battery", _) => "Bateria",
            ("delivery.row.tests", "en") => "Tests",
            ("delivery.row.tests", "es") => "Pruebas",
            ("delivery.row.tests", "fr") => "Tests",
            ("delivery.row.tests", _) => "Testes",
            _ => L10n.T(row.LabelKey),
        };
    }

    /// <summary>Rótulo localizado da verificação para o relatório entregue ao cliente.</summary>
    private static string ClientFriendlyLabel(string key, string lang)
    {
        if (lang == "pt") return FriendlyLabel(key);
        return (key, lang) switch
        {
            ("battery.capacity", "en") => "Battery — capacity",
            ("battery.capacity", "es") => "Batería — capacidad",
            ("battery.capacity", "fr") => "Batterie — capacité",
            ("battery.capacity_learned", "en") => "Battery — estimated capacity",
            ("battery.capacity_learned", "es") => "Batería — capacidad estimada",
            ("battery.capacity_learned", "fr") => "Batterie — capacité estimée",
            ("battery.cycles", "en") => "Battery — cycles",
            ("battery.cycles", "es") => "Batería — ciclos",
            ("battery.cycles", "fr") => "Batterie — cycles",
            ("battery.health", "en") => "Battery — health",
            ("battery.health", "es") => "Batería — salud",
            ("battery.health", "fr") => "Batterie — état de santé",
            ("battery.level", "en") => "Battery — charge level",
            ("battery.level", "es") => "Batería — nivel de carga",
            ("battery.level", "fr") => "Batterie — niveau",
            ("battery.temp" or "battery.temperature", "en") => "Battery — temperature",
            ("battery.temp" or "battery.temperature", "es") => "Batería — temperatura",
            ("battery.temp" or "battery.temperature", "fr") => "Batterie — température",
            ("battery.voltage", "en") => "Battery — voltage",
            ("battery.voltage", "es") => "Batería — voltaje",
            ("battery.voltage", "fr") => "Batterie — tension",
            ("display" or "screen.specs", "en") => "Screen",
            ("display" or "screen.specs", "es") => "Pantalla",
            ("display" or "screen.specs", "fr") => "Écran",
            ("display.resolution", "en") => "Screen — resolution",
            ("display.resolution", "es") => "Pantalla — resolución",
            ("display.resolution", "fr") => "Écran — résolution",
            ("display.refresh", "en") => "Screen — refresh rate",
            ("display.refresh", "es") => "Pantalla — tasa de refresco",
            ("display.refresh", "fr") => "Écran — taux de rafraîchissement",
            ("storage" or "storage.total", "en") => "Storage",
            ("storage" or "storage.total", "es") => "Almacenamiento",
            ("storage" or "storage.total", "fr") => "Stockage",
            ("storage.free", "en") => "Storage — free space",
            ("storage.free", "es") => "Almacenamiento — espacio libre",
            ("storage.free", "fr") => "Stockage — espace libre",
            ("cpu.arch", "en") => "Processor architecture",
            ("cpu.arch", "es") => "Arquitectura del procesador",
            ("cpu.arch", "fr") => "Architecture du processeur",
            ("memory", "en") => "Memory",
            ("memory", "es") => "Memoria",
            ("memory", "fr") => "Mémoire",
            ("os.version", "en") => "Operating system version",
            ("os.version", "es") => "Versión del sistema operativo",
            ("os.version", "fr") => "Version du système",
            ("test.screen", "en") => "Screen — visual check",
            ("test.screen", "es") => "Pantalla — prueba visual",
            ("test.screen", "fr") => "Écran — test visuel",
            ("test.touch", "en") => "Touch — functional test",
            ("test.touch", "es") => "Táctil — prueba funcional",
            ("test.touch", "fr") => "Tactile — test fonctionnel",
            ("test.edges", "en") => "Touch — screen edges",
            ("test.edges", "es") => "Táctil — bordes de pantalla",
            ("test.edges", "fr") => "Tactile — bords de l'écran",
            ("test.touchrate", "en") => "Touch — sampling rate",
            ("test.touchrate", "es") => "Táctil — tasa de muestreo",
            ("test.touchrate", "fr") => "Tactile — fréquence d'échantillonnage",
            ("test.camera_front", "en") => "Front camera — on-device test",
            ("test.camera_front", "es") => "Cámara frontal — prueba en equipo",
            ("test.camera_front", "fr") => "Caméra frontale — test sur l'appareil",
            ("test.camera_back", "en") => "Rear camera — on-device test",
            ("test.camera_back", "es") => "Cámara trasera — prueba en equipo",
            ("test.camera_back", "fr") => "Caméra arrière — test sur l'appareil",
            ("test.gpu", "en") => "GPU — WebGL stress",
            ("test.gpu", "es") => "GPU — estrés WebGL",
            ("test.gpu", "fr") => "GPU — stress WebGL",
            ("test.gps", "en") => "Location — geolocation (GPS/Wi-Fi)",
            ("test.gps", "es") => "Ubicación — geolocalización (GPS/Wi-Fi)",
            ("test.gps", "fr") => "Localisation — géolocalisation (GPS/Wi-Fi)",
            ("test.brightness", "en") => "Brightness — display API",
            ("test.brightness", "es") => "Brillo — API de pantalla",
            ("test.brightness", "fr") => "Luminosité — API d'écran",
            ("sensor.accel", "en") => "Accelerometer",
            ("sensor.accel", "es") => "Acelerómetro",
            ("sensor.accel", "fr") => "Accéléromètre",
            ("sensor.gyro", "en") => "Gyroscope",
            ("sensor.gyro", "es") => "Giroscopio",
            ("sensor.gyro", "fr") => "Gyroscope",
            ("sensor.light", "en") => "Ambient light sensor",
            ("sensor.light", "es") => "Sensor de luz ambiental",
            ("sensor.light", "fr") => "Capteur de lumière ambiante",
            ("sensor.multitouch", "en") => "Multi-touch",
            ("sensor.multitouch", "es") => "Multitáctil",
            ("sensor.multitouch", "fr") => "Multi-tactile",
            ("sensor.orient", "en") => "Orientation sensor",
            ("sensor.orient", "es") => "Sensor de orientación",
            ("sensor.orient", "fr") => "Capteur d'orientation",
            ("sensor.vibrate", "en") => "Vibration motor",
            ("sensor.vibrate", "es") => "Motor de vibración",
            ("sensor.vibrate", "fr") => "Moteur de vibration",
            ("sensor.speaker", "en") => "Loudspeaker",
            ("sensor.speaker", "es") => "Altavoz",
            ("sensor.speaker", "fr") => "Haut-parleur",
            ("sensor.earpiece", "en") => "Earpiece",
            ("sensor.earpiece", "es") => "Auricular",
            ("sensor.earpiece", "fr") => "Écouteur",
            ("sensor.mic", "en") => "Microphone",
            ("sensor.mic", "es") => "Micrófono",
            ("sensor.mic", "fr") => "Microphone",
            ("checklist.screen_visual", "en") => "Physical inspection — screen",
            ("checklist.screen_visual", "es") => "Inspección física — pantalla",
            ("checklist.screen_visual", "fr") => "Inspection physique — écran",
            ("checklist.frame", "en") => "Physical inspection — frame / body",
            ("checklist.frame", "es") => "Inspección física — marco / chasis",
            ("checklist.frame", "fr") => "Inspection physique — cadre / châssis",
            ("checklist.backglass", "en") => "Physical inspection — back glass",
            ("checklist.backglass", "es") => "Inspección física — cristal trasero",
            ("checklist.backglass", "fr") => "Inspection physique — vitre arrière",
            ("checklist.buttons", "en") => "Physical inspection — buttons",
            ("checklist.buttons", "es") => "Inspección física — botones",
            ("checklist.buttons", "fr") => "Inspection physique — boutons",
            ("checklist.sim_tray", "en") => "Physical inspection — SIM tray",
            ("checklist.sim_tray", "es") => "Inspección física — bandeja SIM",
            ("checklist.sim_tray", "fr") => "Inspection physique — tiroir SIM",
            ("checklist.charge_port", "en") => "Physical inspection — charging port",
            ("checklist.charge_port", "es") => "Inspección física — puerto de carga",
            ("checklist.charge_port", "fr") => "Inspection physique — port de charge",
            ("checklist.cameras", "en") => "Physical inspection — cameras",
            ("checklist.cameras", "es") => "Inspección física — cámaras",
            ("checklist.cameras", "fr") => "Inspection physique — caméras",
            ("checklist.liquid", "en") => "Physical inspection — liquid / moisture signs",
            ("checklist.liquid", "es") => "Inspección física — signos de líquido / humedad",
            ("checklist.liquid", "fr") => "Inspection physique — traces de liquide / humidité",
            ("checklist.biometrics", "en") => "Physical inspection — biometrics",
            ("checklist.biometrics", "es") => "Inspección física — biometría",
            ("checklist.biometrics", "fr") => "Inspection physique — biométrie",
            ("checklist.speaker", "en") => "Physical inspection — loudspeaker",
            ("checklist.speaker", "es") => "Inspección física — altavoz",
            ("checklist.speaker", "fr") => "Inspection physique — haut-parleur",
            ("checklist.earpiece", "en") => "Physical inspection — earpiece",
            ("checklist.earpiece", "es") => "Inspección física — auricular",
            ("checklist.earpiece", "fr") => "Inspection physique — écouteur",
            ("checklist.mic", "en") => "Physical inspection — microphone",
            ("checklist.mic", "es") => "Inspección física — micrófono",
            ("checklist.mic", "fr") => "Inspection physique — microphone",
            ("power.charge", "en") => "Charging",
            ("power.charge", "es") => "Carga",
            ("power.charge", "fr") => "Charge",
            ("power.thermal", "en") => "Heating — cell vs SoC",
            ("power.thermal", "es") => "Calentamiento — celda vs SoC",
            ("power.thermal", "fr") => "Chauffe — cellule vs SoC",
            ("thermal.status", "en") => "Android heat warning",
            ("thermal.status", "es") => "Aviso de calor de Android",
            ("thermal.status", "fr") => "Alerte de chaleur d'Android",
            ("perf.thermal", "en") => "Temperature under stress",
            ("perf.thermal", "es") => "Temperatura bajo estrés",
            ("perf.thermal", "fr") => "Température sous stress",
            ("usb.stability", "en") => "USB connection — stability",
            ("usb.stability", "es") => "Conexión USB — estabilidad",
            ("usb.stability", "fr") => "Connexion USB — stabilité",
            _ => FriendlyLabel(key),
        };
    }

    /// <summary>
    /// Vista cliente do mesmo relatório — tema claro, grau e veredicto em
    /// destaque, comparação Antes vs Agora, checklist físico e fotos.
    /// Sem chaves técnicas nem logs: é o papel que sai com o cliente.
    /// </summary>
    public sealed record ClientDisclosure(bool Serial = false, bool Notes = false,
        bool Photos = false, bool Restricted = false);

    /// <summary>Linha filtrada e redigida para a pré-visualização nativa do relatório do cliente.</summary>
    public sealed record ClientPreviewCheck(string Label, string StatusLabel, string StatusKind, string Observation);

    /// <summary>Linha da comparação Antes vs Agora já localizada e redigida.</summary>
    public sealed record ClientPreviewComparisonRow(string Label, string Before, string Now, string VerdictLabel, string StatusKind);

    /// <summary>Ação de manutenção resumida para a pré-visualização nativa.</summary>
    public sealed record ClientPreviewMaintenanceAction(string Label, string StatusLabel, string StatusKind);

    /// <summary>Delta de manutenção resumido para a pré-visualização nativa.</summary>
    public sealed record ClientPreviewMaintenanceDelta(string Label, string Before, string After, string Delta, string StatusKind);

    /// <summary>Modelo estruturado do relatório do cliente — partilhado entre a pré-visualização WPF e o HTML.</summary>
    public sealed record ClientPreviewData(
        string Title,
        string Model,
        string? Serial,
        string MetaLine,
        string? GradeLetter,
        string? GradeLabel,
        string? GradeVerdict,
        string? PartsLabel,
        string? PartsValue,
        string? HealthLabel,
        string? HealthValue,
        string? ComparisonTitle,
        string? ComparisonSubtitle,
        IReadOnlyList<ClientPreviewComparisonRow> ComparisonRows,
        string ChecksTitle,
        IReadOnlyList<ClientPreviewCheck> Checks,
        string? MaintenanceTitle,
        IReadOnlyList<ClientPreviewMaintenanceAction> MaintenanceActions,
        IReadOnlyList<ClientPreviewMaintenanceDelta> MaintenanceDeltas,
        string? NotesTitle,
        string? Notes,
        int ReadablePhotos,
        int UnreadablePhotos,
        string? UnreadablePhotosMessage,
        string Footer);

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

    private static string SanitizeClientText(string? s, ClientDisclosure disclosure, string?[] sensitive, string redactedToken)
    {
        if (s is null) return "";
        if (!disclosure.Restricted || !disclosure.Serial)
        {
            if (!disclosure.Serial)
                foreach (var value in sensitive.Where(v => !string.IsNullOrWhiteSpace(v) && v!.Length >= 3))
                    s = s.Replace(value!, redactedToken, StringComparison.OrdinalIgnoreCase);
            s = Redactor.RedactText(s, sensitive);
        }
        return s ?? "";
    }

    private static List<KeyValuePair<string, CheckResult>> SelectClientChecks(DeviceReport r, ClientDisclosure disclosure) =>
        r.Results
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

    /// <summary>Constrói a representação estruturada e redigida do relatório do cliente (usada pela pré-visualização WPF).</summary>
    public static ClientPreviewData BuildClientPreview(
        DeviceReport r,
        ClientDisclosure disclosure,
        DeliveryPlan? comparison = null,
        string? lang = null)
    {
        var resolvedLang = NormalizeClientLang(lang);
        var cs = ClientStringsFor(resolvedLang);
        var sensitive = CloudSensitiveValues(r).ToArray();
        string clean(string? s) => SanitizeClientText(s, disclosure, sensitive, cs.RedactedToken);

        var model = clean(DeviceNames.Full(r.Device));
        var serial = disclosure.Serial && !string.IsNullOrWhiteSpace(r.Device.Serial) ? r.Device.Serial : null;
        var metaLine = $"{model} — {(serial is not null ? $"{cs.SerialPrefix} {serial} — " : "")}{cs.InspectedPrefix} {r.CollectedAt:dd-MM-yyyy HH:mm}";

        var grade = r.Results.TryGetValue("grade.overall", out var g) ? g : null;
        var parts = disclosure.Restricted && r.Results.TryGetValue("suggest.parts", out var p) && !string.IsNullOrWhiteSpace(p.Value)
            ? clean(p.Value) : null;
        string? healthValue = null;
        if (r.Results.TryGetValue("health.score", out var health) && health.Status != "skipped")
        {
            var hv = clean(health.Value);
            healthValue = disclosure.Restricted && !string.IsNullOrWhiteSpace(health.Detail)
                ? $"{hv} — {clean(health.Detail)}"
                : hv;
        }

        var comparisonRows = new List<ClientPreviewComparisonRow>();
        string? comparisonSubtitle = null;
        if (comparison is { HasPrevious: true, Rows.Count: > 0 })
        {
            comparisonSubtitle = comparison.PreviousAt is { } prevAt
                ? $"{prevAt:dd-MM-yyyy HH:mm} → {comparison.CurrentAt:dd-MM-yyyy HH:mm}"
                : null;
            foreach (var row in comparison.Rows)
            {
                var (verdictLabel, verdictKind) = ComparisonVerdict(row.Verdict, cs);
                comparisonRows.Add(new ClientPreviewComparisonRow(
                    ComparisonRowLabel(row, resolvedLang),
                    clean(row.Before),
                    clean(row.Now),
                    verdictLabel,
                    verdictKind));
            }
        }

        var checks = new List<ClientPreviewCheck>();
        foreach (var (key, c) in SelectClientChecks(r, disclosure))
        {
            var obs = !disclosure.Restricted && IsClientStatusOnly(key) ? "" :
                string.Join("; ", new[]
                {
                    DeviceValueText.Simple(key, c.Value),
                    disclosure.Restricted ? DeviceValueText.Detail(key, c.Detail) : null,
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
            checks.Add(new ClientPreviewCheck(
                clean(ClientFriendlyLabel(key, resolvedLang)),
                ClientStatus(c.Status, cs),
                ClientStatusKind(c.Status),
                clean(obs)));
        }

        var maintActions = new List<ClientPreviewMaintenanceAction>();
        var maintDeltas = new List<ClientPreviewMaintenanceDelta>();
        if (disclosure.Restricted && r.Maintenance is { } m)
        {
            foreach (var a in m.Actions)
            {
                var (kind, txt) = ClientMaintenanceStatus(a.Status, cs);
                var detail = string.IsNullOrWhiteSpace(a.Detail) ? "" : $" — {a.Detail}";
                maintActions.Add(new ClientPreviewMaintenanceAction(clean(a.LabelPt + detail), txt, kind));
            }
            foreach (var d in m.Deltas)
            {
                var (cls, arrow) = DeltaStyle(d);
                var kind = cls switch { "pass" => "ok", "fail" => "problem", _ => "unknown" };
                maintDeltas.Add(new ClientPreviewMaintenanceDelta(
                    clean(d.LabelPt),
                    clean(d.Before ?? "—"),
                    clean(d.After ?? "—"),
                    $"{arrow} {clean(d.Delta ?? "—")}".Trim(),
                    kind));
            }
        }

        var readablePhotos = 0;
        var unreadablePhotos = 0;
        if (disclosure.Photos)
        {
            foreach (var path in r.PhotoPaths)
            {
                if (File.Exists(path)) readablePhotos++;
                else unreadablePhotos++;
            }
        }

        return new ClientPreviewData(
            Title: cs.Title,
            Model: model,
            Serial: serial,
            MetaLine: metaLine,
            GradeLetter: grade?.Value,
            GradeLabel: grade is not null ? $"{cs.GradePrefix} {clean(grade.Value)}" : null,
            GradeVerdict: grade is not null && disclosure.Restricted && !string.IsNullOrWhiteSpace(grade.Detail)
                ? clean(grade.Detail) : null,
            PartsLabel: parts is not null ? cs.PartsLabel : null,
            PartsValue: parts,
            HealthLabel: healthValue is not null ? cs.HealthLabel : null,
            HealthValue: healthValue,
            ComparisonTitle: comparisonRows.Count > 0 ? cs.ComparisonTitle : null,
            ComparisonSubtitle: comparisonSubtitle,
            ComparisonRows: comparisonRows,
            ChecksTitle: cs.ChecksTitle,
            Checks: checks,
            MaintenanceTitle: maintActions.Count > 0 || maintDeltas.Count > 0 ? cs.MaintenanceTitle : null,
            MaintenanceActions: maintActions,
            MaintenanceDeltas: maintDeltas,
            NotesTitle: disclosure.Notes && !string.IsNullOrWhiteSpace(r.Notes) ? cs.NotesTitle : null,
            Notes: disclosure.Notes && !string.IsNullOrWhiteSpace(r.Notes) ? clean(r.Notes) : null,
            ReadablePhotos: readablePhotos,
            UnreadablePhotos: unreadablePhotos,
            UnreadablePhotosMessage: unreadablePhotos > 0
                ? string.Format(CultureInfo.InvariantCulture, cs.UnreadablePhotosFormat, unreadablePhotos)
                : null,
            Footer: cs.Footer);
    }

    public static string ToClientHtml(DeviceReport r) =>
        ToClientHtml(r, new ClientDisclosure(true, true, true, true), comparison: null, lang: null);

    public static string ToClientHtml(
        DeviceReport r,
        ClientDisclosure disclosure,
        DeliveryPlan? comparison = null,
        string? lang = null)
    {
        var resolvedLang = NormalizeClientLang(lang);
        var cs = ClientStringsFor(resolvedLang);
        var sensitive = CloudSensitiveValues(r).ToArray();
        string e(string? s) =>
            System.Net.WebUtility.HtmlEncode(SanitizeClientText(s, disclosure, sensitive, cs.RedactedToken));

        var model = DeviceNames.Full(r.Device);
        var grade = r.Results.TryGetValue("grade.overall", out var g) ? g : null;
        var parts = r.Results.TryGetValue("suggest.parts", out var p) ? p.Value : null;

        var sb = new StringBuilder();
        sb.AppendLine($"<!DOCTYPE html><html lang=\"{cs.HtmlLang}\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine($"<title>{System.Net.WebUtility.HtmlEncode(cs.Title)}</title><style>");
        sb.AppendLine("""
        body{font-family:'Segoe UI',Arial,sans-serif;color:#1a1a1a;max-width:720px;margin:2em auto;padding:0 1.5em}
        h1{font-size:1.3em;border-bottom:2px solid #1a1a1a;padding-bottom:.4em}
        .meta,.compare-meta{color:#555;font-size:.85em;margin-bottom:1.5em}
        .compare-meta{margin:-.2em 0 .7em}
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

        sb.AppendLine($"<h1>{System.Net.WebUtility.HtmlEncode(cs.Title)}</h1>");
        sb.AppendLine($"<div class=\"meta\">{e(model)} — " +
            $"{(disclosure.Serial ? $"{System.Net.WebUtility.HtmlEncode(cs.SerialPrefix)} {System.Net.WebUtility.HtmlEncode(r.Device.Serial)} — " : "")}{System.Net.WebUtility.HtmlEncode(cs.InspectedPrefix)} {r.CollectedAt:dd-MM-yyyy HH:mm}</div>");

        if (grade is not null)
        {
            var cls = $"grade-{SafeCssToken(grade.Value, "d")}";
            sb.AppendLine($"<div class=\"grade {cls}\"><span class=\"letter\">{System.Net.WebUtility.HtmlEncode(cs.GradePrefix)} {e(grade.Value)}</span>" +
                $"<div class=\"verdict\">{e(disclosure.Restricted ? grade.Detail : null)}</div></div>");
        }

        if (disclosure.Restricted && parts is not null)
            sb.AppendLine($"<p><b>{System.Net.WebUtility.HtmlEncode(cs.PartsLabel)}</b> {e(parts)}</p>");

        // Saúde do aparelho — o número de vitrine vai proeminente; as linhas
        // health.* ficam fora da tabela (são derivadas, não verificações).
        if (r.Results.TryGetValue("health.score", out var health) && health.Status != "skipped")
            sb.AppendLine($"<p><b>{System.Net.WebUtility.HtmlEncode(cs.HealthLabel)}</b> {e(health.Value)}{(disclosure.Restricted ? " — " + e(health.Detail) : "")}</p>");

        // Comparação Antes vs Agora (DeliveryPlanner) — mostra o progresso de reparação.
        if (comparison is { HasPrevious: true, Rows.Count: > 0 })
        {
            sb.AppendLine($"<h2>{System.Net.WebUtility.HtmlEncode(cs.ComparisonTitle)}</h2>");
            if (comparison.PreviousAt is { } prevAt)
                sb.AppendLine($"<p class=\"compare-meta\">{prevAt:dd-MM-yyyy HH:mm} → {comparison.CurrentAt:dd-MM-yyyy HH:mm}</p>");
            sb.AppendLine($"<table><tr><th>{System.Net.WebUtility.HtmlEncode(cs.ColCheck)}</th>" +
                $"<th>{System.Net.WebUtility.HtmlEncode(cs.ColBefore)}</th>" +
                $"<th>{System.Net.WebUtility.HtmlEncode(cs.ColNow)}</th>" +
                $"<th>{System.Net.WebUtility.HtmlEncode(cs.ColStatus)}</th></tr>");
            foreach (var row in comparison.Rows)
            {
                var (verdictLabel, verdictCls) = ComparisonVerdict(row.Verdict, cs);
                sb.AppendLine($"<tr><td>{e(ComparisonRowLabel(row, resolvedLang))}</td>" +
                    $"<td>{e(row.Before)}</td><td>{e(row.Now)}</td>" +
                    $"<td class=\"{verdictCls}\">{System.Net.WebUtility.HtmlEncode(verdictLabel)}</td></tr>");
            }
            sb.AppendLine("</table>");
        }

        // Verificações relevantes para o cliente — agrupadas por estado.
        var shown = SelectClientChecks(r, disclosure);
        if (shown.Count > 0)
        {
            sb.AppendLine($"<h2>{System.Net.WebUtility.HtmlEncode(cs.ChecksTitle)}</h2>" +
                $"<table><tr><th>{System.Net.WebUtility.HtmlEncode(cs.ColCheck)}</th>" +
                $"<th>{System.Net.WebUtility.HtmlEncode(cs.ColResult)}</th>" +
                $"<th>{System.Net.WebUtility.HtmlEncode(cs.ColObservation)}</th></tr>");
            foreach (var (key, c) in shown)
            {
                var cls = ClientStatusKind(c.Status);
                var obs = !disclosure.Restricted && IsClientStatusOnly(key) ? "" :
                    string.Join("; ", new[]
                    {
                        DeviceValueText.Simple(key, c.Value),
                        disclosure.Restricted ? DeviceValueText.Detail(key, c.Detail) : null,
                    }.Where(s => !string.IsNullOrWhiteSpace(s)));
                sb.AppendLine($"<tr><td>{e(ClientFriendlyLabel(key, resolvedLang))}</td>" +
                    $"<td class=\"{cls}\">{System.Net.WebUtility.HtmlEncode(ClientStatus(c.Status, cs))}</td><td>{e(obs)}</td></tr>");
            }
            sb.AppendLine("</table>");
        }

        if (disclosure.Restricted) AppendClientMaintenance(sb, r, cs, e);

        if (disclosure.Notes && !string.IsNullOrWhiteSpace(r.Notes))
            sb.AppendLine($"<h2>{System.Net.WebUtility.HtmlEncode(cs.NotesTitle)}</h2><p>{e(r.Notes)}</p>");

        if (disclosure.Photos && r.PhotoPaths.Count > 0)
        {
            var (imgs, ilegiveis) = FotosEmbutidas(r);
            if (imgs.Length > 0)
                sb.AppendLine($"<h2>{System.Net.WebUtility.HtmlEncode(cs.PhotosTitle)}</h2><div class=\"photos\">{imgs}</div>");
            // Uma foto em falta também conta: `continue` calava-a, e num
            // relatório de seguradora a prova que desaparece sem rasto é pior
            // do que a prova ausente.
            if (ilegiveis > 0)
            {
                var msg = string.Format(CultureInfo.InvariantCulture, cs.UnreadablePhotosFormat, ilegiveis);
                sb.AppendLine($"<p class=\"note\">{System.Net.WebUtility.HtmlEncode(msg)}</p>");
            }
        }

        sb.AppendLine($"<div class=\"footer\">{System.Net.WebUtility.HtmlEncode(cs.Footer)}</div></body></html>");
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
        var model = DeviceNames.Full(r.Device);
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
            $"<tr><td>Marca / Modelo</td><td>{e(model)}</td></tr>" +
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
                var obs = string.Join("; ", new[]
                {
                    DeviceValueText.Simple(key, c.Value),
                    DeviceValueText.Detail(key, c.Detail),
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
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
