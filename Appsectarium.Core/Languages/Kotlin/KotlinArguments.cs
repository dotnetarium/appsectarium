namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    internal readonly record struct KotlinParameter(string Name, int Identifier, int Default);
    internal readonly record struct BoundArgument(string Name, KotlinDocument Document, int Expression, int ArgumentIndex)
    {
        internal bool IsDefault => ArgumentIndex < 0;
        internal Location Location => Document.Locate(Expression);
        internal LiteralFact Value => Document.Literal(Expression);
    }

    private KotlinParameter[]? Signature(int declaration)
    {
        if (!Valid(declaration) || Child(declaration, "type_parameters") >= 0) return null;
        bool constructor = Kind(declaration) == "class_declaration";
        if (constructor && Child(Child(declaration, "class_body"), "secondary_constructor") >= 0) return null;
        int list = Child(declaration, constructor ? "primary_constructor" : "function_value_parameters");
        if (list < 0 || ExtensionReceiver(declaration) >= 0) return null;
        var children = tree.Children(list).Where(n => !tree[n].Extra).ToArray();
        List<KotlinParameter> parameters = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        for (int i = 0; i < children.Length; i++)
        {
            int parameter = children[i];
            if (Kind(parameter) == "parameter_modifiers" && Named(parameter).Any(m => Text(m) == "vararg")) return null;
            if (Kind(parameter) is not ("parameter" or "class_parameter")) continue;
            if (constructor && Named(Child(parameter, "modifiers")).Any(m => Text(m) == "vararg")) return null;
            int identifier = Child(parameter, "simple_identifier");
            string name = Text(identifier).Trim('`');
            if (name.Length == 0 || !names.Add(name)) return null;

            // A function default follows its parameter. A constructor default is inside the parameter.
            int fallback = -1;
            if (constructor && tree.Children(parameter).Any(c => Kind(c) == "="))
                fallback = Named(parameter).Last();
            else if (!constructor && i + 2 < children.Length && Kind(children[i + 1]) == "=")
                fallback = children[i + 2];
            parameters.Add(new(name, identifier, fallback));
        }
        return [.. parameters];
    }

    internal BoundArgument[]? BindArguments(int site, Call call, KotlinDocument owner, int declaration) =>
        owner.Signature(declaration) is {} signature ? BindArguments(site, call, owner, signature) : null;

    private BoundArgument[]? BindArguments(int site, Call call, KotlinDocument owner, KotlinParameter[] signature,
        BoundArgument[]? copyFrom = null)
    {
        if (call.Arguments.Length > signature.Length || !Valid(site) || TrailingLambda(site) >= 0) return null;
        int suffix = Child(site, "call_suffix");
        if (Child(suffix, "value_arguments") < 0 || Child(suffix, "type_arguments") >= 0) return null;

        var result = new BoundArgument[signature.Length];
        bool reordered = false;
        for (int index = 0; index < call.Arguments.Length; index++)
        {
            int expression = call.Arguments[index];
            if (expression < 0 || Kind(expression) == "spread_expression") return null;
            int argument = tree[expression].Parent;
            int slot = index;
            if (call.NamedArguments && tree.Children(argument).Any(c => Kind(c) == "="))
            {
                string name = Text(Named(argument).FirstOrDefault(-1)).Trim('`');
                slot = Array.FindIndex(signature, p => p.Name == name);
                if (slot < 0) return null;
                reordered |= slot != index;
            }
            else if (reordered) return null;
            if (result[slot].Document != null) return null;
            result[slot] = new(signature[slot].Name, this, expression, index);
        }
        for (int slot = 0; slot < signature.Length; slot++)
        {
            if (result[slot].Document != null) continue;
            if (copyFrom != null)
            {
                // Generated copy parameters default to the receiver's current properties.
                result[slot] = copyFrom[slot];
                continue;
            }
            var parameter = signature[slot];
            if (parameter.Default < 0) return null;
            result[slot] = new(parameter.Name, owner, parameter.Default, -1);
        }
        return result;
    }
}
