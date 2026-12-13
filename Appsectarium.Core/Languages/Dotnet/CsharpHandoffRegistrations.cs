namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public sealed record StartupBuilder(string Project, string Path, string Name);
    public sealed record Registration(StartupBuilder? Builder, HandoffOwner Scope, string Contract, string? Implementation, SourceMatch Site);
    private sealed record StartupApp(StartupBuilder Builder, int Build);

    private Dictionary<string, StartupApp> ReadRegistrations(HandoffFile result, string project, ImportScope imports, HashSet<string> assigned)
    {
        Dictionary<string, StartupApp> apps = new(StringComparer.Ordinal);
        ReadOnlySpan<byte> bytes = source.Bytes;
        if (bytes.IndexOf("Services"u8) < 0 && bytes.IndexOf("CreateBuilder"u8) < 0 &&
            bytes.IndexOf("ServiceDescriptor"u8) < 0 && bytes.IndexOf("RemoveAll"u8) < 0) return apps;
        Dictionary<string, StartupBuilder> builders = new(StringComparer.Ordinal);
        Dictionary<string, int> builds = new(StringComparer.Ordinal);
        foreach (int statement in Children(0, "global_statement"))
        foreach (int local in Children(statement, "local_declaration_statement"))
        foreach (int declaration in Children(local, "variable_declaration"))
        foreach (int variable in Children(declaration, "variable_declarator"))
        {
            string name = Name(variable);
            int init = Initializer(variable), fn = tree.Field(init, "function");
            if (assigned.Contains(name) || Kind(init) != "invocation_expression") continue;
            if (!declaredTypes.Contains("WebApplication") && Compact(Text(fn)) is
                "WebApplication.CreateBuilder" or "Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder")
                builders[name] = new(project, file.Relative, name);
            else
            {
                int receiver = tree.Field(fn, "expression");
                bool app = Name(fn) == "Build";
                bool services = Name(fn) == "BuildServiceProvider" && Name(receiver) == "Services";
                if (!(app || services) || !builders.TryGetValue(Text(services ? tree.Field(receiver, "expression") : receiver), out var builder))
                    continue;
                if (app) apps[name] = new(builder, init);
                builds.TryAdd(builder.Name, tree[init].Start);
                result.BuiltProviders.Add(builder);
            }
        }
        result.Builders.AddRange(builders.Values);
        HandoffOwner? scope = null;
        foreach (int call in invocations)
        {
            int fn = tree.Field(call, "function");
            if (Kind(fn) != "member_access_expression") continue;
            int name = tree.Field(fn, "name");
            var (method, types) = GenericName(name);
            bool add = method is "AddScoped" or "AddSingleton" or "AddTransient";
            bool mutation = method is "Replace" or "RemoveAll" or "RemoveAllKeyed" or "Clear" or "Insert" or "Remove" or "RemoveAt" or "Add" or "TryAdd" or "TryAddEnumerable";
            if (!add && !mutation && method is not ("TryAddScoped" or "TryAddSingleton" or "TryAddTransient" or
                "AddKeyedScoped" or "AddKeyedSingleton" or "AddKeyedTransient")) continue;
            int receiver = tree.Field(fn, "expression");
            StartupBuilder? builder = Name(receiver) == "Services" ? builders.GetValueOrDefault(Text(tree.Field(receiver, "expression"))) : null;
            var args = Children(tree.Field(call, "arguments"), "argument").Select(a => Named(a).LastOrDefault(-1)).ToArray();
            if (mutation && types.Length == 0 && args.Length == 1 && Kind(args[0]) == "invocation_expression")
            {
                int factory = tree.Field(args[0], "function");
                if (Text(tree.Field(factory, "expression")) is "ServiceDescriptor" or "Microsoft.Extensions.DependencyInjection.ServiceDescriptor")
                    (_, types) = GenericName(tree.Field(factory, "name"));
            }
            // Generic registrations and descriptor edits in helpers can contradict the startup registration.
            // Bare collection mutations only count on a known builder's own Services collection.
            if (mutation && types.Length == 0 && builder == null) continue;
            int statement = tree[call].Parent;
            bool direct = add && builder != null && Kind(statement) == "expression_statement" &&
                Kind(tree[statement].Parent) == "global_statement" && Kind(tree[tree[statement].Parent].Parent) == "compilation_unit" &&
                tree[call].Start < builds.GetValueOrDefault(builder.Name, int.MaxValue);
            string? implementation = null;
            if (direct && types.Length == 2 && args.Length == 0) implementation = types[1];
            else if (direct && types.Length == 1 && args.Length == 1 && Kind(args[0]) == "lambda_expression")
            {
                int body = tree.Field(args[0], "body");
                if (Kind(body) == "object_creation_expression") implementation = HandoffType(tree.Field(body, "type"));
            }
            scope ??= new("<startup>", [], false, imports, project, false);
            result.Registrations.Add(new(builder, scope, types.FirstOrDefault() ?? "", implementation,
                new(implementation ?? method, source.Locate(tree[call].Start, tree[call].End))));
        }
        return apps;
    }

    private (string Name, string[] Types) GenericName(int name) => Kind(name) == "generic_name"
        ? (Text(Children(name, "identifier").FirstOrDefault(-1)),
            Children(name, "type_argument_list").SelectMany(Named).Select(t => TypeName(Text(t))).ToArray())
        : (Text(name), []);
}
