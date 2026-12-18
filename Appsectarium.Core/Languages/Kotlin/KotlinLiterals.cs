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
        HashSet<(KotlinDocument Document, int Name)>? definitions = null;
        Dictionary<(KotlinDocument Document, int Node), string>? alternatives = null;
        BoundFunction? activeHelper = null;
        DataInstance? activeData = null;
        var value = Evaluate(this, n, depth);
        if (visits < 0 || bytes < 0) return new("unknown");
        if (facts != null && alternatives != null)
            foreach (var (branch, text) in alternatives)
                facts.Add(new(role + "_alternative", "semantic_definition", branch.Document.Locate(branch.Node), text, []));
        if (facts != null && definitions != null && value.State != "unknown")
            foreach (var binding in definitions)
                facts.Add(new(role, "semantic_definition", binding.Document.Locate(binding.Name), binding.Document.Text(binding.Name), []));
        return value;

        LiteralFact Evaluate(KotlinDocument doc, int node, int level)
        {
            if (node < 0 || level >= MaxDepth || --visits < 0 || doc.tree[node].HasError || doc.tree[node].Missing) return new("unknown");
            switch (doc.Kind(node))
            {
                case "boolean_literal":
                    return new("known", new BooleanLiteral(doc.Text(node) == "true"));
                case "integer_literal" or "real_literal":
                    return new("known", new NumberLiteral(doc.Text(node).Replace("_", "", StringComparison.Ordinal)));
                case "null_literal":
                    return new("known", new NullLiteral());
                case "parenthesized_expression":
                    return Evaluate(doc, doc.Named(node).FirstOrDefault(-1), level + 1);
                case "if_expression":
                    return Conditional(doc, node, level + 1);
                case "call_expression":
                    return HelperResult(doc, node, level + 1);
                case "string_literal":
                    if (level > 0 && (bytes -= doc.tree[node].End - doc.tree[node].Start) < 0) return new("unknown");
                    return Template(doc, node, level);
                case "additive_expression" when doc.tree.Children(node).Any(c => doc.Kind(c) == "+"):
                    if (doc.Named(node).ToArray() is not [var left, var right]) return new("unknown");
                    var first = Evaluate(doc, left, level + 1);
                    if (first.Value is not StringLiteral && first.State != "partial") return new("unknown");
                    return JoinStrings([first, Evaluate(doc, right, level + 1)]);
                case "simple_identifier" or "interpolated_identifier" or "navigation_expression":
                    if (activeData is {} data && data.Type.Document == doc && doc.Lookup(node) is {} property)
                    {
                        int slot = Array.FindIndex(data.Type.Parameters, p => p.Identifier == property.Name);
                        if (slot >= 0) return PropertyValue(data, slot, level + 1);
                    }
                    if (activeData == null && doc.moduleIndex?.DataClasses.Count > 0 && doc.DirectAccess(node) &&
                        doc.DataReceiver(doc.Receiver(node)) is {} instance)
                        return DataMember(doc, node, instance, level + 1);
                    if (activeHelper is {} helper && helper.Function.Document == doc &&
                        doc.Lookup(node) is {} parameter && helper.ArgumentFor(parameter.Name) is {} argument)
                        return Evaluate(argument.Document, argument.Expression, level + 1);
                    var owner = doc;
                    var binding = doc.LiteralBinding(node, includeLocals: true);
                    if (binding == null)
                    {
                        if (doc.ProjectConstant(node, out var reference) is not {} constant)
                            return new("unknown", References: reference == null ? null : [reference]);
                        (owner, binding) = (constant.Document, constant.Binding);
                    }
                    var result = Evaluate(owner, binding.Value, level + 1);
                    if (facts != null && (result.Value is StringLiteral || result.State == "partial"))
                        (definitions ??= []).Add((owner, binding.Name));
                    return result with { References = [doc.Text(node), .. result.References ?? []] };
                default:
                    return new("unknown");
            }
        }

        LiteralFact PropertyValue(DataInstance instance, int slot, int level)
        {
            var property = instance.Properties[slot];
            // Arguments belong to their original call site, outside the getter's receiver scope.
            var saved = activeData;
            activeData = null;
            var result = Evaluate(property.Document, property.Expression, level);
            activeData = saved;
            if (facts != null && result.State != "unknown")
                (definitions ??= []).Add((instance.Type.Document, instance.Type.Parameters[slot].Identifier));
            return result;
        }

        LiteralFact DataMember(KotlinDocument doc, int node, DataInstance instance, int level)
        {
            string name = doc.Member(node);
            var type = instance.Type;
            int slot = Array.FindIndex(type.Parameters, p => p.Name == name);
            LiteralFact result;
            if (slot >= 0) result = PropertyValue(instance, slot, level);
            else if (type.Getters.TryGetValue(name, out var getter))
            {
                activeData = instance;
                result = Evaluate(type.Document, getter.Expression, level);
                activeData = null;
                if (facts != null && result.State != "unknown") (definitions ??= []).Add((type.Document, getter.Name));
            }
            else return new("unknown");
            return result with { References = [doc.Text(node), .. result.References ?? []] };
        }

        LiteralFact HelperResult(KotlinDocument caller, int site, int level)
        {
            // One top-level helper at a time. Sibling calls share the work budget, never their arguments.
            if (activeHelper != null || caller.functions == null ||
                caller.Kind(caller.Named(site).FirstOrDefault(-1)) != "simple_identifier" ||
                caller.ReadCall(site) is not {} call ||
                caller.ResolveFunction(site, call) is not {} bound) return new("unknown");
            var function = bound.Function;
            var owner = function.Document;
            if (caller != owner && (caller.moduleIndex == null || caller.moduleIndex != owner.moduleIndex)) return new("unknown");
            int expression = owner.StringResult(function);
            if (expression < 0) return new("unknown");

            activeHelper = bound;
            var result = Evaluate(owner, expression, level);
            activeHelper = null;
            if (result.Value != null && result.Value is not StringLiteral) return new("unknown");
            if (facts != null && result.State != "unknown")
                (definitions ??= []).Add((owner, owner.Child(function.Declaration, "simple_identifier")));
            return result with { References = [call.Method, .. result.References ?? []] };
        }

        LiteralFact Conditional(KotlinDocument doc, int node, int level)
        {
            int yes = doc.BranchExpression(doc.tree.Field(node, "consequence"));
            int no = doc.BranchExpression(doc.tree.Field(node, "alternative"));
            var condition = Evaluate(doc, doc.tree.Field(node, "condition"), level);
            if (condition.Value is BooleanLiteral test) return Evaluate(doc, test.Value ? yes : no, level);
            if (yes < 0 || no < 0) return new("unknown");

            var left = Evaluate(doc, yes, level);
            var right = Evaluate(doc, no, level);
            if (left.Value != null && left.Value == right.Value)
                return new("known", left.Value, References: ReferencesOf([left, right]));

            // Alternatives are mutually exclusive. Neither is a fragment present in every result.
            if (facts != null && left.Value is StringLiteral a && right.Value is StringLiteral b)
            {
                alternatives ??= [];
                alternatives[(doc, yes)] = a.Value;
                alternatives[(doc, no)] = b.Value;
            }
            return new("unknown", References: ReferencesOf([condition, left, right]));
        }

        LiteralFact Template(KotlinDocument doc, int node, int level)
        {
            var sourceBytes = doc.tree.Text(node);
            bool raw = sourceBytes.StartsWith("\"\"\""u8);
            int quotes = raw ? 3 : 1;
            if (sourceBytes.Length < 2 * quotes) return new("unknown");
            if (sourceBytes.IndexOfAny((byte)'$', (byte)'\\') < 0)
                return new("known", new StringLiteral(doc.Text(node)[quotes..^quotes]));
            List<LiteralFact> parts = [];
            foreach (int child in doc.Named(node))
            {
                if (visits < 0 || bytes < 0 || parts.Count >= maxParts) return new("unknown");
                switch (doc.Kind(child))
                {
                    case "string_content":
                        string? text = DecodeContent(doc.Text(child), raw);
                        if (text == null) return new("unknown");
                        parts.Add(new("known", new StringLiteral(text)));
                        break;
                    case "interpolated_identifier":
                        parts.Add(Evaluate(doc, child, level + 1));
                        break;
                    case "interpolated_expression":
                        parts.Add(Evaluate(doc, doc.Named(child).FirstOrDefault(-1), level + 1));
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
