namespace Appsectarium;

internal sealed partial class JavaDocument
{
    internal const string JacksonTreeProof = "jackson_json_tree_read";
    private const string ValidatorType = "com.fasterxml.jackson.databind.jsontype.BasicPolymorphicTypeValidator";
    private const string JacksonTypeInfo = "com.fasterxml.jackson.annotation.JsonTypeInfo";
    private const string JacksonSubTypes = "com.fasterxml.jackson.annotation.JsonSubTypes";
    private const string ValidatorControl = "java-jackson-polymorphic-type-allowlist-control";
    private const string BroadValidator = "java-jackson-broad-polymorphic-type-permission";
    private const string NamedSubtypeControl = "java-jackson-named-subtype-control";

    private OperandFact[]? JacksonTreeFacts(int call, int payload)
    {
        if (!JacksonStringInput(payload)) return null;
        int receiver = Receiver(call);
        int creation = receiver;
        var configurations = new List<int>();
        if (Lookup(receiver) is {} mapper)
        {
            if (SqlNameCanBeShadowed(receiver) || writes.ContainsKey(mapper.Name) || !Valid(mapper.Scope) ||
                SqlOwner(call) != SqlOwner(mapper.Name)) return null;
            if (mapper.IsField && !PrivateJacksonMapper(mapper)) return null;
            if (!mapper.IsField && !Stable(mapper, receiver)) return null;
            creation = mapper.Value;
            if (!FreshJacksonMapper(creation) || !JacksonMapperUses(mapper, configurations)) return null;
        }
        else if (!FreshJacksonMapper(creation)) return null;

        var input = Capture(payload);
        var constructor = Capture(creation);
        return [new("payload", "operand_boundary", input.Location, input.Text, [JacksonTreeProof]),
            new("mapper", "semantic_definition", constructor.Location, constructor.Text, []),
            .. configurations.Select(site => new OperandFact("mapper", "semantic_definition", Location(site), Text(site), []))];
    }

    private bool FreshJacksonMapper(int creation) => Kind(creation) == "object_creation_expression" && Valid(creation) &&
        Args(creation).Length == 0 && !Named(creation).Any(n => Kind(n) == "class_body") &&
        ExactJacksonType(FieldText(creation, "type"), Mapper, creation);

    private bool PrivateJacksonMapper(Binding mapper)
    {
        int field = tree[tree[mapper.Name].Parent].Parent;
        if (!HasModifier(field, "private") || !HasModifier(field, "final")) return false;
        // A generated accessor or injected field can expose a mapper outside the visible uses.
        foreach (int declaration in new[] { field, mapper.Scope })
            foreach (int annotation in Named(Named(declaration).FirstOrDefault(n => Kind(n) == "modifiers", -1)).Where(n =>
                Kind(n) is "marker_annotation" or "annotation"))
                if (declaration == field || !(AnnotationIs(annotation, "org.springframework.stereotype.Component") ||
                    AnnotationIs(annotation, "lombok.RequiredArgsConstructor"))) return false;
        return true;
    }

    private bool JacksonMapperUses(Binding mapper, List<int> configurations)
    {
        for (int n = mapper.Scope + 1; n < tree[mapper.Scope].Next; n++)
        {
            if (n == mapper.Name || Kind(n) != "identifier" || !tree.Text(n).SequenceEqual(tree.Text(mapper.Name))) continue;
            int use = n;
            int parent = tree[n].Parent;
            if (mapper.IsField && Kind(parent) == "field_access" && Field(parent, "field") == n)
            {
                if (Kind(Field(parent, "object")) != "this") return false;
                use = parent;
            }
            if (Lookup(use) != mapper) continue;
            int invocation = tree[use].Parent;
            if (Receiver(invocation) != use || SqlNameCanBeShadowed(use)) return false;
            if (Operation(invocation) == "readTree" && Args(invocation) is [int input] && JacksonStringInput(input)) continue;
            if (!JsonSyntaxConfiguration(invocation)) return false;
            configurations.Add(invocation);
        }
        return true;
    }

    private bool JacksonStringInput(int input)
    {
        if (Kind(input) == "string_literal") return !Named(input).Any(n => Kind(n) == "string_interpolation");
        return Lookup(input) is {} binding && !SqlNameCanBeShadowed(input) &&
            Field(tree[binding.Name].Parent, "dimensions") < 0 && ExactJacksonType(Text(binding.Type), "java.lang.String", binding.Type);
    }

    private bool JsonSyntaxConfiguration(int call)
    {
        if (Operation(call) != "configure" || Args(call) is not [int feature, int enabled] ||
            Literal(enabled).Value is not BooleanLiteral || Operation(feature) != "mappedFeature" || Args(feature).Length != 0) return false;
        int constant = Receiver(feature), qualifier = Field(constant, "object");
        return Kind(constant) == "field_access" && FieldText(constant, "field") == "ALLOW_UNESCAPED_CONTROL_CHARS" &&
            Lookup(qualifier) == null && !SqlNameCanBeShadowed(qualifier) &&
            ExactJacksonType(Text(qualifier), "com.fasterxml.jackson.core.json.JsonReadFeature", qualifier, includeFields: true);
    }

