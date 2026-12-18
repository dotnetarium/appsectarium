namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private IReadOnlyDictionary<string, KotlinFunction[]> functions = null!;

    internal sealed record KotlinFunction(KotlinDocument Document, int Declaration, KotlinParameter[]? Parameters,
        bool FilePrivate, int ReturnType, int[]? ParameterSlots, Location Location);

    internal readonly record struct BoundFunction(KotlinFunction Function, BoundArgument[] Arguments)
    {
        internal Location Location => Function.Location;

        internal BoundArgument? ArgumentFor(int identifier)
        {
            int slot = Array.FindIndex(Function.Parameters!, p => p.Identifier == identifier);
            return slot < 0 ? null : Arguments[slot];
        }

        // A parameter slot belongs to the declaration. Its caller index can differ or be absent.
        internal int[]? ArgumentSlots
        {
            get
            {
                if (Function.ParameterSlots is not {} slots) return null;
                List<int> indices = [];
                foreach (int slot in slots)
                {
                    var argument = Arguments[slot];
                    if (!argument.IsDefault) indices.Add(argument.ArgumentIndex);
                    else if (argument.Value.State != "known") return null;
                }
                return [.. indices];
            }
        }
    }

    internal void SetProject(IReadOnlyDictionary<string, KotlinFunction[]> definitions,
        JavaProject java, ILookup<string, KotlinParent> inheritance)
    {
        functions = definitions;
        javaTypes = java;
        kotlinParents = inheritance;
    }

    internal IEnumerable<(string Name, KotlinFunction Function)> TopLevelFunctions()
    {
        if (Path.EndsWith(".kts", StringComparison.OrdinalIgnoreCase)) yield break;
        foreach (int declaration in Named(0).Where(n => Kind(n) == "function_declaration"))
        {
            int name = Child(declaration, "simple_identifier");
            if (name < 0) continue;
            bool filePrivate = Named(Child(declaration, "modifiers")).Any(n => Kind(n) == "visibility_modifier" && Text(n) == "private");
            var signature = Named(Child(declaration, "modifiers")).Any(n => Text(n) is "expect" or "external")
                ? null : Signature(declaration);
            int returnType = Type(declaration);
            int[]? transfer = signature != null && returnType >= 0 && Exact(Text(returnType), "kotlin.String", declaration, type: true)
                ? ReturnSlots(declaration, signature) : null;
            string canonical = Qualified(Package, Text(name));
            yield return (canonical, new(this, declaration, signature, filePrivate, returnType, transfer, Locate(declaration)));
        }
    }

    internal BoundFunction? ResolveFunction(int site, Call call)
    {
        if (functions == null || call.Receiver >= 0) return null;
        int callee = Named(site).FirstOrDefault(-1);
        if (Lookup(callee) is {} b && (b.Scope != 0 || Kind(b.Declaration) != "function_declaration")) return null;
        string name = call.Method;
        if (Lookup(callee) != null && imports.ContainsKey(name)) return null;
        string? canonical = imports.TryGetValue(name, out var imported) ? imported : Qualified(Package, name);
        if (canonical == null || !functions.TryGetValue(canonical, out var owners)) return null;
        var selected = owners.Where(f => !f.FilePrivate || f.Document == this).ToArray();
        if (selected is not [{ Parameters: {} signature } function] ||
            BindArguments(site, call, function.Document, signature) is not {} arguments) return null;
        return new(function, arguments);
    }

    private int StringResult(KotlinFunction function)
    {
        if (function.ReturnType >= 0)
            return function.ParameterSlots == null ? -1 : ReturnExpression(function.Declaration, simpleLocals: true);

        // Only expression bodies can infer a non-Unit return type. Check their shape on demand.
        int body = Child(function.Declaration, "function_body");
        if (body < 0 || !tree.Children(body).Any(n => Kind(n) == "=") ||
            ReturnSlots(function.Declaration, function.Parameters!) == null) return -1;
        return ReturnExpression(function.Declaration);
    }

    private static string Qualified(string package, string name) => package.Length == 0 ? name : package + "." + name;

    private int[]? ReturnSlots(int declaration, KotlinParameter[] parameters)
    {
        if (tree[declaration].End - tree[declaration].Start > 8192) return null;
        var mapped = new HashSet<int>();
        return BindResult(ReturnExpression(declaration), 0) ? mapped.Order().ToArray() : null;

        bool BindResult(int n, int depth)
        {
            if (depth >= MaxDepth || !Valid(n)) return false;
            if (Lookup(n) is {} binding)
            {
                int slot = Array.FindIndex(parameters, p => p.Identifier == binding.Name);
                if (slot >= 0 && binding.Annotation >= 0 && Exact(Text(binding.Annotation), "kotlin.String", declaration, type: true))
                {
                    mapped.Add(slot);
                    return true;
                }
                int local = ImmutableValue(n);
                return local != n && BindResult(local, depth + 1);
            }
            return Kind(n) switch
            {
                "string_literal" => Named(n).Where(i => Kind(i) is "interpolated_identifier" or "interpolated_expression")
                    .All(i => BindResult(i, depth + 1)),
                "additive_expression" when tree.Children(n).Any(i => Text(i) == "+") => Named(n).All(i => BindResult(i, depth + 1)),
                "interpolated_expression" or "parenthesized_expression" => BindResult(Named(n).FirstOrDefault(-1), depth + 1),
                "integer_literal" or "real_literal" or "character_literal" or "boolean_literal" => true,
                _ => false
            };
        }
    }

    private int ReturnExpression(int declaration, bool simpleLocals = false)
    {
        int expression = Named(Child(declaration, "function_body")).FirstOrDefault(-1);
        if (Kind(expression) != "statements") return expression;
        int[] statements = Named(expression).ToArray();
        if (statements.Length == 0 || Kind(statements[^1]) != "jump_expression" ||
            !tree.Children(statements[^1]).Any(n => Text(n) == "return")) return -1;
        foreach (int local in statements.AsSpan(..^1))
        {
            if (Kind(local) != "property_declaration") return -1;
            if (!simpleLocals) continue;
            // Even an unused initializer runs before the return and can recurse or exit early.
            if (Text(Child(local, "binding_pattern_kind")) != "val") return -1;
            for (int node = local + 1; node < tree[local].Next; node++)
                if (Kind(node) is "call_expression" or "jump_expression" or "property_delegate") return -1;
        }
        return Named(statements[^1]).ToArray() is [var returned] ? returned : -1;
    }
}
