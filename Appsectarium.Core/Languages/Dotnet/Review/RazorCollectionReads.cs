using System.Text;
using System.Text.RegularExpressions;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private sealed record CollectionRead(string Model, string Collection, string Property, int Header, bool Indexed)
    {
        internal string Member => $"{Model}.{Collection}[].{Property}";
    }

    // Navigation only. Match a direct member of a loop variable in the
    // same lexical block. Never reuse a variable name from another loop.
    private sealed partial class RazorCollectionReads
    {
        [GeneratedRegex(@"^@?foreach\s*\(\s*var\s+(\w+)\s+in\s+Model\.(\w+)\s*\)\s*\{?$", RegexOptions.CultureInvariant)]
        private static partial Regex Header();

        [GeneratedRegex(@"^@?for\s*\(\s*var\s+(?<index>\w+)\s*=\s*0\s*;\s*\k<index>\s*<\s*Model\.(?<collection>\w+)\.Count\s*;\s*\k<index>\+\+\s*\)\s*\{?$", RegexOptions.CultureInvariant)]
        private static partial Regex IndexedHeader();

        [GeneratedRegex(@"^var\s+(\w+)\s*=\s*Model\.(\w+)\s*\[\s*(\w+)\s*\]\s*;$", RegexOptions.CultureInvariant)]
        private static partial Regex IndexedBinding();

        // The indexed local is mutable. Require member reads only, dropping
        // the link on a bare use (including reassignment, ref and out).
        [GeneratedRegex(@"(?<![""'])\b\w+\b(?!\s*\.)", RegexOptions.CultureInvariant)]
        private static partial Regex BareName();

        [GeneratedRegex(@"\sclass\s*=\s*""[\w -]*""", RegexOptions.CultureInvariant)]
        private static partial Regex StaticClassAttribute();

        private readonly List<(int Start, int End, string Variable, string Collection, bool Indexed)> loops = [];
        private readonly string[] lines = [];
        private readonly string? model;

        internal RazorCollectionReads(SourceText source)
        {
            string view = Encoding.UTF8.GetString(source.Bytes).TrimStart('\uFEFF');
            if (!view.Contains("for", StringComparison.Ordinal)) return;
            model = new RazorBindings(view).DeclaredModel;
            if (model == null) return;
            var blocks = new Stack<int>();
            lines = view.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Contains("@*", StringComparison.Ordinal))
                {
                    while (i < lines.Length && !lines[i].Contains("*@", StringComparison.Ordinal)) i++;
                    continue;
                }
                if ((line.StartsWith("@for", StringComparison.Ordinal) || blocks.Count > 0 && line.StartsWith("for", StringComparison.Ordinal)) &&
                    (line.EndsWith('{') || i + 1 < lines.Length && lines[i + 1].Trim() == "{"))
                {
                    int brace = line.EndsWith('{') ? i : i + 1;
                    var match = Header().Match(line);
                    if (match.Success)
                    {
                        blocks.Push(loops.Count);
                        loops.Add((i + 1, -1, match.Groups[1].Value, match.Groups[2].Value, false));
                        i = brace;
                        continue;
                    }
                    var header = IndexedHeader().Match(line);
                    if (header.Success && brace + 1 < lines.Length && IndexedBinding().Match(lines[brace + 1].Trim()) is { Success: true } binding &&
                        binding.Groups[2].Value == header.Groups["collection"].Value && binding.Groups[3].Value == header.Groups["index"].Value)
                    {
                        // Cite the binding, which names both the local and its source.
                        i = brace + 1;
                        blocks.Push(loops.Count);
                        loops.Add((i + 1, -1, binding.Groups[1].Value, binding.Groups[2].Value, true));
                        continue;
                    }
                }
                // Treat mixed markup as opaque. Only structural block delimiters
                // participate, so a brace in a label cannot extend a loop.
                if (line.StartsWith('}') && blocks.TryPop(out int index) && index >= 0)
                {
                    var loop = loops[index];
                    loops[index] = loop with { End = i + 1 };
                }
                if (line.EndsWith('{')) blocks.Push(-1);
            }
        }

        internal CollectionRead? Find(string expression, int line)
        {
            if (model == null || expression.Split('.') is not [var receiver, var member] || receiver == "Model" ||
                member.Length == 0 || !member.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
            var matches = loops.Where(l => l.Start < line && l.End > line && l.Variable == receiver).Take(2).ToArray();
            if (matches is not [var loop]) return null;
            if (loop.Indexed)
                for (int i = loop.Start; i < line; i++)
                {
                    if (!lines[i].Contains(receiver, StringComparison.Ordinal)) continue;
                    string code = lines[i].TrimStart();
                    if (code.StartsWith('<')) code = StaticClassAttribute().Replace(code, "");
                    if (BareName().Matches(code).Any(m => m.Value == receiver)) return null;
                }
            return new(model, loop.Collection, member, loop.Start, loop.Indexed);
        }
    }
}
