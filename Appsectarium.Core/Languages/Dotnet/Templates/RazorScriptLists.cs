using System.Text;
using System.Text.RegularExpressions;
using AstGrep;

namespace Appsectarium;

// Only close complete array contents. The encoder protects one quoted element,
// while the surrounding punctuation and every separator must be fixed.
internal static partial class RazorScriptLists
{
    [GeneratedRegex(@"@(?:functions|code)\b|@using\s+@?List\s*=|\b(?:class|struct|record|interface)\s+@?List\b", RegexOptions.CultureInvariant)]
    private static partial Regex Shadow();
    internal static bool MayShadow(string text) => Shadow().IsMatch(text);

    [GeneratedRegex(@"\G\s*var\s+([A-Za-z_]\w*)\s*=\s*new\s+List<string>\s*\(\s*\)\s*;", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\b[A-Za-z_]\w*\b(?!\s*\.)", RegexOptions.CultureInvariant)]
    private static partial Regex BareIdentifier();

    [GeneratedRegex(@"^string\.Join\(\s*""[ \t]*,[ \t]*""\s*,\s*(?<list>[A-Za-z_]\w*)\.Select\(\s*(?<item>[A-Za-z_]\w*)\s*=>\s*\$""[ \t]*'\{(?<encode>(?:global::System\.Text\.Encodings\.Web\.)?JavaScriptEncoder\.Default\.Encode\(\k<item>\))\}'[ \t]*""\s*\)\s*\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Projection();

    [GeneratedRegex(@"\G<script(?:\s+asp-location=""(?:Head|Footer)"")?\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Script();

    private static HashSet<string> StringLists(string text)
    {
        // Only declarations at the start of the first top-level code block.
        // Never infer the receiver type from a property or a later assignment.
        var names = new HashSet<string>(StringComparer.Ordinal);
        int start = text.IndexOf("@{", StringComparison.Ordinal);
        if (start < 0) return names;
        foreach (var raw in text.AsSpan(0, start).TrimStart('\uFEFF').EnumerateLines())
        {
            var line = raw.Trim();
            if (!line.IsEmpty && !line.StartsWith("@using ") && !line.StartsWith("@inject ") && !line.StartsWith("@model ")) return names;
            if (line.Contains("@*", StringComparison.Ordinal) || line.Contains("/*", StringComparison.Ordinal) ||
                line.Contains("//", StringComparison.Ordinal)) return names;
        }
        int offset = start + 2;
        while (Declaration().Match(text, offset) is { Success: true } declaration)
        {
            if (!names.Add(declaration.Groups[1].Value)) return [];
            offset += declaration.Length;
        }
        if (names.Count == 0) return names;
        // Exclude rebindings, by-reference uses and shadowing declarations.
        foreach (Match match in BareIdentifier().Matches(text, offset)) names.Remove(match.Value);
        return names;
    }

    internal static Dictionary<int, string> Find(TemplateDocument doc, RazorScriptEncoders encoders)
    {
        var result = new Dictionary<int, string>();
        var lists = StringLists(doc.Text);
        if (lists.Count == 0 || !encoders.CheckListScope(doc)) return result;
        int cursor = 0;
        while (doc.Text.IndexOf("<script", cursor, StringComparison.OrdinalIgnoreCase) is int tag && tag >= 0)
        {
            int end = doc.Text.IndexOf("</script", tag, StringComparison.OrdinalIgnoreCase);
            if (end < 0) break;
            cursor = end + "</script".Length;
            var script = Script().Match(doc.Text, tag);
            if (!script.Success || !doc.Text.AsSpan(end).StartsWith("</script>", StringComparison.OrdinalIgnoreCase)) continue;
            int start = tag + script.Length;
            string body = doc.Text[start..end];
            if (!body.Contains("@Html.Raw(string.Join(", StringComparison.Ordinal) || body.Contains('<')) continue;
            CheckScript(doc, encoders, lists, body, start, result);
        }
        return result;
    }

    private static void CheckScript(TemplateDocument doc, RazorScriptEncoders encoders, HashSet<string> lists,
        string body, int start, Dictionary<int, string> result)
    {
        // Mask only verified projections, retaining byte offsets for the JS
        // parser. Other Razor expressions could change the enclosing syntax.
        var bytes = Encoding.UTF8.GetBytes(body);
        var sites = new Dictionary<int, (int Start, string Binding)>();
        int cursor = 0, offset = 0;
        while (body.IndexOf('@', cursor) is int at && at >= 0)
        {
            if (!body.AsSpan(at).StartsWith("@Html.Raw(")) return;
            int open = at + "@Html.Raw".Length;
            int close = RazorBindings.Close(body, open);
            if (close < 0 || Projection().Match(body[(open + 1)..close]) is not { Success: true } match ||
                !lists.Contains(match.Groups["list"].Value) || encoders.Resolve(doc, match.Groups["encode"].Value) is not {} binding) return;
            offset += Encoding.UTF8.GetByteCount(body.AsSpan(cursor, at - cursor));
            sites.Add(offset, (start + at, binding));
            cursor = close + 1;
            int count = Encoding.UTF8.GetByteCount(body.AsSpan(at, cursor - at));
            bytes.AsSpan(offset, count).Fill((byte)' ');
            bytes[offset] = (byte)'0';
            offset += count;
        }
        var tree = new SyntaxTree(Language.Javascript, bytes);
        if (tree[0].HasError) return;
        for (int i = 1; i < tree.Count; i++)
        {
            if (tree.KindName(i) != "number" || !sites.TryGetValue(tree[i].Start, out var site)) continue;
            int array = tree[i].Parent;
            if (tree.KindName(array) != "array" || tree.Children(array).ToArray() is not [_, var element, _] || element != i) continue;
            int parent = tree[array].Parent;
            if (tree.KindName(parent) is "variable_declarator" or "pair" && tree.Field(parent, "value") == array)
                result.Add(site.Start, site.Binding);
        }
    }
}
