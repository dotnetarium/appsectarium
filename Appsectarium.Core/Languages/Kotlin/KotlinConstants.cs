namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private sealed record Constant(KotlinDocument Document, Binding Binding);
    private sealed class ConstantIndex
    {
        internal readonly HashSet<string> Types = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Constant?> Values = new(StringComparer.Ordinal);

        internal void Add(string name, Constant value)
        {
            if (!Values.TryAdd(name, value)) Values[name] = null;
        }
    }

    private ConstantIndex? constants;

    internal static void BindConstants(IEnumerable<KotlinDocument> documents)
    {
        // A module can contain both main and jvmMain. Never infer a dependency on a sibling module.
        var modules = documents.Where(d => d.Path.EndsWith(".kt", StringComparison.Ordinal))
            .GroupBy(d => KotlinKtorConfiguration.Project(d.Path, "kotlin"), StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (module.Key == null) continue;
            var index = new ConstantIndex();
            HashSet<string> duplicates = new(StringComparer.Ordinal);
            foreach (var (package, name) in module.SelectMany(d => d.TopLevelTypes))
            {
                string type = Qualified(package, name);
                if (!index.Types.Add(type)) duplicates.Add(type);
            }
            foreach (var doc in module)
            {
                doc.constants = index;
                doc.IndexConstants(index, duplicates);
            }
        }
    }

    private void IndexConstants(ConstantIndex index, HashSet<string> duplicateTypes)
    {
        foreach (var binding in bindings.Values.SelectMany(group => group))
        {
            int declaration = binding.Declaration;
            if (!binding.Member || binding.Mutable || binding.Value < 0 || !ConstantDeclaration(declaration) ||
                !Valid(declaration) || Restricted(declaration)) continue;
            string name = Text(binding.Name);
            var constant = new Constant(this, binding);
            int body = tree[declaration].Parent;
            if (body == 0)
            {
                index.Add(Qualified(Package, name), constant);
                continue;
            }
            int owner = tree[body].Parent;
            string? companion = null;
            if (Kind(owner) == "companion_object")
            {
                if (Restricted(owner)) continue;
                companion = Text(Child(owner, "type_identifier"));
                owner = tree[tree[owner].Parent].Parent;
                if (Kind(owner) != "class_declaration") continue;
            }
            else if (Kind(owner) != "object_declaration") continue;
            if (tree[owner].Parent != 0 || !Valid(owner) || Restricted(owner)) continue;
            string type = Qualified(Package, Text(Child(owner, "type_identifier")));
            if (duplicateTypes.Contains(type)) continue;
            index.Add(Qualified(type, name), constant);
            if (companion != null)
                index.Add(type + "." + (companion.Length == 0 ? "Companion" : companion) + "." + name, constant);
        }

        bool Restricted(int node) => Named(Child(node, "modifiers"))
            .Any(m => Text(m) is "private" or "protected" or "expect" or "actual");
    }

    private Constant? ProjectConstant(int node, out string? reference)
    {
        reference = Kind(node) == "navigation_expression" ? null : Text(node);
        if (constants == null) return null;
        int root = node;
        while (Kind(root) == "navigation_expression")
        {
            int suffix = Child(root, "navigation_suffix");
            if (suffix < 0 || !tree.Children(suffix).Any(c => Kind(c) == ".")) return null;
            root = Receiver(root);
        }
        if (Kind(root) is not ("simple_identifier" or "interpolated_identifier") || Lookup(root) != null) return null;
        string first = Text(root);
        if (declaredTypes.Any(t => t.Name == first && t.Owner != 0 && Contains(t.Owner, node))) return null;

        string observed = reference ?? Text(node);
        string canonical;
        if (imports.TryGetValue(first, out string? imported))
        {
            if (imported == null) return null;
            canonical = imported + observed[first.Length..];
            if (first != Short(imported)) reference = observed;
        }
        else if (root == node || constants.Types.Contains(Qualified(Package, first)))
            canonical = Qualified(Package, observed);
        else
            canonical = observed;
        if (!constants.Values.TryGetValue(canonical, out var value)) return null;
        reference = observed;
        return value;
    }
}
