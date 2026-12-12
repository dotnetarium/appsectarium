using static Appsectarium.TemplateDocument;
using static Appsectarium.RazorPosition;

namespace Appsectarium;

internal static class Razor
{
    private const string Prefix = "csharp-razor-";
    private const string Markup = "csharp-blazor-markupstring-raw-output", LiteralMarkup = "csharp-blazor-literal-markupstring-control";
    private const string JsonControl = Prefix + "javascript-json-serialization-control";
    private sealed record Rules(string Sink, string Literal);
    private static readonly Dictionary<RazorPosition, Rules> Outputs = new()
    {
        [Text] = new(Prefix + "html-raw-output", Prefix + "literal-raw-output-control"),
        [HtmlAttribute] = new(Prefix + "attribute-raw-output", Prefix + "literal-attribute-raw-output-control"),
        [Url] = new(Prefix + "url-attribute-raw-output", Prefix + "literal-url-raw-output-control"),
        [ScriptString] = new(Prefix + "javascript-string-raw-output", Prefix + "literal-javascript-string-raw-output-control"),
        [ScriptCode] = new(Prefix + "javascript-code-raw-output", Prefix + "literal-javascript-code-raw-output-control"),
        [Complex] = new(Prefix + "complex-attribute-raw-output-review", Prefix + "literal-complex-attribute-raw-output-control")
    };
    private static readonly Dictionary<(RazorPosition, string), string> Controls = new()
    {
        [(Text, "html")] = Prefix + "html-text-encoding-control",
        [(HtmlAttribute, "html")] = Prefix + "attribute-encoding-control",
        [(ScriptString, "javascript")] = Prefix + "javascript-string-encoding-control",
        [(Url, "html")] = Prefix + "url-attribute-html-encoding-control",
        [(Url, "url-component")] = Prefix + "url-component-encoding-observation"
    };
    public static readonly string[] RuleIds = [.. Outputs.Values.SelectMany(r => new[] { r.Sink, r.Literal }),
        .. Controls.Values, JsonControl, Markup, LiteralMarkup];

    internal const string FixedTextProof = "fixed_razor_string_expression";
    internal const string ScriptStringProof = "default_javascript_encoder_quoted_string";
    internal const string ScriptListProof = "default_javascript_encoder_quoted_list";
    internal static RazorPosition? PositionFor(string? rule)
    {
        if (rule?.StartsWith(Prefix, StringComparison.Ordinal) == true)
            foreach (var (position, rules) in Outputs)
                if (rules.Sink == rule) return position;
        return null;
    }

    internal static bool Compatible(RazorPosition position, string rule) =>
        rule == JsonControl ? position == ScriptCode : Controls.Any(c => c.Key.Item1 == position && c.Value == rule);

