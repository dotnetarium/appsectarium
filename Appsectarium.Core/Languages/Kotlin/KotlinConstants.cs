namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private sealed record Constant(KotlinDocument Document, Binding Binding);
    private sealed class ModuleIndex
    {
        internal readonly HashSet<string> Types = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Lazy<DataClass?>> DataClasses = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Constant?> Constants = new(StringComparer.Ordinal);

        internal void AddConstant(string name, Constant value)
        {
            if (!Constants.TryAdd(name, value)) Constants[name] = null;
        }
    }

    private ModuleIndex? moduleIndex;

    internal static void BindDeclarations(IEnumerable<KotlinDocument> documents)
    {
        var types = documents.SelectMany(d => d.TopLevelTypes).ToHashSet();
        foreach (var doc in documents) doc.projectTypes = types;
        // A module can contain both main and jvmMain. Never infer a dependency on a sibling module.
        // Kotlin files can also live alongside Java sources in the same source set.
        var modules = documents.Where(d => d.Path.EndsWith(".kt", StringComparison.Ordinal))
            .GroupBy(d => KotlinKtorConfiguration.Project(d.Path, "kotlin") ??
                KotlinKtorConfiguration.Project(d.Path, "java"), StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (module.Key == null) continue;
            var index = new ModuleIndex();
            HashSet<string> duplicates = new(StringComparer.Ordinal);
            foreach (var (package, name) in module.SelectMany(d => d.TopLevelTypes))
            {
                string type = Qualified(package, name);
                if (!index.Types.Add(type)) duplicates.Add(type);
            }
            foreach (var doc in module)
            {
                doc.moduleIndex = index;
                doc.IndexConstants(index, duplicates);
                doc.IndexDataClasses(index, duplicates);
            }
            BindSpringBeans(module);
        }
    }

    private void IndexConstants(ModuleIndex index, HashSet<string> duplicateTypes)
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
                index.AddConstant(Qualified(Package, name), constant);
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
            index.AddConstant(Qualified(type, name), constant);
            if (companion != null)
                index.AddConstant(type + "." + (companion.Length == 0 ? "Companion" : companion) + "." + name, constant);
        }

        bool Restricted(int node) => Named(Child(node, "modifiers"))
            .Any(m => Text(m) is "private" or "protected" or "expect" or "actual");
    }

    private Constant? ProjectConstant(int node, out string? reference)
    {
        reference = Kind(node) == "navigation_expression" ? null : Text(node);
        if (moduleIndex == null) return null;
        int root = node;
        while (Kind(root) == "navigation_expression")
        {
            int suffix = Child(root, "navigation_suffix");
            if (suffix < 0 || !tree.Children(suffix).Any(c => Kind(c) == ".")) return null;
            root = Receiver(root);
        }
        if (Kind(root) is not ("simple_identifier" or "interpolated_identifier") || LiteralLookup(root) != null) return null;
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
        else if (root == node || moduleIndex.Types.Contains(Qualified(Package, first)))
            canonical = Qualified(Package, observed);
        else
            canonical = observed;
        if (!moduleIndex.Constants.TryGetValue(canonical, out var value)) return null;
        reference = observed;
        return value;
    }

    private Binding? LiteralLookup(int node)
    {
        // Explicit imports precede package-level declarations, including those in the same file.
        var binding = Lookup(node);
        return binding is { Scope: 0 } && imports.ContainsKey(Text(node)) ? null : binding;
    }
}
