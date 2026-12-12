using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private static string? RazorFact(JsonObject entry, string kind) =>
        Str(Objects(entry["operand_facts"] ?? entry["context"]?["operand_facts"])
            .FirstOrDefault(f => Str(f["kind"]) == kind)?["value"]);

    // A neighboring validation can describe a different output even on the same line.
    internal static bool RazorControlFor(JsonObject anchor, JsonObject control, RazorPosition position) =>
        Str(control["kind"]) == "validation" && Str(control["capability"]) == "html_encoding" &&
        Words(control, "related_evidence").SequenceEqual([Str(anchor["id"])!]) &&
        Razor.Compatible(position, Str(control["rule_id"])!) &&
        Tagged(control, new RazorContext(position).Tag) &&
        JsonNode.DeepEquals(anchor["location"], control["location"]) &&
        anchor["captures"]?["html"] is {} operand && JsonNode.DeepEquals(operand, control["captures"]?["encoded_value"]);

    private sealed partial class JobRenderer
    {
        private sealed record RazorReview(string Title, string Question, string Fact);

        private static RazorReview RazorQuestion(JsonObject anchor, RazorPosition position, JsonObject[] items)
        {
            string? detail = RazorFact(anchor, "output_context");
            bool unquoted = detail?.EndsWith(":unquoted", StringComparison.Ordinal) == true;
            bool template = detail == "javascript-template";
            var control = items.FirstOrDefault(e => e != anchor && RazorControlFor(anchor, e, position));
            string? encoding = control == null ? null : Words(control, "tags")
                .FirstOrDefault(t => t.StartsWith("encoder:", StringComparison.Ordinal) || t.StartsWith("json-serializer:", StringComparison.Ordinal));
            string? attribute = Words(anchor, "tags").FirstOrDefault(t => t.StartsWith("attribute:", StringComparison.Ordinal))?[10..];
            string operand = CaptureText(anchor, "html")!;
            (string context, string check) = position switch
            {
                RazorPosition.Text when encoding != null => ("HTML text",
                    "Does the observed encoder cover the entire value through the final HTML text write, with no later decoding?"),
                RazorPosition.Text => ("HTML text",
                    "What produces this markup, and which control makes the final value suitable for HTML text?"),
                RazorPosition.HtmlAttribute when unquoted => ("unquoted attribute",
                    $"What keeps the value inside the unquoted `{attribute}` attribute, including whitespace and delimiters?"),
                RazorPosition.HtmlAttribute => ("HTML attribute",
                    $"Is `{attribute}` an ordinary quoted attribute, and does encoding preserve its delimiters through the final write?"),
                RazorPosition.Url => ("URL attribute",
                    $"Which policy permits the final URL scheme and destination in `{attribute}`, and how are the URL components and attribute delimiters encoded?"),
                RazorPosition.ScriptString when template => ("JavaScript template literal",
                    "How does the final value preserve template delimiters, interpolation boundaries and the surrounding script element?"),
                RazorPosition.ScriptString => ("JavaScript string",
                    "Does the final transformation preserve the JavaScript string delimiters and the enclosing script element?"),
                RazorPosition.ScriptCode when encoding != null => ("JSON in script",
                    "Do the effective serializer settings preserve a complete JSON value in this script position and the enclosing HTML element?"),
                RazorPosition.ScriptCode => ("JavaScript code",
                    "What fixes the expected JavaScript value shape and preserves the enclosing script element?"),
                _ => ("nested attribute context",
                    $"Which syntax does `{attribute}` interpret after HTML parsing, and how is the value protected for both contexts?")
            };
            string fact = $"Razor renders `{operand}` in {context}.";
            if (encoding != null) fact += $" The scanner observed `{encoding}` on this exact expression. Its effective behavior needs verification.";
            else if (Words(anchor, "tags").Any(t => t.StartsWith("wrong-context-encoder:", StringComparison.Ordinal)))
                fact += " The observed encoder targets a different output context.";
            return new($"Review Razor {context} output", check, fact);
        }
    }
}
