namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    private sealed record RefChange(int Node, int Expression, int Scope);
    private sealed record ParameterWrite(int Node, string Name, int Right, bool Possible = false, bool Indirect = false, bool ReplacedByHelper = false);
    private sealed record ParameterEffects(Dictionary<string, List<RefChange>> Refs, List<ParameterWrite> Writes);
    private readonly Dictionary<int, ParameterEffects> parameterEffects = [];

    private ParameterEffects Effects(int method)
    {
        if (parameterEffects.TryGetValue(method, out var cached)) return cached;
        regions ??= new(source.Bytes);
        var effects = new ParameterEffects(new(StringComparer.Ordinal), []);
        parameterEffects.Add(method, effects);
        for (int n = method + 1; n < tree[method].Next; n++)
        {
            if (Callable(Kind(n)) || Kind(n) == "anonymous_method_expression") { n = tree[n].Next - 1; continue; }
            if (Kind(n) == "variable_declarator" && Kind(tree.Field(tree[n].Parent, "type")) == "ref_type")
            {
                int scope = tree.Ancestors(n).FirstOrDefault(a => Kind(a) == "block", method);
                if (!effects.Refs.TryGetValue(Name(n), out var changes)) effects.Refs.Add(Name(n), changes = []);
                changes.Add(new(n, Initializer(n), scope));
            }
            else if (Kind(n) == "assignment_expression")
            {
                int left = tree.Field(n, "left"), right = tree.Field(n, "right");
                string name = Compact(Text(left));
                if (Kind(right) == "ref_expression" && effects.Refs.TryGetValue(name, out var changes))
                {
                    int scope = changes.LastOrDefault(c => Kind(c.Node) == "variable_declarator" && ContainsNode(c.Scope, n))?.Scope ?? -1;
                    if (scope >= 0) changes.Add(new(n, right, scope));
                }
                else if (Kind(left) != "tuple_expression") Write(n, left, right);
                else
                {
                    var values = Kind(right) == "tuple_expression" ? Children(right, "argument").ToArray() : [];
                    int slot = 0;
                    foreach (int part in Children(left, "argument"))
                        Write(n, Named(part).LastOrDefault(-1), slot < values.Length ? values[slot++] : -1);
                }
            }
            else if (Kind(n) == "argument" && tree.Children(n).Any(child => Kind(child) is "ref" or "out"))
                Write(n, Named(n).LastOrDefault(-1), -1, ReplacesOutArgument(method, n));
        }
        return effects;

        void Write(int node, int left, int right, bool replacedByHelper = false)
        {
            string name = Compact(Text(left));
            if (Kind(left) == "identifier" && ReferenceTargets(effects, method, left) is {} targets)
            {
                bool possible = targets.Count != 1 || targets.Contains("");
                foreach (string target in targets)
                    effects.Writes.Add(new(node, target, right, possible ||
                        (right >= 0 && IdentifierNodes(right).Any(r => ReferenceTargets(effects, method, r)?.Contains(target) == true)), true, replacedByHelper));
            }
            else effects.Writes.Add(new(node, name, right, ReplacedByHelper: replacedByHelper));
        }
    }

    // Ref assignment selects storage at the binding site. Later alias retargeting never changes an older alias.
    // An empty target stands for storage outside the supported local syntax.
    private HashSet<string>? ReferenceTargets(ParameterEffects effects, int method, int use, int depth = 0)
    {
        if (Kind(use) != "identifier" || !effects.Refs.TryGetValue(Text(use), out var changes)) return null;
        var declaration = changes.LastOrDefault(c => Kind(c.Node) == "variable_declarator" &&
            tree[c.Node].End <= tree[use].Start && ContainsNode(c.Scope, use));
        if (declaration == null) return null;
        if (depth >= 8) return [""];
        HashSet<string> result = [];
        foreach (var change in changes)
        {
            if (change.Node < declaration.Node || tree[change.Node].End > tree[use].Start || change.Scope != declaration.Scope ||
                !regions!.CanCoexist(tree[change.Node], tree[use]) || Reach(change.Node).State == "unreachable") continue;
            if (change == declaration || !InControlFlow(change.Node, method) && regions.Covers(tree[change.Node], tree[use]))
                result.Clear();
            AddTargets(change.Expression);
        }
        return result;

        void AddTargets(int expression)
        {
            expression = UnwrapCopy(expression);
            if (Kind(expression) == "ref_expression")
                AddTargets(Named(expression).FirstOrDefault(n => Kind(n) != "comment", -1));
            else if (Kind(expression) == "conditional_expression")
            {
                AddTargets(tree.Field(expression, "consequence"));
                AddTargets(tree.Field(expression, "alternative"));
            }
            else if (Kind(expression) == "identifier")
                result.UnionWith(ReferenceTargets(effects, method, expression, depth + 1) ?? [Text(expression)]);
            else result.Add("");
        }
    }
}
