namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    // Only a direct startup statement can break a tie. Other registrations can veto it.
    private void ReadRegistrations(HandoffFile result, string project, ImportScope imports, HashSet<string> assigned)
    {
        ReadOnlySpan<byte> bytes = source.Bytes;
        if (bytes.IndexOf("Scoped"u8) < 0 && bytes.IndexOf("Singleton"u8) < 0 && bytes.IndexOf("Transient"u8) < 0) return;
        HandoffOwner? scope = null;
        foreach (int call in invocations)
        {
            int fn = tree.Field(call, "function");
            if (Kind(fn) != "member_access_expression") continue;
            int name = tree.Field(fn, "name");
            string method = Kind(name) == "generic_name" ? Text(Children(name, "identifier").FirstOrDefault(-1)) : Text(name);
            if (method is not ("AddScoped" or "AddSingleton" or "AddTransient" or
                "TryAddScoped" or "TryAddSingleton" or "TryAddTransient" or
                "AddKeyedScoped" or "AddKeyedSingleton" or "AddKeyedTransient")) continue;

            var types = Children(name, "type_argument_list").SelectMany(Named).Select(t => TypeName(Text(t))).ToArray();
            int statement = tree[call].Parent;
            bool direct = method is "AddScoped" or "AddSingleton" or "AddTransient" && types.Length == 2 &&
                !Children(tree.Field(call, "arguments"), "argument").Any() && Kind(statement) == "expression_statement" &&
                Kind(tree[statement].Parent) == "global_statement" && Kind(tree[tree[statement].Parent].Parent) == "compilation_unit" &&
                StartupServices(tree.Field(fn, "expression"), call, assigned);
            scope ??= new("<startup>", [], false, imports, project, false);
            result.Registrations.Add(new(project, scope, types.FirstOrDefault() ?? "", direct ? types[1] : null));
        }
    }

    private bool StartupServices(int receiver, int call, HashSet<string> assigned)
    {
        if (Kind(receiver) != "member_access_expression" || Name(receiver) != "Services") return false;
        string builder = Text(tree.Field(receiver, "expression"));
        if (!Identifier(builder) || assigned.Contains(builder) || declaredTypes.Contains("WebApplication")) return false;
        foreach (int statement in Children(0, "global_statement").TakeWhile(n => n < call))
        foreach (int local in Children(statement, "local_declaration_statement"))
        foreach (int declaration in Children(local, "variable_declaration"))
        foreach (int variable in Children(declaration, "variable_declarator"))
        {
            if (Name(variable) != builder) continue;
            int init = Children(variable, "invocation_expression").FirstOrDefault(-1);
            return init >= 0 && Compact(Text(tree.Field(init, "function"))) is
                "WebApplication.CreateBuilder" or "Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder";
        }
        return false;
    }
}