    private bool ExactJacksonType(string observed, string canonical, int use, bool includeFields = false)
    {
        string name = ShortName(canonical);
        if (project.ContainsType(canonical[..^(name.Length + 1)], name)) return false;
        if (observed == canonical) return !includeFields;
        if (observed != name || !TypeMatches(observed, canonical, use) ||
            staticImports.Any(import => ShortName(import) is "*" || ShortName(import) == name) ||
            tree.Ancestors(use).Any(n => SqlTypeParameter(n, name) || Kind(n) == "class_body" && !TypeDeclaration(Kind(tree[n].Parent)))) return false;
        int budget = 96;
        for (int owner = SqlOwner(use); owner >= 0; owner = SqlOwner(owner))
            if (includeFields && SqlDeclaresValue(owner, name) ||
                !InheritedNameIsUnshadowed(owner, name, project, 16, ref budget, includeFields, "org.springframework.beans.factory.InitializingBean")) return false;
        return true;
    }

    private void CollectJacksonPolicies()
    {
        foreach (int call in operations)
        {
            if (Operation(call) != "build" || !Valid(call) || Args(call).Length != 0 || ValidatorScope(Receiver(call)) is not {} scope) continue;
            if (scope)
                SerializationPolicy(call, "jackson-broad-polymorphic-type-permission", "jackson", "broad-polymorphic-type");
            else
                SerializationControl(call, "jackson-polymorphic-type-allowlist-control", "jackson", "polymorphic-type-allowlist");
        }
        if (source.Bytes.AsSpan().IndexOf("JsonTypeInfo"u8) < 0) return;
        for (int n = 1; n < tree.Count; n++)
        {
            if (!AnnotationIs(n, JacksonTypeInfo) || !Valid(n)) continue;
            int mode = AnnotationValue(n, "use");
            if (IsConstant(mode, JacksonTypeInfo + ".Id", "CLASS") || IsConstant(mode, JacksonTypeInfo + ".Id", "MINIMAL_CLASS"))
                SerializationPolicy(n, "jackson-class-name-polymorphism", "jackson", "class-name-polymorphism");
            else if (IsConstant(mode, JacksonTypeInfo + ".Id", "NAME") && Named(tree[n].Parent).Any(HasNamedSubtypes))
                SerializationControl(n, "jackson-named-subtype-control", "jackson", "named-subtype-allowlist");
        }
    }

    // Null means the builder or one of its permissions could not be resolved.
    private bool? ValidatorScope(int call)
    {
        bool observed = false, broad = false;
        for (int depth = 0; depth < 8 && Kind(call) == "method_invocation"; depth++, call = Receiver(call))
        {
            string method = Operation(call);
            if (method == "builder" && StaticCall(call, ValidatorType) && Args(call).Length == 0)
                return observed ? broad : null;
            if (method is not ("allowIfSubType" or "allowIfBaseType") || Args(call) is not [int allowed]) return null;
            if (Kind(allowed) == "class_literal")
                broad |= IsJavaObject(allowed);
            else if (Literal(allowed).Value is StringLiteral prefix)
                broad |= prefix.Value.Length == 0 || prefix.Value is "java." or "java.lang." or "javax." or "java";
            else return null;
            observed = true;
        }
        return null;
    }

    private bool IsJavaObject(int literal) => Kind(literal) == "class_literal" &&
        TypeMatches(Text(Named(literal).FirstOrDefault(-1)), "java.lang.Object", literal);

    private bool HasNamedSubtypes(int annotation)
    {
        if (!AnnotationIs(annotation, JacksonSubTypes)) return false;
        int value = AnnotationValue(annotation, "value");
        return Kind(value) == "element_value_array_initializer" ? Named(value).Any() && Named(value).All(IsNamedSubtype) : IsNamedSubtype(value);
    }

    private bool IsNamedSubtype(int annotation) => AnnotationIs(annotation, JacksonSubTypes + ".Type") &&
        Kind(AnnotationValue(annotation, "value")) == "class_literal";

    private int AnnotationValue(int annotation, string name)
    {
        foreach (int item in Named(Field(annotation, "arguments")))
        {
            if (Kind(item) == "element_value_pair" && FieldText(item, "key") == name) return Field(item, "value");
            if (name == "value" && Kind(item) != "element_value_pair") return item;
        }
        return -1;
    }

    private string[]? MapperControls(int read)
    {
        int receiver = Receiver(read), method = Method(read);
        if (method < 0) return null;
        List<string> controls = [];
        int lastPolicy = -1;
        foreach (int call in operations)
        {
            if (call >= read) break;
            string name = Operation(call);
            if (name is not ("activateDefaultTyping" or "enableDefaultTyping" or "deactivateDefaultTyping" or "disableDefaultTyping" or "setDefaultTyping" or
                "setPolymorphicTypeValidator" or "registerSubtypes") || Method(call) != method || !SameMapper(Receiver(call), receiver)) continue;
            if (name == "registerSubtypes")
            {
                if (Contains(Block(call), read) && !Guarded(call) && observations.TryGetValue((NamedSubtypeControl, call), out var registration))
                    controls.Add(registration.Item.Id);
            }
            else lastPolicy = call;
        }
        if (lastPolicy >= 0 && Contains(Block(lastPolicy), read) && !Guarded(lastPolicy) && Args(lastPolicy) is [int validator, ..] &&
            Operation(lastPolicy) is "activateDefaultTyping" or "setPolymorphicTypeValidator")
        {
            int builder = ValueOrigin(validator);
            if (observations.TryGetValue((ValidatorControl, builder), out var restricted))
                controls.Add(restricted.Item.Id);
            else if (observations.TryGetValue((BroadValidator, builder), out var broad))
                controls.Add(broad.Item.Id);
        }
        return controls.Count == 0 ? null : [.. controls];
    }

    private bool SameMapper(int left, int right) => SameValue(left, right) ||
        ValueOrigin(left) is int instance && Kind(instance) == "object_creation_expression" && instance == ValueOrigin(right);
}
