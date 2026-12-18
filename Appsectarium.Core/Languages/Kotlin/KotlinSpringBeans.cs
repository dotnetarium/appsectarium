namespace Appsectarium;

internal sealed partial class KotlinDocument
{
    private const string SpringContext = "org.springframework.context.annotation.";
    private const string SpringQualifier = "org.springframework.beans.factory.annotation.Qualifier";
    private ILookup<string, SpringBean>? springBeans;

    internal sealed record SpringBean(KotlinDocument Document, int Declaration, string? TypeName, bool Conditional)
    {
        internal Location Location => Document.Locate(Declaration);
        internal int Factory => Document.ReturnExpression(Declaration);
    }

    internal sealed record SpringInjection(LiteralFact Qualifier, Location Argument, OperandFact[] Definitions, SpringBean? Candidate);

    private static void BindSpringBeans(IEnumerable<KotlinDocument> module)
    {
        var registrations = module.SelectMany(d => d.SpringRegistrations())
            .ToLookup(row => row.Name, row => row.Bean, StringComparer.Ordinal);
        foreach (var doc in module) doc.springBeans = registrations;
    }

    private IEnumerable<(string Name, SpringBean Bean)> SpringRegistrations()
    {
        foreach (int owner in Named(0).Where(IsClass))
        {
            int configuration = AnnotationOn(owner, SpringContext + "Configuration");
            if (configuration < 0) continue;
            bool conditional = HasOtherAnnotations(owner, configuration);
            foreach (int method in Named(Child(owner, "class_body")).Where(n => Kind(n) == "function_declaration" && Valid(n)))
            {
                int annotation = AnnotationOn(method, SpringContext + "Bean");
                if (annotation < 0) continue;
                var bean = new SpringBean(this, method, BeanType(method), conditional || HasOtherAnnotations(method, annotation));
                foreach (string name in BeanNames(method, annotation))
                    yield return (name, bean);
            }
        }

        // An unfamiliar annotation may carry a composed condition. Primary does not override an explicit name.
        bool HasOtherAnnotations(int node, int known) => Named(Child(node, "modifiers")).Any(n =>
            Kind(n) == "annotation" && n != known && !Annotation(n, SpringContext + "Primary"));
    }

    private IEnumerable<string> BeanNames(int method, int annotation)
    {
        int invocation = Child(annotation, "constructor_invocation");
        var arguments = Named(Child(invocation, "value_arguments")).Where(n => Kind(n) == "value_argument").ToArray();
        if (arguments.Length == 0) return [Text(Child(method, "simple_identifier"))];

        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (int arg in arguments)
        {
            if (tree.Children(arg).Any(n => Kind(n) == "=") &&
                (arguments.Length != 1 || Text(Named(arg).FirstOrDefault(-1)) is not ("name" or "value"))) return [];
            int value = Named(arg).LastOrDefault(-1);
            IEnumerable<int> elements = Kind(value) == "collection_literal" ? Named(value) : [value];
            foreach (int element in elements)
            {
                if (Literal(element).Value is not StringLiteral label || string.IsNullOrWhiteSpace(label.Value)) return [];
                names.Add(label.Value);
            }
        }
        return names;
    }

    private string? BeanType(int declaration)
    {
        int type = Type(declaration);
        if (Kind(type) != "user_type" || Child(type, "type_arguments") >= 0 || ExtensionReceiver(declaration) >= 0) return null;
        string name = Text(type);
        if (!name.Contains('.') && !imports.ContainsKey(name) && moduleIndex?.Types.Contains(Qualified(Package, name)) != true)
            return stars.Count == 1 ? Qualified(stars.Single(), name) : null;
        return ProjectTypeName(name, declaration);
    }

    internal SpringInjection? ResolveSpringBean(int parameter)
    {
        if (Kind(parameter) != "class_parameter" || !Valid(parameter)) return null;
        int annotation = AnnotationOn(parameter, SpringQualifier);
        if (annotation < 0 || Text(Child(annotation, "use_site_target")) is not ("" or "param:")) return null;
        int argument = Argument(Child(annotation, "constructor_invocation"), "value", 0);
        if (argument < 0) return null;
        List<OperandFact> definitions = [];
        var qualifier = Literal(argument, role: "kotlin_spring_qualifier", facts: definitions);
        SpringBean? candidate = null;
        if (qualifier.Value is StringLiteral label && springBeans != null &&
            springBeans[label.Value].Take(2).ToArray() is [{ Conditional: false, TypeName: not null } bean] &&
            bean.TypeName == BeanType(parameter))
            candidate = bean;
        return new(qualifier, Locate(argument), [.. definitions], candidate);
    }

    private int AnnotationOn(int declaration, string canonical) => Named(Child(declaration, "modifiers"))
        .FirstOrDefault(n => Kind(n) == "annotation" && Annotation(n, canonical), -1);
}
