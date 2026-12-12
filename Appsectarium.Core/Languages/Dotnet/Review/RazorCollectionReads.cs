using System.Text;
using System.Text.RegularExpressions;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private sealed record CollectionRead(string Model, string Collection, string Property, int Header)
    {
        internal string Member => $"{Model}.{Collection}[].{Property}";
    }

    // Navigation only. Match a direct member of a foreach variable in the
    // same lexical block. Never reuse a variable name from another loop.
    private sealed partial class RazorCollectionReads
    {
        [GeneratedRegex(@"^@?foreach\s*\(\s*var\s+(\w+)\s+in\s+Model\.(\w+)\s*\)\s*\{?$", RegexOptions.CultureInvariant)]
        private static partial Regex Header();

        private readonly List<(int Start, int End, string Variable, string Collection)> loops = [];
        private readonly string? model;

        internal RazorCollectionReads(SourceText source)
        {
            string view = Encoding.UTF8.GetString(source.Bytes).TrimStart('\uFEFF');
            if (!view.Contains("foreach", StringComparison.Ordinal)) return;
            model = new RazorBindings(view).DeclaredModel;
            if (model == null) return;
            var blocks = new Stack<int>();
            var lines = view.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Contains("@*", StringComparison.Ordinal))
                {
                    while (i < lines.Length && !lines[i].Contains("*@", StringComparison.Ordinal)) i++;
                    continue;
                }
                if (line.StartsWith("@foreach", StringComparison.Ordinal) || blocks.Count > 0 && line.StartsWith("foreach", StringComparison.Ordinal))
                {
                    var match = Header().Match(line);
                    if (match.Success && (line.EndsWith('{') || i + 1 < lines.Length && lines[i + 1].Trim() == "{"))
                    {
                        blocks.Push(loops.Count);
                        loops.Add((i + 1, -1, match.Groups[1].Value, match.Groups[2].Value));
                        if (!line.EndsWith('{')) i++;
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
            return matches.Length == 1 ? new(model, matches[0].Collection, member, matches[0].Start) : null;
        }
    }
}
