using AstGrep;

namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private readonly SourceText source;
    private readonly SyntaxTree tree;
    private readonly Dictionary<string, string?> imports = new(StringComparer.Ordinal);
    private readonly HashSet<string> stars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Binding>> bindings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<int>> writes = new(StringComparer.Ordinal);
    private readonly List<(string Name, int Owner)> declaredTypes = [];
    private IReadOnlySet<(string Package, string Name)> projectTypes = null!;

    private sealed record Binding(int Name, int Declaration, int Scope, int Annotation, int Value, bool Mutable, bool Member);
    internal readonly record struct Call(int Receiver, string Method, int[] Arguments, bool NamedArguments);

    internal string Path { get; }
    private string Package { get; }
    internal IEnumerable<(string Package, string Name)> TopLevelTypes =>
        declaredTypes.Where(type => type.Owner == 0).Select(type => (Package, type.Name));

    internal KotlinDocument(SourceText source, SyntaxTree tree)
    {
        this.source = source;
        this.tree = tree;
        Path = source.Locate(0, 0).Path;
        Package = Text(Child(Child(0, "package_header"), "identifier"));
        for (int i = 1; i < tree.Count; i++)
        {
            switch (Kind(i))
            {
                case "import_header":
                    string name = Text(Child(i, "identifier"));
                    if (tree.Children(i).Any(c => Text(c) == "*")) { stars.Add(name); break; }
                    string alias = Text(Child(Child(i, "import_alias"), "type_identifier"));
                    string key = alias.Length != 0 ? alias : Short(name);
                    if (!imports.TryAdd(key, name) && imports[key] != name) imports[key] = null;
                    break;
                case "class_declaration" or "object_declaration" or "type_alias":
                    int declaration = Child(i, "type_identifier");
                    if (declaration >= 0) declaredTypes.Add((Text(declaration), Lexical(i)));
                    break;
                case "type_parameter":
                    int parameter = Child(i, "type_identifier");
                    int scope = tree.Ancestors(i).FirstOrDefault(n => IsCallable(n) || IsClass(n), 0);
                    if (parameter >= 0) declaredTypes.Add((Text(parameter), scope));
                    break;
                case "function_declaration":
                    AddBinding(Child(i, "simple_identifier"), i, Lexical(i), -1, -1, false, false);
                    break;
                case "parameter" or "class_parameter":
                    bool member = Kind(i) == "class_parameter" && Child(i, "binding_pattern_kind") >= 0;
                    int owner = Kind(i) == "class_parameter" ? tree.Ancestors(i).FirstOrDefault(IsClass, 0) : Callable(i);
                    AddBinding(Child(i, "simple_identifier"), i, owner, Type(i), -1,
                        Text(Child(i, "binding_pattern_kind")) == "var", member);
                    break;
                case "variable_declaration":
                    int parent = tree[i].Parent;
                    bool property = Kind(parent) == "property_declaration";
                    bool field = property && Kind(tree[parent].Parent) is "class_body" or "source_file";
                    int value = property ? Named(parent).SkipWhile(n => n != i).Skip(1).FirstOrDefault(-1) : -1;
                    AddBinding(Child(i, "simple_identifier"), parent, property ? Lexical(parent) : Lexical(i), Type(i), value,
                        !property || Text(Child(parent, "binding_pattern_kind")) == "var", field);
                    break;
                case "assignment" or "postfix_expression" or "prefix_expression":
                    if (Kind(i) != "assignment" && !tree.Children(i).Any(n => Text(n) is "++" or "--")) break;
                    int target = Named(i).FirstOrDefault(-1);
                    if (Kind(target) == "directly_assignable_expression" && Named(target).Take(2).ToArray() is [var nameNode] &&
                        Kind(nameNode) == "simple_identifier") target = nameNode;
                    string assigned = Kind(target) == "simple_identifier" ? Text(target).Trim('`') :
                        Receiver(target) is >= 0 and var receiver && Kind(receiver) == "this_expression" ? Member(target) : "";
                    if (assigned.Length != 0)
                    {
                        if (!writes.TryGetValue(assigned, out var sites)) writes[assigned] = sites = [];
                        sites.Add(target);
                    }
                    break;
            }
        }
    }

    internal int NamedNodeAt(int start, int end)
    {
        // Depth-first rows are ordered by start byte. When wrappers share a span,
        // keep the last named match and exclude the file root.
        int lo = 1, hi = tree.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (tree[mid].Start <= start) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo - 1; i > 0 && tree[i].Start == start; i--)
            if (tree[i].Named && tree[i].End == end) return i;
        return -1;
    }

    private void AddBinding(int name, int declaration, int scope, int annotation, int value, bool mutable, bool member)
    {
        if (name < 0 || scope < 0) return;
        if (!bindings.TryGetValue(Text(name), out var candidates)) bindings[Text(name)] = candidates = [];
        candidates.Add(new(name, declaration, scope, annotation, value, mutable, member));
    }

    private string Kind(int n) => n < 0 ? "" : tree.KindName(n);
    private string Text(int n) => n < 0 ? "" : source.Preview(tree[n].Start, tree[n].End, boundText: false);
    private IEnumerable<int> Named(int n) => tree.Children(n).Where(c => tree[c].Named && !tree[c].Extra);
    private int Child(int n, string kind)
    {
        if (n < 0) return -1;
        for (int i = n + 1; i < tree[n].Next; i = tree[i].Next)
            if (tree[i].Named && !tree[i].Extra && Kind(i) == kind) return i;
        return -1;
    }

    private int Type(int n)
    {
        if (n < 0) return -1;
        for (int i = n + 1; i < tree[n].Next; i = tree[i].Next)
            if (tree[i].Named && !tree[i].Extra && Kind(i) is "user_type" or "nullable_type" or "function_type") return i;
        return -1;
    }

    private bool Contains(int n, int child) => n >= 0 && child >= n && child < tree[n].Next;
    private bool Valid(int n)
    {
        if (n < 0 || tree[n].HasError || tree[n].Missing) return false;
        for (int i = tree[n].Parent; i >= 0; i = tree[i].Parent)
            if (tree[i].Kind == ushort.MaxValue) return false;
        return true;
    }

    private Location Locate(int n) => source.Locate(tree[n].Start, tree[n].End);
    private SourceMatch Capture(int n) => source.Match(tree[n].Start, tree[n].End, true);
    private static string Short(string name) => name[(name.LastIndexOf('.') + 1)..];

    private bool IsCallable(int n) => Kind(n) is "function_declaration" or "lambda_literal" or "anonymous_function" or "secondary_constructor" or "anonymous_initializer";
    private bool IsClass(int n) => Kind(n) is "class_declaration" or "object_declaration" or "object_literal";
    private int Callable(int n) => tree.Ancestors(n).FirstOrDefault(IsCallable, -1);
    private int ExtensionReceiver(int function) => Type(tree.Field(function, "receiver"));
    private int Lexical(int n) => tree.Ancestors(n).FirstOrDefault(a => IsCallable(a) || IsClass(a) ||
        Kind(a) is "class_body" or "statements" or "for_statement" or "catch_block", 0);

    private int Receiver(int n) => Kind(n) is "navigation_expression" or "directly_assignable_expression" ? Named(n).FirstOrDefault(-1) : -1;
    private string Member(int n) => Text(Child(Child(n, "navigation_suffix"), "simple_identifier"));
    internal Call? ReadCall(int n)
    {
        if (Kind(n) != "call_expression") return null;
        int callee = Named(n).FirstOrDefault(-1);
        int args = Child(Child(n, "call_suffix"), "value_arguments");
        var arguments = Named(args).Where(a => Kind(a) == "value_argument").ToArray();
        return new(Receiver(callee), Kind(callee) == "navigation_expression" ? Member(callee) : Text(callee),
            arguments.Select(a => Named(a).LastOrDefault(-1)).ToArray(),
            arguments.Any(a => tree.Children(a).Any(c => Text(c) == "=")));
    }

    private Binding? Lookup(int n)
    {
        bool explicitMember = Kind(n) == "navigation_expression" && Kind(Receiver(n)) == "this_expression" && Text(Receiver(n)) == "this";
        if (!explicitMember && Kind(n) is not ("simple_identifier" or "interpolated_identifier")) return null;
        if (!bindings.TryGetValue(explicitMember ? Member(n) : Text(n).Trim('`'), out var candidates)) return null;
        int currentClass = tree.Ancestors(n).FirstOrDefault(IsClass, -1);
        if (explicitMember && tree.Ancestors(n).TakeWhile(i => i != currentClass).Any(i =>
            Kind(i) is "lambda_literal" or "anonymous_function" || Kind(i) == "function_declaration" && ExtensionReceiver(i) >= 0)) return null;
        Binding? best = null;
        foreach (var binding in candidates)
        {
            if (explicitMember && (!binding.Member || currentClass < 0 || !Contains(currentClass, binding.Declaration))) continue;
            if (!Contains(binding.Scope, n) || Contains(binding.Declaration, n) ||
                !binding.Member && binding.Declaration > n && Kind(binding.Declaration) != "function_declaration") continue;
            if (best == null || binding.Scope > best.Scope || binding.Scope == best.Scope && binding.Name > best.Name) best = binding;
        }
        return best;
    }

    private int ConstantValue(int n) => LiteralBinding(n, includeLocals: false)?.Value ?? -1;

    private Binding? LiteralBinding(int n, bool includeLocals)
    {
        if (Kind(n) is not ("simple_identifier" or "interpolated_identifier") ||
            !bindings.TryGetValue(Text(n), out var candidates)) return null;
        if (LiteralLookup(n) is {} binding)
        {
            if (binding.Value < 0) return null;
            if (ConstantDeclaration(binding.Declaration)) return binding.Mutable ? null : binding;
            if (!includeLocals || binding.Member || Callable(binding.Declaration) != Callable(n)) return null;
            return InitialValueAvailable(binding, n) ? binding : null;
        }
        int owner = tree.Ancestors(n).FirstOrDefault(IsClass, -1);
        if (owner < 0) return null;
        var companions = candidates.Where(b => b.Value >= 0 && !b.Mutable && ConstantDeclaration(b.Declaration) &&
            tree.Ancestors(b.Declaration).FirstOrDefault(a => Kind(a) == "companion_object", -1) is >= 0 and var companion &&
            tree.Ancestors(companion).FirstOrDefault(IsClass, -1) == owner).ToArray();
        return companions.Length == 1 ? companions[0] : null;
    }

    private bool ConstantDeclaration(int declaration) => Kind(declaration) == "property_declaration" &&
        Named(Child(declaration, "modifiers")).Any(c => Text(c) == "const");

    private bool Changed(Binding binding, int site) => writes.TryGetValue(Text(binding.Name), out var changed) &&
        changed.Any(n => n > binding.Declaration && n < site && Callable(n) == Callable(site) && Lookup(n)?.Name == binding.Name);

    private bool InitialValueAvailable(Binding binding, int site)
    {
        if (!binding.Mutable) return !Changed(binding, site);
        if (Kind(binding.Declaration) != "property_declaration" || Kind(binding.Scope) != "statements") return false;
        if (!writes.TryGetValue(Text(binding.Name), out var targets)) return true;
        foreach (int target in targets)
        {
            if (target <= binding.Declaration || Lookup(target)?.Name != binding.Name) continue;
            // A nested callable can execute out of order. A later loop write can reach the next iteration.
            if (target < site || Callable(target) != Callable(site)) return false;
            if (tree.Ancestors(site).TakeWhile(a => a != binding.Scope).Any(a =>
                Kind(a) is "for_statement" or "while_statement" or "do_while_statement" && Contains(a, target))) return false;
        }
        return true;
    }

    private bool Exact(string observed, string canonical, int site, bool type = false, bool frameworkStars = false)
    {
        observed = observed.Split('<')[0].TrimEnd('?').Trim();
        string first = observed.Split('.')[0];
        if ((!type && bindings.TryGetValue(first, out var candidates) && candidates.Any(b =>
                Contains(b.Scope, site) && !Contains(b.Declaration, site) && (b.Member || b.Declaration < site || Kind(b.Declaration) == "function_declaration"))) ||
            declaredTypes.Any(t => t.Name == first && Contains(t.Owner, site)) ||
            projectTypes.Contains((Package, first))) return false;
        if (observed == canonical) return true;
        if (imports.TryGetValue(first, out string? imported))
            return imported != null && canonical == imported + observed[first.Length..];
        if (stars.Count == 1 && canonical == stars.Single() + "." + observed) return true;
        int separator = canonical.LastIndexOf('.');
        if (observed != canonical[(separator + 1)..]) return false;
        string ns = canonical[..separator];
        if (frameworkStars && stars.Contains(ns) && !stars.Any(package => package != ns &&
            (type ? projectTypes.Contains((package, observed)) : functions?.ContainsKey(Qualified(package, observed)) == true)))
            return true;
        return (ns == "kotlin" && observed is "String" or "Int" or "Long" or "Boolean" or "Short" or "Byte") ||
            (stars.Count == 0 && ns == "java.lang" && observed is "Runtime" or "ProcessBuilder");
    }

    private bool Static(int node, string canonical, int site) => node >= 0 && Exact(Text(node), canonical, site);
    private bool Is(int n, string canonical, int depth = 0)
    {
        if (n < 0 || depth >= 12) return false;
        if (Kind(n) == "parenthesized_expression" || Kind(n) == "postfix_expression" && Text(n).EndsWith("!!", StringComparison.Ordinal))
            return Is(Named(n).FirstOrDefault(-1), canonical, depth + 1);
        if (Kind(n) is "as_expression" or "type_cast_expression") return Exact(Text(Type(n)), canonical, n, type: true);
        if (Lookup(n) is {} binding)
        {
            if (Changed(binding, n)) return false;
            if (binding.Annotation >= 0) return Exact(Text(binding.Annotation), canonical, n, type: true);
            return !binding.Member && !binding.Mutable && Callable(binding.Declaration) == Callable(n) &&
                binding.Value >= 0 && Is(binding.Value, canonical, depth + 1);
        }
        if (ReadCall(n) is not {} call) return false;
        if (ResolveFunction(n, call) is { Function: { ReturnType: >= 0 } helper } &&
            helper.Document.Exact(helper.Document.Text(helper.ReturnType), canonical, helper.Declaration, type: true)) return true;
        if (call.NamedArguments) return false;
        int callee = Named(n).FirstOrDefault(-1);
        if (Exact(Text(callee), canonical, n) && (canonical != "java.net.URL" ||
            call.Arguments is [var arg] && !KnownNonString(arg))) return true;
        bool Owned(string type) => Is(call.Receiver, type, depth + 1);
        bool Owner(string type) => Static(call.Receiver, type, n);
        return canonical switch
        {
            "java.lang.ProcessBuilder" => call.Method is "command" or "directory" or "redirectErrorStream" or "redirectInput" or "redirectOutput" or "redirectError" or "inheritIO" && Owned(canonical),
            "java.lang.Runtime" => call.Method == "getRuntime" && call.Arguments.Length == 0 && Owner(canonical),
            "java.sql.Connection" => call.Method == "getConnection" &&
                (Owner("java.sql.DriverManager") || Owned("javax.sql.DataSource") || Owned("javax.sql.PooledConnection") || Owned("javax.sql.XAConnection")),
            "java.sql.Statement" => call.Method == "createStatement" && Owned("java.sql.Connection"),
            "java.sql.PreparedStatement" => call.Method == "prepareStatement" && Owned("java.sql.Connection"),
            "java.sql.CallableStatement" => call.Method == "prepareCall" && Owned("java.sql.Connection"),
            "javax.sql.PooledConnection" => call.Method == "getPooledConnection" && Owned("javax.sql.ConnectionPoolDataSource"),
            "javax.sql.XAConnection" => call.Method == "getXAConnection" && Owned("javax.sql.XADataSource"),
            "java.nio.file.Path" => (call.Method == "of" && Owner(canonical)) || (call.Method == "get" && Owner("java.nio.file.Paths")) ||
                (call.Method is "resolve" or "resolveSibling" or "normalize" or "toAbsolutePath") && Owned(canonical),
            "java.net.URI" => call.Method == "create" && Owner(canonical),
            "java.net.URL" => call.Method == "toURL" && call.Arguments.Length == 0 && Owned("java.net.URI"),
            "java.net.URLConnection" => call.Method == "openConnection" && call.Arguments.Length == 0 && Owned("java.net.URL"),
            "java.net.http.HttpClient" => call.Method == "newHttpClient" && Owner(canonical) ||
                call.Method == "build" && Owned(canonical + ".Builder"),
            "java.net.http.HttpClient.Builder" => call.Method == "newBuilder" && Owner("java.net.http.HttpClient") ||
                (call.Method is "authenticator" or "connectTimeout" or "cookieHandler" or "executor" or "followRedirects" or
                    "priority" or "proxy" or "sslContext" or "sslParameters" or "version") && Owned(canonical),
            "okhttp3.OkHttpClient" => call.Method == "build" && Owned(canonical + ".Builder"),
            "okhttp3.OkHttpClient.Builder" => call.Method == "newBuilder" && Owned("okhttp3.OkHttpClient"),
            "okhttp3.Call" => call.Method == "newCall" && Owned("okhttp3.OkHttpClient"),
            "javax.net.ssl.SSLContext" => call.Method is "getInstance" or "getDefault" && Owner(canonical),
            "javax.xml.parsers.DocumentBuilderFactory" or "javax.xml.parsers.SAXParserFactory" =>
                call.Method is "newInstance" or "newDefaultInstance" or "newNSInstance" && Owner(canonical),
            "javax.xml.parsers.DocumentBuilder" => call.Method == "newDocumentBuilder" && Owned("javax.xml.parsers.DocumentBuilderFactory"),
            "javax.xml.parsers.SAXParser" => call.Method == "newSAXParser" && Owned("javax.xml.parsers.SAXParserFactory"),
            "javax.script.ScriptEngine" => call.Method is "getEngineByName" or "getEngineByExtension" or "getEngineByMimeType" && Owned("javax.script.ScriptEngineManager"),
            "jakarta.servlet.http.Part" => call.Method == "getPart" && Owned("jakarta.servlet.http.HttpServletRequest"),
            "javax.servlet.http.Part" => call.Method == "getPart" && Owned("javax.servlet.http.HttpServletRequest"),
            "com.auth0.jwt.JWTCreator.Builder" => call.Method == "create" && Owner("com.auth0.jwt.JWT") ||
                call.Method.StartsWith("with", StringComparison.Ordinal) && Owned(canonical),
            "com.auth0.jwt.interfaces.Verification" => call.Method == "require" && Owner("com.auth0.jwt.JWT") ||
                (call.Method.StartsWith("with", StringComparison.Ordinal) || call.Method.StartsWith("accept", StringComparison.Ordinal)) && Owned(canonical),
            "com.auth0.jwt.JWTVerifier" or "com.auth0.jwt.interfaces.JWTVerifier" => call.Method == "build" && Owned("com.auth0.jwt.interfaces.Verification"),
            "org.springframework.web.reactive.function.client.WebClient" =>
                call.Method == "create" && Owner(canonical) || call.Method == "build" && Owned(canonical + ".Builder"),
            "org.springframework.web.reactive.function.client.WebClient.Builder" =>
                call.Method == "builder" && Owner("org.springframework.web.reactive.function.client.WebClient") ||
                call.Method == "mutate" && Owned("org.springframework.web.reactive.function.client.WebClient") ||
                (call.Method is "baseUrl" or "defaultHeader" or "defaultHeaders" or "clone" or "defaultCookie" or "defaultCookies" or
                    "clientConnector" or "defaultRequest" or "filter" or "filters" or "exchangeFunction" or "exchangeStrategies" or
                    "uriBuilderFactory" or "codecs" or "observationRegistry" or "observationConvention") && Owned(canonical),
            "org.springframework.web.reactive.function.client.WebClient.RequestHeadersUriSpec" =>
                call.Method is "get" or "head" or "delete" or "options" && Owned("org.springframework.web.reactive.function.client.WebClient"),
            "org.springframework.web.reactive.function.client.WebClient.RequestBodyUriSpec" =>
                call.Method is "post" or "put" or "patch" or "method" && Owned("org.springframework.web.reactive.function.client.WebClient"),
            "org.jetbrains.exposed.v1.jdbc.JdbcTransaction" => call.Method == "current" &&
                Owner("org.jetbrains.exposed.v1.jdbc.transactions.TransactionManager"),
            _ => false
        };
    }

    private bool KnownNonString(int n) => Kind(n) is "integer_literal" or "real_literal" or "boolean_literal" or "lambda_literal" or "anonymous_function" ||
        Lookup(n) is { Annotation: >= 0 } b && !Exact(Text(b.Annotation), "kotlin.String", n, type: true);
}