    private static OperandFact[] OutputFacts(TemplateDocument doc, Slice argument, RazorContext output,
        string expression, bool fixedText, string? encoder, string? serializer, string? model, string? scriptEncoder)
    {
        var site = doc.Locate(argument);
        List<OperandFact> facts = [new("html", "output_context", site, output.Detail, ["verify_render_context"])];
        if (fixedText)
            facts.Add(new("html", "operand_boundary", site, expression, [FixedTextProof]));
        else if (scriptEncoder != null)
            facts.Add(new("html", "operand_boundary", site, expression,
                [output.Position == ScriptCode ? ScriptListProof : ScriptStringProof, scriptEncoder]));
        else if ((serializer ?? encoder) is {} helper)
            facts.Add(new("html", "encoding_call", site, $"{helper}:{expression[..expression.IndexOf('(')].Trim()}:{output.Detail}",
                ["callable_identity", "options", "final_transformation"]));
        else if (model != null && expression.StartsWith("Model.", StringComparison.Ordinal) && expression.Length > 6 &&
            expression[6..].All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            facts.Add(new("html", "local_operand_origin", site, model + expression[5..], ["model_binding", "writer_identity"]));
        return [.. facts];
    }

    public static void Collect(TemplateDocument doc, RazorScriptEncoders encoders)
    {
        RazorBindings? bindings = null;
        Dictionary<int, string>? scriptLists = null;
        foreach (bool markup in new[] { false, true })
        {
            string marker = markup ? "@(" : "@Html.Raw";
            var context = new RazorMarkupContext(doc.Text);
            int consumed = 0;
            foreach (int start in doc.Markers(marker, "@*", "*@"))
            {
                if (start < consumed || start > 0 && doc.Text[start - 1] == '@') continue;
                int open = start + (markup ? 1 : marker.Length);
                while (open < doc.Text.Length && AsciiSpace(doc.Text[open])) open++;
                if (open >= doc.Text.Length || doc.Text[open] != '(') continue;
                int close = RazorBindings.Close(doc.Text, open);
                if (close < 0) continue;
                var argument = doc.Trim(open + 1, close);
                if (markup)
                {
                    consumed = close + 1;
                    if (MarkupValue(doc, argument) is not {} value) continue;
                    argument = value;
                }
                if (argument.Start == argument.End) continue;
                consumed = close + 1;
                string expression = doc.Value(argument);
                var output = context.At(start);
                bool single = false;
                bool fixedStrings = !markup && RazorBindings.FixedStrings(expression, out single);
                bool literal = markup ? Literal(expression.Trim()) : fixedStrings && single;
                bool fixedText = fixedStrings && !single && output.Position == Text;
                var binding = !literal && !fixedText && expression.Contains('(')
                    ? (bindings ??= new(doc.Text)).Identify(expression, !markup && output.Position == ScriptCode) : default;
                string? scriptEncoder = !markup && context.CompleteScriptString(start, consumed)
                    ? encoders.Resolve(doc, expression) : null;
                if (scriptEncoder != null) binding = ("javascript", null);
                else if (!markup && output.Position == ScriptCode && expression.StartsWith("string.Join(", StringComparison.Ordinal))
                    scriptEncoder = (scriptLists ??= RazorScriptLists.Find(doc, encoders)).GetValueOrDefault(start);
                if (!markup && expression.StartsWith("Model.", StringComparison.Ordinal)) bindings ??= new(doc.Text);
                var tags = Tags(output, literal || fixedText, binding.Encoder);
                if (markup) tags.Add("blazor-markupstring");
                var rules = Outputs[output.Position];
                string rule = (markup, literal) switch { (true, true) => LiteralMarkup, (true, false) => Markup,
                    (false, true) => rules.Literal, _ => rules.Sink };
                var range = new Slice(start, consumed);
                string engine = !markup && output.Position == Text ? "mehscan razor-escape-hatch 1" : "mehscan razor-escape-hatch 2";
                var facts = markup || literal ? null : OutputFacts(doc, argument, output, expression, fixedText,
                    binding.Encoder, binding.Serializer, bindings?.DeclaredModel, scriptEncoder);
                var sink = doc.Add(range, argument, rule, literal ? "validation" : "sink", "html_output", "html", tags, engine, facts: facts);
                if (markup || literal) continue;
                if (binding.Encoder is {} encoder && Controls.TryGetValue((output.Position, encoder), out var control))
                {
                    List<string> evidenceTags = output.Position switch
                    {
                        Url => [encoder == "html" ? "attribute-encoding-control-present" : "url-component-encoding-only",
                            "url-scheme-validation-unresolved", "recommendation:review-url-policy"],
                        HtmlAttribute when output.Delimiter == default => ["encoding-context-unresolved", "recommendation:review-output-context"],
                        ScriptString when output.Delimiter == '`' => ["encoding-context-unresolved", "recommendation:review-output-context"],
                        _ => ["context-matched-encoder", "recommendation:control-present"]
                    };
                    evidenceTags.AddRange(["aspnet-core", "razor", output.Tag, "encoder:" + encoder]);
                    doc.Add(range, argument, control, "validation", "html_encoding", "encoded_value", evidenceTags,
                        "mehscan razor-escape-hatch 2", [sink.Id]);
                }
                if (binding.Serializer is {} serializer)
                    doc.Add(range, argument, JsonControl, "validation", "html_encoding", "encoded_value",
                        ["aspnet-core", "razor", output.Tag, "json-serializer:" + serializer, "json-serialization",
                            "recommendation:control-present"], "mehscan razor-escape-hatch 2", [sink.Id]);
            }
        }
    }

    private static Slice? MarkupValue(TemplateDocument doc, Slice expression)
    {
        var text = doc.Text.AsSpan(expression.Start, expression.End - expression.Start);
        const string cast = "(MarkupString)";
        if (text.StartsWith(cast, StringComparison.Ordinal)) return doc.Trim(expression.Start + cast.Length, expression.End);
        foreach (var prefix in new[] { "new MarkupString(", "new Microsoft.AspNetCore.Components.MarkupString(" })
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                int open = expression.Start + prefix.Length - 1;
                if (RazorBindings.Close(doc.Text, open) == expression.End - 1) return doc.Trim(open + 1, expression.End - 1);
            }
        return null;
    }

    private static List<string> Tags(RazorContext ctx, bool literal, string? encoder)
    {
        List<string> tags = ["aspnet-core", "razor", "explicit-raw-html",
            literal ? "trusted-literal" : "stored-content-provenance-unresolved",
            literal ? "recommendation:control-present" : "recommendation:review-data-provenance"];
        if (ctx.Position == Text)
        {
            if (encoder != null && encoder != "html") tags.Add("wrong-context-encoder:" + encoder);
            return tags;
        }
        tags.Add(ctx.Tag);
        if (ctx.Attribute != null) tags.Add("attribute:" + ctx.Attribute);
        if (literal) return tags;
        switch (ctx.Position)
        {
            case Url: tags.Add("url-scheme-validation-unresolved"); break;
            case ScriptCode: tags.Add("javascript-value-shape-unresolved"); break;
            case Complex: tags.AddRange(["encoding-context-unresolved", "recommendation:review-output-context"]); return tags;
        }
        if (encoder != null && !Controls.ContainsKey((ctx.Position, encoder))) tags.Add("wrong-context-encoder:" + encoder);
        return tags;
    }
}
