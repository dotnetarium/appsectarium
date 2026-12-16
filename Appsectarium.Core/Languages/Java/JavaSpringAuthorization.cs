using System.Text.RegularExpressions;

namespace Appsectarium;

internal sealed partial class JavaDocument
{
    internal const string SpringAuthorityRole = "java_spring_authority_policy";
    internal const string SpringMethodSecurityRole = "java_spring_method_security";
    internal const string SpringSecurityConditionRole = "java_spring_method_security_condition";
    internal static readonly string[] SpringAuthorizationChecks =
        ["effective_method_security", "caller_authority", "per_route_resource_and_operation"];

    private const string PreAuthorize = "org.springframework.security.access.prepost.PreAuthorize";
    private const string MethodSecurity = "org.springframework.security.config.annotation.method.configuration.";
    private const string SpringConfiguration = "org.springframework.context.annotation.";
    private const string BootCondition = "org.springframework.boot.autoconfigure.condition.";

    internal sealed record SpringMethodSecurity(string Module, OperandFact Declaration, OperandFact[] Conditions);

    [GeneratedRegex("\\A\\s*(hasAuthority|hasAnyAuthority)\\s*\\(\\s*('[A-Za-z0-9_:.@/\\-]+')\\s*(,\\s*('[A-Za-z0-9_:.@/\\-]+')\\s*)*\\)\\s*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralSpringAuthorities();

    private static string SpringSourceModule(string path)
    {
        int source = path.IndexOf("/src/main/java/", StringComparison.Ordinal);
        return source >= 0 ? path[..source] : "";
    }

    private OperandFact[] SpringAuthorizationFacts(int method)
    {
        var facts = new List<OperandFact>();
        if (SpringAuthorityPolicy(method) is {} policy)
        {
            facts.Add(policy);
            foreach (var config in project.SpringMethodSecurityIn(SpringSourceModule(Path)))
            {
                facts.Add(config.Declaration);
                facts.AddRange(config.Conditions);
            }
        }
        facts.AddRange(SpringResourceGuardFacts(method));
        return [.. facts];
    }

    private OperandFact? SpringAuthorityPolicy(int method)
    {
        var annotations = Annotations(method).Where(a => AnnotationIs(a, PreAuthorize)).ToArray();
        if (annotations.Length == 0)
        {
            int owner = Ancestor(method, TypeDeclaration);
            if (Named(owner).Any(n => Kind(n) is "superclass" or "super_interfaces")) return null;
            annotations = Annotations(owner).Where(a => AnnotationIs(a, PreAuthorize)).ToArray();
        }
        if (annotations is not [int policy] || RepositoryQueryText(AnnotationValue(policy, "value"), forProof: true) is not
            { Length: > 0 and <= 2048 } expression) return null;
        var match = LiteralSpringAuthorities().Match(expression);
        if (!match.Success || match.Groups[1].Value == "hasAuthority" && match.Groups[4].Success) return null;
        string Authority(string quoted) => quoted[1..^1];
        var authorities = match.Groups[4].Captures.Select(capture => Authority(capture.Value))
            .Append(Authority(match.Groups[2].Value)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new(SpringAuthorityRole, "semantic_definition", Location(policy), string.Join(", ", authorities), SpringAuthorizationChecks);
    }

    internal bool MayEnableSpringMethodSecurity => tree.Source.IndexOf("EnableMethodSecurity"u8) >= 0 ||
        tree.Source.IndexOf("EnableGlobalMethodSecurity"u8) >= 0;

    internal IEnumerable<SpringMethodSecurity> SpringMethodSecurityDeclarations(JavaProject context)
    {
        bool Is(int n, string canonical) => TypeMatches(FieldText(n, "name"), canonical, n, context.TypeNames);
        foreach (int owner in Named(0).Where(n => Kind(n) == "class_declaration" && Valid(n)))
        {
            var annotations = Annotations(owner).Where(n => Kind(n) is "annotation" or "marker_annotation").ToArray();
            if (!annotations.Any(n => Is(n, SpringConfiguration + "Configuration") ||
                Is(n, "org.springframework.boot.autoconfigure.SpringBootApplication"))) continue;
            foreach (int enable in annotations.Where(n => Is(n, MethodSecurity + "EnableMethodSecurity") ||
                Is(n, MethodSecurity + "EnableGlobalMethodSecurity")))
            {
                int flag = AnnotationValue(enable, "prePostEnabled");
                var conditions = SpringSecurityConditions(owner, context, new(StringComparer.Ordinal), 4)
                    .DistinctBy(condition => condition.Location).ToArray();
                string state = flag < 0 ? Is(enable, MethodSecurity + "EnableMethodSecurity") ? "enabled" : "disabled"
                    : Kind(flag) switch { "true" => "enabled", "false" => "disabled", _ => "unresolved" };
                if (state == "enabled" && conditions.Length > 0) state = "conditional";
                var declaration = new OperandFact(SpringMethodSecurityRole, "semantic_definition", Location(enable), state, SpringAuthorizationChecks);
                yield return new(SpringSourceModule(Path), declaration, conditions);
            }
        }
    }

    private IEnumerable<OperandFact> SpringSecurityConditions(int owner, JavaProject context, HashSet<string> seen, int depth)
    {
        if (depth == 0) yield break;
        foreach (int annotation in Annotations(owner).Where(n => Kind(n) is "annotation" or "marker_annotation"))
        {
            string name = FieldText(annotation, "name"), shortName = ShortName(name);
            if (TypeMatches(name, SpringConfiguration + "Profile", annotation, context.TypeNames) ||
                TypeMatches(name, SpringConfiguration + "Conditional", annotation, context.TypeNames) ||
                shortName.StartsWith("ConditionalOn", StringComparison.Ordinal) && TypeMatches(name, BootCondition + shortName, annotation, context.TypeNames))
                yield return new(SpringSecurityConditionRole, "semantic_definition", Location(annotation), Text(annotation), []);
            else if (SourceCommandType(Field(annotation, "name"), context) is {} meta &&
                meta.Document.Kind(meta.Node) == "annotation_type_declaration" && seen.Add(meta.QualifiedName))
                foreach (var condition in meta.Document.SpringSecurityConditions(meta.Node, context, seen, depth - 1)) yield return condition;
        }
    }
}
