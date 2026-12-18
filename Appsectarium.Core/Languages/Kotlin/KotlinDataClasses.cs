namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private sealed record DataClass(KotlinDocument Document, KotlinParameter[] Parameters, bool FilePrivate,
        bool GeneratedCopy, Dictionary<string, (int Name, int Expression)> Getters);
    private sealed record DataInstance(DataClass Type, BoundArgument[] Properties);

    private void IndexDataClasses(ModuleIndex index, HashSet<string> duplicates)
    {
        foreach (int node in Named(0).Where(n => Kind(n) == "class_declaration"))
        {
            int modifiers = Child(node, "modifiers");
            if (!Named(modifiers).Any(m => Text(m) == "data")) continue;
            string type = Qualified(Package, Text(Child(node, "type_identifier")));
            // Readers share declaration metadata. Each call still binds its own arguments.
            if (!duplicates.Contains(type)) index.DataClasses[type] = new(() => ReadDataClass(node, modifiers));
        }
    }

    private DataClass? ReadDataClass(int node, int modifiers)
    {
        if (Signature(node) is not { Length: > 0 } parameters ||
            parameters.Any(p => !ImmutableProperty(tree[p.Identifier].Parent))) return null;

        bool filePrivate = Named(modifiers).Any(m => Text(m) == "private");
        bool generatedCopy = true;
        Dictionary<string, (int, int)> getters = new(StringComparer.Ordinal);
        foreach (int member in Named(Child(node, "class_body")))
        {
            if (Kind(member) == "function_declaration" && Text(Child(member, "simple_identifier")) == "copy")
                generatedCopy = false;
            if (Kind(member) != "property_declaration" || !ImmutableProperty(member) ||
                Child(member, "receiver_type") >= 0) continue;
            int getter = Child(member, "getter");
            int body = Child(getter, "function_body");
            if (body < 0 || !tree.Children(body).Any(c => Kind(c) == "=")) continue;
            int name = Child(Child(member, "variable_declaration"), "simple_identifier");
            if (name >= 0) getters[Text(name)] = (name, Named(body).FirstOrDefault(-1));
        }
        return new(this, parameters, filePrivate, generatedCopy, getters);

        bool ImmutableProperty(int n) => Text(Child(n, "binding_pattern_kind")) == "val" &&
            !Named(Child(n, "modifiers")).Any(m => Text(m) is "private" or "protected");
    }

    private bool DirectAccess(int node) => Kind(node) == "navigation_expression" &&
        tree.Children(Child(node, "navigation_suffix")).Any(c => Kind(c) == ".");

    private DataInstance? DataReceiver(int node, int depth = 0)
    {
        if (depth >= MaxDepth || !Valid(node)) return null;
        if (Kind(node) == "parenthesized_expression")
            return DataReceiver(Named(node).FirstOrDefault(-1), depth + 1);
        if (Kind(node) == "simple_identifier")
        {
            int initializer = ImmutableValue(node);
            return initializer == node ? null : DataReceiver(initializer, depth + 1);
        }
        if (ReadCall(node) is not {} call) return null;
        int callee = Named(node).FirstOrDefault(-1);
        if (call.Method == "copy" && DirectAccess(callee))
        {
            if (DataReceiver(call.Receiver, depth + 1) is not { Type.GeneratedCopy: true } original) return null;
            var type = original.Type;
            var copy = BindArguments(node, call, type.Document, type.Parameters, original.Properties);
            return copy == null ? null : new(type, copy);
        }

        if (ConstructorType(node) is not {} name ||
            moduleIndex?.DataClasses.GetValueOrDefault(name)?.Value is not {} model ||
            model.FilePrivate && model.Document != this) return null;
        var properties = BindArguments(node, call, model.Document, model.Parameters);
        return properties == null ? null : new(model, properties);
    }
}
