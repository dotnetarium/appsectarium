using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private static string? RazorFact(JsonObject entry, string kind) =>
        Str(Objects(entry["operand_facts"] ?? entry["context"]?["operand_facts"])
            .FirstOrDefault(f => Str(f["kind"]) == kind)?["value"]);

    [GeneratedRegex(@"(?:[:<,]\s*(?:[\w.]+\.)?I?UrlHelper(?:Factory)?\b\s*[,>{(]|\bUrl\s*(?:=>|\{))", RegexOptions.CultureInvariant)]
    private static partial Regex UrlHelperReplacement();

    private static bool CustomUrlHelper(SourceFile file)
    {
        try
        {
            var bytes = SourceText.ReadBytes(file, scanInput: true);
            return (bytes.AsSpan().IndexOf("UrlHelper"u8) >= 0 || bytes.AsSpan().IndexOf("RazorPage"u8) >= 0) &&
                UrlHelperReplacement().IsMatch(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    [GeneratedRegex(@"\bUrl\b(?!\.)", RegexOptions.CultureInvariant)]
    private static partial Regex LocalUrlName();

    private static bool RouteLiteral(string s) => s.Length > 2 && s[0] == '"' && s[^1] == '"' &&
        s[1..^1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    // Only set review priority. The arguments do not establish which helper
    // runs, the final URL or the encoding of the surrounding JavaScript string.
    private static bool RazorRouteHint(JsonObject anchor, string path, Func<string, SourceText> source,
        Lazy<RazorViewScope> scope, Lazy<RazorRouteValues> values, out bool scalar)
    {
        scalar = false;
        if (!path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) || RazorFact(anchor, "output_context") != "javascript-string" ||
            CaptureText(anchor, "html") is not {} expression || !expression.EndsWith(')')) return false;
        bool action = expression.StartsWith("Url.Action(", StringComparison.Ordinal);
        if (!action && !expression.StartsWith("Url.RouteUrl(", StringComparison.Ordinal)) return false;
        int names = action ? 2 : 1;
        string[] args = expression[(expression.IndexOf('(') + 1)..^1].Split(',', names + 1, StringSplitOptions.TrimEntries);
        if (args.Length < names || !RouteLiteral(args[0]) || action && !RouteLiteral(args[1])) return false;
        scalar = args.Length > names && args[^1] != "null";
        if (scalar && (!args[^1].StartsWith("new {", StringComparison.Ordinal) || !args[^1].EndsWith('}') ||
            !args[^1].Contains("Model.", StringComparison.Ordinal))) return false;

        var bytes = source(path).Bytes;
        int start = checked((int)(ulong)anchor["location"]!["start"]!["byte_offset"]!);
        int end = checked((int)(ulong)anchor["location"]!["end"]!["byte_offset"]!);
        if (start < 1 || end <= start || end >= bytes.Length || bytes[start - 1] != bytes[end]) return false;
        string text = Encoding.UTF8.GetString(bytes);
        var context = new RazorMarkupContext(text);
        int offset = Encoding.UTF8.GetCharCount(bytes.AsSpan(0, start));
        context.At(offset);
        if (!context.CompleteScriptString(offset, offset + Encoding.UTF8.GetCharCount(bytes.AsSpan(start, end - start)))) return false;
        if (LocalUrlName().IsMatch(text) || scope.Value.IsShadowed(path)) return false;
        if (scope.Value.Imports(path).Any(i => i.Source == null || LocalUrlName().IsMatch(i.Source))) return false;
        return !scalar || values.Value.Matches(path, text, args[^1][5..^1]);
    }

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
