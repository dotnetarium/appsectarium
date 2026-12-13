namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public sealed record OutHelper(string Project, string Owner, string Name, string ParameterType, bool Replaces);

    private ILookup<(string Project, string Name), OutHelper>? outHelpers;
    private string? outProject;

    public static bool MayDefineOutHelper(ReadOnlySpan<byte> bytes) =>
        bytes.IndexOf("out"u8) >= 0 && bytes.IndexOf("void"u8) >= 0;

    public IEnumerable<OutHelper> ReadOutHelpers(string project)
    {
        foreach (int method in methods)
        {
            var parameters = Parameters(method).ToArray();
            if (parameters.Length == 0 || !Children(parameters[0], "modifier").Any(m => Text(m) == "out")) continue;
            int owner = tree[tree[method].Parent].Parent;
            if (Kind(owner) is not ("class_declaration" or "record_declaration")) continue;
            int body = tree.Field(method, "body");
            int[] statements = [.. Named(body).Where(n => Kind(n) != "comment")];
            int assignment = Kind(body) == "arrow_expression_clause" ? Children(body, "assignment_expression").FirstOrDefault(-1) :
                statements.Length == 1 && Kind(statements[0]) == "expression_statement" ?
                    Children(statements[0], "assignment_expression").FirstOrDefault(-1) : -1;
            regions ??= new(source.Bytes);
            bool replaces = parameters.Length == 1 && !tree[owner].HasError && !Modifier(owner, "partial") && !Modifier(method, "static") &&
                !Modifier(method, "virtual") && !Modifier(method, "override") && !Modifier(method, "abstract") &&
                !Children(owner, "type_parameter_list").Any() && !Children(method, "type_parameter_list").Any() &&
                Text(tree.Field(method, "returns")) == "void" && assignment >= 0 && Name(parameters[0]) == Text(tree.Field(assignment, "left")) &&
                Text(tree.Field(assignment, "operator")) == "=" && Kind(tree.Field(assignment, "right")).EndsWith("_literal", StringComparison.Ordinal) &&
                regions.At(tree[assignment].Start, tree[assignment].End).State == "always";
            yield return new(project, OutOwner(owner), Name(method), ParameterType(parameters[0]), replaces);
        }
    }

    public void UseOutHelpers(ILookup<(string Project, string Name), OutHelper>? helpers, string? project)
    {
        if (helpers == null || project == null || helpers.Count == 0) return;
        outHelpers = helpers;
        outProject = project;
    }

    private bool ReplacesOutArgument(int method, int argument)
    {
        if (outHelpers == null || outProject == null || !tree.Children(argument).Any(n => Kind(n) == "out")) return false;
        int arguments = tree[argument].Parent;
        if (Children(arguments, "argument").Count() != 1 || Name(argument).Length != 0) return false;
        int call = tree[arguments].Parent;
        if (Kind(tree[call].Parent) != "expression_statement" || Kind(call) != "invocation_expression") return false;
        int fn = tree.Field(call, "function"), receiver = tree.Field(fn, "expression");
        if (Kind(fn) != "member_access_expression" || Kind(receiver) != "identifier") return false;
        int owner = tree.Ancestors(method).FirstOrDefault(n => Kind(n) is "class_declaration" or "record_declaration", -1);
        if (owner < 0) return false;
        // Restrict the receiver to a primary constructor parameter. Reject a same-named declaration
        // anywhere in the method, including local, nested and deconstruction declarations.
        string name = Text(receiver);
        if (ReceiverDeclarations(name).Any(n => n > method && n < tree[method].Next)) return false;
        for (int node = method + 1; node < tree[method].Next; node++)
            if (Kind(node) == "tuple_pattern" && Children(node, "identifier").Any(part => Text(part) == name)) return false;
        int parameter = Children(owner, "parameter_list").SelectMany(n => Children(n, "parameter"))
            .FirstOrDefault(p => Name(p) == name, -1);
        if (parameter < 0) return false;
        string type = ParameterType(parameter), ns = OutNamespace(owner);
        if (!type.Contains('.') && ns.Length != 0) type = ns + "." + type;
        string value = Text(Named(argument).LastOrDefault(-1));
        int input = Parameters(method).FirstOrDefault(p => Name(p) == value, -1);
        if (input < 0) return false;
        var candidates = outHelpers[(outProject, Name(fn))]
            .Where(h => h.Owner == type && h.ParameterType == ParameterType(input)).Take(2).ToArray();
        return candidates.Length == 1 && candidates[0].Replaces;
    }

    private string OutOwner(int owner) => string.Join('.', new[] { OutNamespace(owner), Name(owner) }.Where(n => n.Length != 0));

    private string OutNamespace(int owner) => string.Join('.', tree.Ancestors(owner)
        .Where(n => Kind(n) is "namespace_declaration" or "class_declaration" or "record_declaration").Reverse().Select(n => Compact(Name(n)))
        .Prepend(Compact(Name(Children(0, "file_scoped_namespace_declaration").FirstOrDefault(-1)))).Where(n => n.Length != 0));
}
