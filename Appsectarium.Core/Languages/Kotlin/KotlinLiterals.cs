using System.Globalization;
using System.Text;

namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private LiteralFact Literal(int n, int depth = 0, string role = "", List<OperandFact>? facts = null)
    {
        // Depth alone does not bound expansion when each template repeats a constant many times.
        const int maxParts = 256;
        int visits = maxParts, bytes = 64 * 1024;
        HashSet<Binding>? definitions = null;
        Dictionary<int, string>? alternatives = null;
        var value = Evaluate(n, depth);
        if (visits < 0 || bytes < 0) return new("unknown");
        if (facts != null && alternatives != null)
            foreach (var (branch, text) in alternatives)
                facts.Add(new(role + "_alternative", "semantic_definition", Locate(branch), text, []));
        if (facts != null && definitions != null && value.State != "unknown")
            foreach (var binding in definitions)
                facts.Add(new(role, "semantic_definition", Locate(binding.Name), Text(binding.Name), []));
        return value;

        LiteralFact Evaluate(int node, int level)
        {
            if (node < 0 || level >= MaxDepth || --visits < 0 || tree[node].HasError || tree[node].Missing) return new("unknown");
            switch (Kind(node))
            {
                case "boolean_literal":
                    return new("known", new BooleanLiteral(Text(node) == "true"));
                case "integer_literal" or "real_literal":
                    return new("known", new NumberLiteral(Text(node).Replace("_", "", StringComparison.Ordinal)));
                case "null_literal":
                    return new("known", new NullLiteral());
                case "parenthesized_expression":
                    return Evaluate(Named(node).FirstOrDefault(-1), level + 1);
                case "if_expression":
                    return Conditional(node, level + 1);
                case "string_literal":
                    if (level > 0 && (bytes -= tree[node].End - tree[node].Start) < 0) return new("unknown");
                    return Template(node, level);
                case "additive_expression" when tree.Children(node).Any(c => Kind(c) == "+"):
                    if (Named(node).ToArray() is not [var left, var right]) return new("unknown");
                    var first = Evaluate(left, level + 1);
                    if (first.Value is not StringLiteral && first.State != "partial") return new("unknown");
                    return JoinStrings([first, Evaluate(right, level + 1)]);
                case "simple_identifier" or "interpolated_identifier":
                    var binding = LiteralBinding(node, includeLocals: true);
                    if (binding == null) return new("unknown", References: [Text(node)]);
                    var result = Evaluate(binding.Value, level + 1);
                    if (facts != null && (result.Value is StringLiteral || result.State == "partial"))
                        (definitions ??= []).Add(binding);
                    return result with { References = [Text(node), .. result.References ?? []] };
                default:
                    return new("unknown");
            }
        }

        LiteralFact Conditional(int node, int level)
        {
            int yes = BranchExpression(tree.Field(node, "consequence"));
            int no = BranchExpression(tree.Field(node, "alternative"));
            var condition = Evaluate(tree.Field(node, "condition"), level);
            if (condition.Value is BooleanLiteral test) return Evaluate(test.Value ? yes : no, level);
            if (yes < 0 || no < 0) return new("unknown");

            var left = Evaluate(yes, level);
            var right = Evaluate(no, level);
            if (left.Value != null && left.Value == right.Value)
                return new("known", left.Value, References: ReferencesOf([left, right]));

            // Alternatives are mutually exclusive. Neither is a fragment present in every result.
            if (facts != null && left.Value is StringLiteral a && right.Value is StringLiteral b)
            {
                alternatives ??= [];
                alternatives[yes] = a.Value;
                alternatives[no] = b.Value;
            }
            return new("unknown", References: ReferencesOf([condition, left, right]));
        }

        LiteralFact Template(int node, int level)
        {
            var sourceBytes = tree.Text(node);
            bool raw = sourceBytes.StartsWith("\"\"\""u8);
            int quotes = raw ? 3 : 1;
            if (sourceBytes.Length < 2 * quotes) return new("unknown");
            if (sourceBytes.IndexOfAny((byte)'$', (byte)'\\') < 0)
                return new("known", new StringLiteral(Text(node)[quotes..^quotes]));
            List<LiteralFact> parts = [];
            foreach (int child in Named(node))
            {
                if (visits < 0 || bytes < 0 || parts.Count >= maxParts) return new("unknown");
                switch (Kind(child))
                {
                    case "string_content":
                        string? text = DecodeContent(Text(child), raw);
                        if (text == null) return new("unknown");
                        parts.Add(new("known", new StringLiteral(text)));
                        break;
                    case "interpolated_identifier":
                        parts.Add(Evaluate(child, level + 1));
                        break;
                    case "interpolated_expression":
                        parts.Add(Evaluate(Named(child).FirstOrDefault(-1), level + 1));
                        break;
                    case "interpolation_identifier_start" or "interpolation_expression_start" or "interpolation_expression_end":
                        break;
                    default:
                        return new("unknown");
                }
            }
            return JoinStrings(parts);
        }
    }

    private int BranchExpression(int body)
    {
        if (body < 0) return -1;
        int expression = Named(body).FirstOrDefault(-1);
        if (Kind(expression) != "statements") return expression;
        return Named(expression).Take(2).ToArray() is [var single] ? single : -1;
    }

    private static string[]? ReferencesOf(IEnumerable<LiteralFact> parts)
    {
        var names = parts.SelectMany(p => p.References ?? []).Distinct(StringComparer.Ordinal).ToArray();
        return names.Length == 0 ? null : names;
    }

    private static LiteralFact JoinStrings(List<LiteralFact> parts)
    {
        if (parts.Count == 1 && parts[0].Value is StringLiteral) return parts[0];
        var names = ReferencesOf(parts);
        List<string> fragments = [];
        bool complete = true;
        foreach (var part in parts)
        {
            if (part.Value is StringLiteral text) fragments.Add(text.Value);
            else
            {
                complete = false;
                if (part.ConstantFragments != null) fragments.AddRange(part.ConstantFragments);
            }
        }
        if (complete) return new("known", new StringLiteral(string.Concat(fragments)), References: names);
        fragments.RemoveAll(string.IsNullOrEmpty);
        return fragments.Count == 0 ? new("unknown", References: names) : new("partial", null, [.. fragments], names);
    }

    private static string? DecodeContent(string text, bool raw)
    {
        if (!text.Contains('\\')) return text;
        // The parser can include a backslash followed by a substitution in raw string_content.
        // Kotlin still interpolates it, so the source characters alone are insufficient.
        if (raw) return text.Contains("\\$", StringComparison.Ordinal) ? null : text;
        var decoded = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\') { decoded.Append(text[i]); continue; }
            if (++i == text.Length) return null;
            if (text[i] == 'u' && i + 4 < text.Length &&
                ushort.TryParse(text.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                decoded.Append((char)code);
                i += 4;
                continue;
            }
            char? escaped = text[i] switch
            {
                't' => '\t', 'b' => '\b', 'n' => '\n', 'r' => '\r',
                '\'' or '"' or '\\' or '$' => text[i],
                _ => null
            };
            if (escaped == null) return null;
            decoded.Append(escaped.Value);
        }
        return decoded.ToString();
    }
}
