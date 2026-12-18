namespace Appsectarium;

internal sealed partial class JavaDocument
{
    private const string SpringWeb = "org.springframework.web.bind.annotation.";
    private const string SpringSourceEngine = "mehscan java-spring-mvc-parameter-summary 1";
    private const string SpringParameterRule = "java-spring-mvc-parameter-source";
    private const string SpringMultipartRule = "java-spring-multipart-content-source";
    private const string MultipartType = "org.springframework.web.multipart.MultipartFile";

    private static readonly string[] Mapping = ["RequestMapping", "GetMapping", "PostMapping", "PutMapping", "DeleteMapping", "PatchMapping"];
    private static readonly (string Annotation, string Role)[] BindingAnnotations =
    [
        ("RequestBody", "request_body"), ("RequestParam", "request_parameter"), ("PathVariable", "path_variable"),
        ("RequestHeader", "request_header"), ("CookieValue", "request_cookie"), ("RequestPart", "multipart_part"),
        ("ModelAttribute", "model_attribute")
    ];

    private bool AnnotationIs(int annotation, string canonical) =>
        Kind(annotation) is "annotation" or "marker_annotation" && TypeMatches(FieldText(annotation, "name"), canonical, annotation);
    private IEnumerable<int> Annotations(int declaration) =>
        Named(Named(declaration).FirstOrDefault(n => Kind(n) == "modifiers", -1));

    private bool IsSpringRoute(int annotation) => Mapping.Any(mapping => AnnotationIs(annotation, SpringWeb + mapping));
    private bool IsSpringEndpoint(int method) => Annotations(method).Any(IsSpringRoute);
    private IEnumerable<int> Parameters(int method) => Named(Field(method, "parameters")).Where(n => Kind(n) is "formal_parameter" or "spread_parameter");

    private readonly Dictionary<int, InputBinding> parameterSources = [];
    private sealed record InputBinding(JavaEvidence Evidence, PathStep[] Steps);

    private void CollectIngress()
    {
        foreach (int call in operations)
        {
            string member = Operation(call);
            if (member is not ("getParameter" or "getHeader" or "getPathInfo" or "getReader" or "getInputStream" or "getCookies") ||
                !ServletReceiver(Receiver(call), "HttpServletRequest") || observations.ContainsKey(("java-http-request-data", call))) continue;
            int[] args = Args(call);
            if (member is "getParameter" or "getHeader" ? args.Length != 1 : args.Length != 0) continue;
            Add(call, "java-http-request-data", "source", "http_request_data", args.Length == 0 ? [] : new() { ["name"] = args[0] },
                ["CWE-20"], ["http", "request", "attacker-controlled", "servlet"], "medium", AstGrepEngine);
        }
        if (!imports.Any(import => import.StartsWith(SpringWeb, StringComparison.Ordinal)) &&
            !wildcardImports.Contains(SpringWeb[..^1]) && !tree.Source.Contains((byte)'@')) return;
        foreach (int method in methods)
        {
            if (!Valid(method) || !IsSpringEndpoint(method)) continue;
            var routes = Annotations(method).Where(IsSpringRoute).ToArray();
            var authorization = routes.Any(MutationMapping) ? SpringAuthorizationFacts(method) : [];
            foreach (int annotation in routes)
            {
                const string rule = "java-http-entrypoint";
                if (!observations.ContainsKey((rule, annotation)))
                {
                    int route = AnnotationValue(annotation, "path");
                    if (route < 0) route = AnnotationValue(annotation, "value");
                    Add(annotation, rule, "entrypoint", "http_request_handling", route < 0 ? [] : new() { ["route"] = route },
                        ["CWE-306", "CWE-862"], ["http", "entrypoint", "spring"], "high", AstGrepEngine);
                }
                if (authorization.Length > 0 && MutationMapping(annotation) && observations.TryGetValue((rule, annotation), out var routeEvidence))
                    observations[(rule, annotation)] = routeEvidence with
                    {
                        Item = routeEvidence.Item with { Context = routeEvidence.Item.Context with { OperandFacts = authorization } }
                    };
            }
            foreach (int parameter in Parameters(method))
            {
                int name = Field(parameter, "name"), type = Field(parameter, "type");
                if (name < 0 || type < 0) continue;
                var binding = BindingAnnotations.FirstOrDefault(b => Annotations(parameter).Any(n => AnnotationIs(n, SpringWeb + b.Annotation)));
                if (binding.Role == null) continue;
                bool multipart = binding.Role is "multipart_part" or "request_parameter" && TypeMatches(Text(type), MultipartType, parameter);
                var observation = Add(name, multipart ? SpringMultipartRule : SpringParameterRule, "source", multipart ? "uploaded_file_content" : "http_request_data",
                    new() { ["parameter"] = name, ["type"] = type }, [multipart ? "CWE-434" : "CWE-20"],
                    ["http", "request", "attacker-controlled", "spring-mvc", "model-binding", binding.Role], "medium", SpringSourceEngine, evaluate: false);
                if (observation != null) parameterSources[name] = new(observation, []);
            }
        }
    }

    internal IEnumerable<(int Start, int End, string Symbol, string[] Calls, string? HttpMethod, int RouteStart)> MutationHandlers(
        HashSet<int> springRoutes, HashSet<int> jaxRsRoutes)
    {
        foreach (int method in methods)
        {
            if (!Valid(method) || Field(method, "body") < 0) continue;
            int anchor = method;
            string? verb = null;
            int route = Annotations(method).FirstOrDefault(annotation => springRoutes.Contains(tree[annotation].Start) && MutationMapping(annotation), -1);
            if (route < 0)
            {
                anchor = Annotations(method).FirstOrDefault(annotation => jaxRsRoutes.Contains(tree[annotation].Start) &&
                    JaxRsMethod(annotation) is "POST" or "PUT" or "PATCH" or "DELETE", -1);
                if (anchor < 0) continue;
                route = anchor;
                verb = JaxRsMethod(anchor);
            }
            string[] calls = OperationsInMethod(method).Where(call => Reach(call).State == "reachable")
                .Select(Operation).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).Take(64).ToArray();
            // A handler that only returns fixed text has no state change to review.
            // Keep other bodies open, including assignments and unresolved calls.
            int[] statements = Named(Field(method, "body")).ToArray();
            if (calls.Length == 0 && statements is [var statement] && Kind(statement) == "return_statement" &&
                Literal(Named(statement).FirstOrDefault(-1)).Value is StringLiteral) continue;
            yield return (tree[anchor].Start, tree[method].End, FieldText(method, "name"), calls, verb, tree[route].Start);
        }
    }

    private bool MutationMapping(int annotation)
    {
        string name = ShortName(FieldText(annotation, "name"));
        if (name is "PostMapping" or "PutMapping" or "PatchMapping" or "DeleteMapping") return true;
        if (name != "RequestMapping") return false;
        int method = AnnotationValue(annotation, "method");
        return (Kind(method) == "element_value_array_initializer" ? Named(method) : [method]).Any(value =>
            new[] { "POST", "PUT", "PATCH", "DELETE" }.Any(verb => IsConstant(value, SpringWeb + "RequestMethod", verb)));
    }
}
