using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AstGrep;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    [GeneratedRegex(@"\bModel\b(?!\.)|@(?:functions|code)\b|@using\s+[^;\r\n]*=", RegexOptions.CultureInvariant)]
    private static partial Regex RouteModelShadow();

    // Index declarations only for model names used by route calls. No field
    // name convention, inherited type or inferred local establishes a scalar.
    private sealed class RazorRouteValues
    {
        private sealed record Declaration(string Namespace, Dictionary<string, string> Members);
        private readonly Dictionary<(string Project, string Model), List<Declaration>> models = [];
        private readonly RazorViewScope scope;

        internal RazorRouteValues(IEnumerable<SourceFile> files, JsonObject[] observations, Func<string, SourceText> source, RazorViewScope scope)
        {
            this.scope = scope;
            var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (string path in observations.Where(e => Razor.PositionFor(Str(e["rule_id"])) == RazorPosition.ScriptString &&
                CaptureText(e, "html") is {} html && html.StartsWith("Url.", StringComparison.Ordinal) && html.Contains("Model.", StringComparison.Ordinal))
                .Select(EvidencePath).Distinct(StringComparer.Ordinal))
            {
                if (!path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) ||
                    new RazorBindings(Encoding.UTF8.GetString(source(path).Bytes).TrimStart('\uFEFF')).DeclaredModel is not {} model) continue;
                string project = scope.Project(path);
                if (!names.TryGetValue(project, out var set)) names[project] = set = [];
                set.Add(model);
            }
            foreach (var group in files.Where(f => f.Language == Language.Csharp).GroupBy(f => scope.Project(f.Relative)))
            {
                if (!names.TryGetValue(group.Key, out var set)) continue;
                var tokens = set.Select(name => Encoding.UTF8.GetBytes(name)).ToArray();
                foreach (var file in group)
                {
                    byte[] bytes;
                    try { bytes = SourceText.ReadBytes(file, scanInput: true); }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
                    if (!tokens.Any(t => bytes.AsSpan().IndexOf(t) >= 0)) continue;
                    Index(group.Key, set, bytes);
                }
            }
        }

        private void Index(string project, HashSet<string> names, byte[] bytes)
        {
            var tree = new SyntaxTree(Language.Csharp, bytes);
            string Field(int node, string field)
            {
                int n = tree.Field(node, field);
                return n < 0 ? "" : Encoding.UTF8.GetString(tree.Text(n));
            }
            int ns = tree.Children(0).FirstOrDefault(i => tree.KindName(i) == "file_scoped_namespace_declaration", -1);
            for (int i = 1; i < tree.Count; i++)
            {
                if (tree.KindName(i) is not ("class_declaration" or "record_declaration" or "struct_declaration" or "interface_declaration")) continue;
                string name = Field(i, "name").TrimStart('@');
                if (!names.Contains(name)) continue;
                var key = (project, name);
                if (!models.TryGetValue(key, out var declarations)) models[key] = declarations = [];
                var members = new Dictionary<string, string>(StringComparer.Ordinal);
                declarations.Add(new(ns < 0 ? "" : Field(ns, "name"), members));
                int body = tree.Field(i, "body");
                if (tree[0].HasError || ns < 0 || body < 0 || tree[i].Parent != 0 ||
                    tree.KindName(i) is not ("class_declaration" or "record_declaration")) continue;
                foreach (int child in tree.Children(body))
                {
                    if (tree.KindName(child) != "property_declaration") continue;
                    string member = Field(child, "name").TrimStart('@');
                    if (!members.TryAdd(member, Field(child, "type"))) members[member] = "";
                }
            }
        }

        internal bool Matches(string path, string view, string arguments)
        {
            if (new RazorBindings(view.TrimStart('\uFEFF')).DeclaredModel is not {} model ||
                !models.TryGetValue((scope.Project(path), model), out var declarations)) return false;
            var imports = new HashSet<string>(StringComparer.Ordinal);
            foreach (var text in scope.Imports(path).Select(i => i.Source).Prepend(view))
            {
                if (text == null || RouteModelShadow().IsMatch(text)) return false;
                foreach (var line in text.AsSpan().TrimStart('\uFEFF').EnumerateLines())
                {
                    var directive = line.Trim();
                    if (directive.StartsWith("@using ")) imports.Add(directive[7..].TrimEnd(';').Trim().ToString());
                }
            }
            if (declarations.Any(d => d.Namespace.Length == 0) ||
                declarations.Where(d => imports.Contains(d.Namespace)).ToArray() is not [var binding]) return false;

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "action", "controller", "area", "page", "handler", "protocol", "host", "fragment" };
            bool hasMember = false;
            foreach (var pair in arguments.Split(',', StringSplitOptions.TrimEntries))
            {
                if (pair.Split('=', StringSplitOptions.TrimEntries) is not [var key, var value] ||
                    key.Length == 0 || !char.IsAsciiLetter(key[0]) || !key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || !keys.Add(key)) return false;
                if (RouteLiteral(value) || value is "true" or "false" || value.Length > 0 && value.All(char.IsAsciiDigit)) continue;
                if (!value.StartsWith("Model.", StringComparison.Ordinal) ||
                    binding.Members.GetValueOrDefault(value[6..]) is not ("bool" or "int" or "long" or "uint" or "ulong" or "short" or "ushort" or "byte" or "sbyte")) return false;
                hasMember = true;
            }
            return hasMember;
        }
    }
}
