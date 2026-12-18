namespace Appsectarium;

internal sealed partial class JavaDocument
{
    private const string ResourceLookupRole = "java_resource_lookup";
    private const string ResourceSelectorRole = "java_resource_selector";
    private const string ResourceLookupDefinitionRole = "java_resource_lookup_definition";
    private const string ResourceGuardCallRole = "java_resource_guard_call";
    private const string ResourcePredicateRole = "java_resource_guard_predicate";
    private const string ResourceRejectionRole = "java_resource_guard_rejection";
    private const string ResourceMutationRole = "java_resource_mutation_argument";
    private static readonly string[] ResourceGuardChecks = ["effective_service_binding", "caller_and_resource_authority", "alternate_mutation_paths"];

    internal static bool IsSpringResourceGuardRole(string? role) => role is ResourceLookupRole or ResourceSelectorRole or ResourceLookupDefinitionRole or
        ResourceGuardCallRole or ResourcePredicateRole or ResourceRejectionRole or ResourceMutationRole;

    private sealed record ResourceOperation(ProjectType Type, string Member);
    private sealed record ResourceMethod(JavaDocument Document, int Node);

    private OperandFact[] SpringResourceGuardFacts(int route)
    {
        int body = Field(route, "body");
        var facts = new List<OperandFact>();
        foreach (int statement in Named(body))
        {
            int mutation = StatementCall(statement);
            string member = Operation(mutation), verb = ResourceVerb(member);
            if (verb.Length == 0 ||
                ResourceReceiver(mutation, project) is not {} service) continue;
            int[] args = Args(mutation);
            if (UniqueResourceMethod(service.Node, service.Document, member, args.Length) is not {} effect) continue;
            int[] formals = effect.Document.Parameters(effect.Node).ToArray();
            for (int slot = 0; slot < args.Length; slot++)
            {
                int argument = ResourceUnwrap(args[slot]);
                if (Lookup(argument) is not { IsField: false } entity || !Stable(entity, argument) ||
                    SqlNameCanBeShadowed(argument) || !DirectResourceLocal(entity, body) ||
                    SourceCommandType(entity.Type, project) is not {} entityType ||
                    effect.Document.SourceCommandType(effect.Document.Field(formals[slot], "type"), project) != entityType) continue;

                int lookup = entity.Value;
                if (Kind(lookup) != "method_invocation" || Receiver(lookup) >= 0 && Kind(Receiver(lookup)) != "this" ||
                    Args(lookup) is not [int selector, int operation] || ResourceType(selector, project) is not {} selectorType ||
                    ResourceEnum(operation, project) is not {} requested || !ResourceEffect(verb, requested.Member) ||
                    InheritedResourceMethod(route, Operation(lookup), project) is not {} helper) continue;

                var helperFacts = helper.Document.TraceResourceHelper(helper.Node, selectorType, requested, entityType, project);
                if (helperFacts == null) continue;
                facts.Add(ResourceFact(ResourceLookupRole, lookup));
                facts.Add(ResourceFact(ResourceSelectorRole, selector));
                facts.AddRange(helperFacts);
                facts.Add(new(ResourceMutationRole, "semantic_definition", Location(argument), member + "(" + Text(argument) + ") · " +
                    requested.Type.QualifiedName + "." + requested.Member, ResourceGuardChecks));
            }
        }
        return [.. facts.Distinct()];
    }

    private static string ResourceVerb(string method)
    {
        foreach (string verb in new[] { "delete", "remove", "update", "create", "insert" })
            if (method.StartsWith(verb, StringComparison.Ordinal) && (method.Length == verb.Length || char.IsAsciiLetterUpper(method[verb.Length])))
                return verb;
        return "";
    }

    private static bool ResourceEffect(string method, string operation) => (method, operation) switch
    {
        ("delete" or "remove", "DELETE" or "REMOVE") or ("update", "UPDATE" or "WRITE") or ("create" or "insert", "CREATE" or "INSERT") => true,
        _ => false
    };

    private int ResourceUnwrap(int node)
    {
        while (Kind(node) == "parenthesized_expression") node = Named(node).FirstOrDefault(-1);
        return node;
    }

    private int StatementCall(int statement) => Kind(statement) is "expression_statement" or "return_statement" &&
        Named(statement).FirstOrDefault(-1) is int call && Kind(call) == "method_invocation" ? call : -1;

    private bool DirectResourceLocal(Binding binding, int body) => Kind(tree[binding.Name].Parent) == "variable_declarator" &&
        tree[tree[tree[binding.Name].Parent].Parent].Parent == body;

    private OperandFact ResourceFact(string role, int node, string[]? checks = null) =>
        new(role, "semantic_definition", Location(node), Text(node), checks ?? []);

    private ProjectType? ResourceReceiver(int call, JavaProject context)
    {
        return BoundResourceReceiver(Receiver(call), context);
    }

    private ProjectType? BoundResourceReceiver(int receiver, JavaProject context) =>
        !SqlNameCanBeShadowed(receiver) && Lookup(receiver) is {} binding && !writes.ContainsKey(binding.Name)
            ? SourceCommandType(binding.Type, context) : null;

    private ProjectType? ResourceType(int expression, JavaProject context)
    {
        expression = ResourceUnwrap(expression);
        return Kind(expression) == "object_creation_expression" ? SourceCommandType(Field(expression, "type"), context) :
            !SqlNameCanBeShadowed(expression) && Lookup(expression) is { IsField: false } binding &&
            !writes.ContainsKey(binding.Name) ? SourceCommandType(binding.Type, context) : null;
    }

    private ResourceOperation? ResourceEnum(int expression, JavaProject context)
    {
        expression = ResourceUnwrap(expression);
        if (Kind(expression) != "field_access") return null;
        int qualifier = Field(expression, "object");
        if (Lookup(qualifier) != null || SqlNameCanBeShadowed(qualifier) || SourceCommandType(qualifier, context) is not {} type ||
            type.Document.Kind(type.Node) != "enum_declaration") return null;
        string member = FieldText(expression, "field");
        return type.Document.Named(type.Document.Field(type.Node, "body")).Any(n => type.Document.Kind(n) == "enum_constant" &&
            type.Document.FieldText(n, "name") == member) ? new(type, member) : null;
    }

    private static ResourceMethod? UniqueResourceMethod(int owner, JavaDocument document, string name, int arity) =>
        ResourceMethods(owner, document, name, arity).SingleOrDefaultWhenUnique();

    private static IEnumerable<ResourceMethod> ResourceMethods(int owner, JavaDocument document, string name, int arity) =>
        document.Named(document.Field(owner, "body")).Where(method => document.Kind(method) == "method_declaration" &&
            document.FieldText(method, "name") == name && document.Parameters(method).Count() == arity)
            .Select(method => new ResourceMethod(document, method));

    private ResourceMethod? InheritedResourceMethod(int route, string name, JavaProject context)
    {
        JavaDocument document = this;
        int owner = Ancestor(route, TypeDeclaration);
        for (int depth = 0; depth < 8 && owner >= 0; depth++)
        {
            var methods = ResourceMethods(owner, document, name, 2).Take(2).ToArray();
            if (methods.Length > 0)
                return methods is [var helper] && !document.HasModifier(helper.Node, "static") &&
                    (depth == 0 || !document.HasModifier(helper.Node, "private") && (document.Package == Package ||
                        document.HasModifier(helper.Node, "public") || document.HasModifier(helper.Node, "protected"))) ? helper : null;
            if (document.Named(owner).Any(n => document.Kind(n) == "super_interfaces")) return null;
            int superclass = document.Named(owner).FirstOrDefault(n => document.Kind(n) == "superclass", -1);
            if (document.SourceCommandType(document.Named(superclass).FirstOrDefault(-1), context) is not {} parent || parent.Interface) return null;
            (document, owner) = (parent.Document, parent.Node);
        }
        return null;
    }

    private OperandFact[]? TraceResourceHelper(int method, ProjectType selectorType, ResourceOperation requested, ProjectType entityType, JavaProject context)
    {
        if (!Valid(method) || SourceCommandType(Field(method, "type"), context) != entityType ||
            Parameters(method).ToArray() is not [int selector, int operation] ||
            SourceCommandType(Field(selector, "type"), context) != selectorType ||
            SourceCommandType(Field(operation, "type"), context) != requested.Type) return null;
        int selectorName = Field(selector, "name"), operationName = Field(operation, "name");
        if (writes.ContainsKey(selectorName) || writes.ContainsKey(operationName)) return null;

        int body = ResourceNormalBody(method);
        if (body < 0) return null;
        int result = Named(body).LastOrDefault(-1);
        if (Kind(result) != "return_statement" || HasResourceReturnBefore(body, result) || Named(result).ToArray() is not [int value]) return null;
        if (Named(body).Take(2).ToArray() is [int only] && only == result && Kind(value) == "method_invocation")
            return TraceResourceCallback(method, value, selectorName, operationName, selectorType, requested, entityType, context);
        if (Lookup(value) is not { IsField: false } entity || !DirectResourceLocal(entity, body) || !Stable(entity, value) ||
            SourceCommandType(entity.Type, context) != entityType || Kind(entity.Value) != "method_invocation" ||
            UniqueResourceSlot(Args(entity.Value), selectorName) < 0) return null;
        return ResourceGuardIn(body, entity.Value, result, operationName, selectorName, entity.Name, requested, context);
    }

    private int ResourceNormalBody(int method)
    {
        int body = Field(method, "body");
        if (Named(body).ToArray() is [int attempt] && Kind(attempt) == "try_statement")
        {
            var handlers = Named(attempt).Where(n => Kind(n) != "block").ToArray();
            if (handlers.Length == 0 || handlers.Any(n => Kind(n) != "catch_clause" ||
                Named(Field(n, "body")).ToArray() is not [int rejection] || Kind(rejection) != "throw_statement")) return -1;
            body = Field(attempt, "body");
        }
        return body;
    }

    private OperandFact[]? ResourceGuardIn(int body, int after, int result, int operationName, int selectorName, int entityName,
        ResourceOperation requested, JavaProject context)
    {
        foreach (int statement in Named(body).Where(n => n > after && n < result))
        foreach (int candidate in ResourceGuardStatements(statement, operationName, requested, context))
        {
            int call = StatementCall(candidate);
            if (call < 0 || ResourceReceiver(call, context) is not {} contract) continue;
            int[] args = Args(call);
            int opSlot = UniqueResourceSlot(args, operationName), entitySlot = UniqueResourceSlot(args, entityName);
            if (opSlot < 0 || entitySlot < 0 || writes.ContainsKey(entityName)) continue;
            int idSlot = selectorName < 0 ? -1 : UniqueResourceSlot(args, selectorName);
            if (FindResourcePredicate(contract, Operation(call), args.Length, opSlot, idSlot, entitySlot, requested, context) is not {} rejection) continue;
            return [ResourceFact(ResourceGuardCallRole, call, ResourceGuardChecks), .. rejection];
        }
        return null;
    }

    private OperandFact[]? TraceResourceCallback(int method, int dispatch, int selectorName, int operationName, ProjectType selectorType,
        ResourceOperation requested, ProjectType entityType, JavaProject context)
    {
        int owner = Ancestor(method, TypeDeclaration);
        int[] args = Args(dispatch);
        if (args.Length != 3 || !LocalResourceCall(dispatch) ||
            UniqueResourceMethod(owner, this, Operation(dispatch), args.Length) is not { Node: var loader } || !Valid(loader)) return null;
        int selectorSlot = UniqueResourceSlot(args, selectorName), opSlot = UniqueResourceSlot(args, operationName);
        if (selectorSlot < 0 || opSlot < 0) return null;
        int refSlot = 3 - selectorSlot - opSlot;
        int reference = args[refSlot];
        if (Kind(reference) != "method_reference" || Named(reference).ToArray() is not [int receiver, int member] ||
            BoundResourceReceiver(receiver, context) is not {} type) return null;

        int selector = ParameterName(loader, selectorSlot), operation = ParameterName(loader, opSlot), callback = ParameterName(loader, refSlot);
        if (writes.ContainsKey(selector) || writes.ContainsKey(operation) || writes.ContainsKey(callback) ||
            ResourceParameterType(loader, refSlot, context) is not { Interface: true, Bases.Length: 0 } callbackType) return null;
        int body = ResourceNormalBody(loader), result = Named(body).LastOrDefault(-1), guard = StatementCall(result);
        if (body < 0 || Kind(result) != "return_statement" || HasResourceReturnBefore(body, result) || !LocalResourceCall(guard)) return null;
        int[] guardArgs = Args(guard);
        int guardOpSlot = UniqueResourceSlot(guardArgs, operation);
        if (guardOpSlot < 0 || ResourceOperationMethod(owner, Operation(guard), guardArgs.Length, guardOpSlot, requested.Type, context) is not { } callee ||
            !Valid(callee)) return null;

        for (int entitySlot = 0; entitySlot < guardArgs.Length; entitySlot++)
        {
            int argument = guardArgs[entitySlot];
            if (Kind(argument) != "identifier" || Lookup(argument) is not { IsField: false } entity || !DirectResourceLocal(entity, body) ||
                writes.ContainsKey(entity.Name) || !ResourceBinding(Receiver(entity.Value), callback) || Kind(entity.Value) != "method_invocation") continue;
            int[] values = Args(entity.Value);
            int keySlot = UniqueResourceSlot(values, selector);
            if (keySlot < 0 || !ResourceCallbackMatches(callbackType, Operation(entity.Value), values.Length) ||
                UniqueResourceMethod(type.Node, type.Document, Text(member), values.Length) is not {} lookup ||
                lookup.Document.SourceCommandType(lookup.Document.Field(lookup.Node, "type"), context) != entityType ||
                lookup.Document.ResourceParameterType(lookup.Node, keySlot, context) != selectorType) continue;
            if (ReturnedResourceParameter(callee, guardOpSlot, entitySlot, requested, context) is not {} facts) continue;
            return [ResourceFact(ResourceLookupDefinitionRole, reference), ResourceFact(ResourceLookupDefinitionRole, entity.Value),
                ResourceFact(ResourceLookupDefinitionRole, guard), .. facts];
        }
        return null;
    }

    private int? ResourceOperationMethod(int owner, string name, int arity, int slot, ProjectType operation, JavaProject context)
    {
        int? match = null;
        foreach (var method in ResourceMethods(owner, this, name, arity))
        {
            var formal = ResourceParameterType(method.Node, slot, context);
            if (formal == operation)
            {
                if (match != null) return null;
                match = method.Node;
            }
            else if (formal == null || formal.Document.Kind(formal.Node) != "enum_declaration") return null;
        }
        return match;
    }

    private static bool ResourceCallbackMatches(ProjectType type, string name, int arity)
    {
        var document = type.Document;
        var methods = document.Named(document.Field(type.Node, "body")).Where(n => document.Kind(n) == "method_declaration" &&
            document.Field(n, "body") < 0).Take(2).ToArray();
        return methods is [int sam] && document.FieldText(sam, "name") == name && document.Parameters(sam).Count() == arity;
    }

    private ProjectType? ResourceParameterType(int method, int slot, JavaProject context) =>
        SourceCommandType(Field(Parameters(method).ElementAt(slot), "type"), context);

    private bool LocalResourceCall(int call) => Kind(call) == "method_invocation" && (Receiver(call) < 0 || Kind(Receiver(call)) == "this");

    private OperandFact[]? ReturnedResourceParameter(int method, int opSlot, int entitySlot, ResourceOperation requested, JavaProject context)
    {
        int operation = ParameterName(method, opSlot), entity = ParameterName(method, entitySlot);
        if (ResourceParameterType(method, opSlot, context) != requested.Type || writes.ContainsKey(operation) || writes.ContainsKey(entity)) return null;
        int body = ResourceNormalBody(method), result = Named(body).LastOrDefault(-1);
        if (body < 0 || Kind(result) != "return_statement" || HasResourceReturnBefore(body, result) ||
            !ResourceBinding(Named(result).FirstOrDefault(-1), entity)) return null;
        return ResourceGuardIn(body, body, result, operation, -1, entity, requested, context);
    }

    private bool HasResourceReturnBefore(int body, int end)
    {
        if (body < 0) return true;
        for (int node = body + 1; node < end; node++)
            if (Kind(node) == "return_statement") return true;
        return false;
    }

    private bool ResourceBinding(int expression, int name)
    {
        expression = ResourceUnwrap(expression);
        return Kind(expression) == "identifier" && !SqlNameCanBeShadowed(expression) && Lookup(expression)?.Name == name;
    }

    private int UniqueResourceSlot(int[] args, int name)
    {
        int found = Array.FindIndex(args, arg => ResourceBinding(arg, name));
        return found >= 0 && Array.FindLastIndex(args, arg => ResourceBinding(arg, name)) == found ? found : -1;
    }

    private IEnumerable<int> ResourceGuardStatements(int statement, int parameter, ResourceOperation operation, JavaProject context)
    {
        if (Kind(statement) != "if_statement") return [statement];
        int branch = ResourceCondition(Field(statement, "condition"), parameter, operation, context, 6) switch
        {
            true => Field(statement, "consequence"), false => Field(statement, "alternative"), _ => -1
        };
        return Kind(branch) == "block" ? Named(branch) : [branch];
    }

    private bool? ResourceCondition(int node, int parameter, ResourceOperation operation, JavaProject context, int depth)
    {
        if (depth == 0) return null;
        node = ResourceUnwrap(node);
        if (Kind(node) == "true") return true;
        if (Kind(node) == "false") return false;
        if (Kind(node) == "unary_expression" && FieldText(node, "operator") == "!")
            return !ResourceCondition(Field(node, "operand"), parameter, operation, context, depth - 1);
        if (Kind(node) != "binary_expression") return null;
        int left = Field(node, "left"), right = Field(node, "right");
        string op = FieldText(node, "operator");
        if (op is "&&" or "||")
        {
            bool? lhs = ResourceCondition(left, parameter, operation, context, depth - 1);
            bool? rhs = ResourceCondition(right, parameter, operation, context, depth - 1);
            return op == "&&" ? lhs & rhs : lhs | rhs;
        }
        if (op is not ("==" or "!=")) return null;
        var other = ResourceBinding(left, parameter) ? ResourceEnum(right, context) :
            ResourceBinding(right, parameter) ? ResourceEnum(left, context) : null;
        return other?.Type != operation.Type ? null : op == "==" ? other == operation : other != operation;
    }

    private static OperandFact[]? FindResourcePredicate(ProjectType contract, string name, int arity, int opSlot, int idSlot, int entitySlot,
        ResourceOperation operation, JavaProject context)
    {
        if (UniqueResourceMethod(contract.Node, contract.Document, name, arity) is not {} declared ||
            declared.Document.FieldText(declared.Node, "type") != "void") return null;
        var implementation = contract.Interface ? context.DirectImplementations(contract.QualifiedName).SingleOrDefaultWhenUnique() : contract;
        if (implementation == null || contract.Interface && !implementation.Document.Annotations(implementation.Node).Any(a =>
            implementation.Document.AnnotationIs(a, "org.springframework.stereotype.Service") ||
            implementation.Document.AnnotationIs(a, "org.springframework.stereotype.Component"))) return null;
        if (UniqueResourceMethod(implementation.Node, implementation.Document, name, arity) is not {} guard ||
            guard.Document.FieldText(guard.Node, "type") != "void" || !guard.Document.Valid(guard.Node) ||
            guard.Document.HasModifier(guard.Node, "static")) return null;
        return guard.Document.ResourcePredicate(guard.Node, implementation.Node, opSlot, idSlot, entitySlot, operation, context);
    }

    private OperandFact[]? ResourcePredicate(int method, int owner, int opSlot, int idSlot, int entitySlot, ResourceOperation operation, JavaProject context)
    {
        int[] parameters = Parameters(method).ToArray();
        if (SourceCommandType(Field(parameters[opSlot], "type"), context) != operation.Type) return null;
        int[] tracked = (idSlot >= 0 ? new[] { opSlot, idSlot, entitySlot } : [opSlot, entitySlot]).Select(slot => Field(parameters[slot], "name")).ToArray();
        if (tracked.Any(writes.ContainsKey)) return null;
        int body = Field(method, "body");
        foreach (int branch in Named(body).Where(n => Kind(n) == "if_statement" && Field(n, "alternative") < 0))
        {
            if (HasResourceReturnBefore(body, branch)) continue;
            int condition = ResourceUnwrap(Field(branch, "condition"));
            if (Kind(condition) != "unary_expression" || FieldText(condition, "operator") != "!") continue;
            int predicate = ResourceUnwrap(Field(condition, "operand"));
            if (Kind(predicate) != "method_invocation" || tracked.Any(parameter => UniqueResourceSlot(Args(predicate), parameter) < 0)) continue;
            int denial = Field(branch, "consequence");
            if (Kind(denial) == "block")
                denial = Named(denial).ToArray() is [int only] ? only : -1;
            denial = ResourceDenial(denial, owner, tracked);
            if (denial < 0) continue;

            int exception = Named(denial).SingleOrDefault(-1);
            bool knownDenial = Kind(exception) == "object_creation_expression" && CommandAccessDenied(Field(exception, "type"), context);
            if (!knownDenial && !SourcePermissionPredicate(predicate, context)) continue;
            return [ResourceFact(ResourcePredicateRole, predicate), ResourceFact(ResourceRejectionRole, denial)];
        }
        return null;
    }

    private bool SourcePermissionPredicate(int call, JavaProject context)
    {
        string name = Operation(call);
        return (name is "isAuthorized" or "isAllowed" or "canAccess" || name.StartsWith("has", StringComparison.Ordinal) &&
            name.EndsWith("Permission", StringComparison.Ordinal)) && ResourceReceiver(call, context) is {} service &&
            UniqueResourceMethod(service.Node, service.Document, name, Args(call).Length) is {} predicate &&
            predicate.Document.FieldText(predicate.Node, "type") == "boolean";
    }

    private int ResourceDenial(int statement, int owner, int[] tracked)
    {
        if (Kind(statement) == "throw_statement") return statement;
        int call = StatementCall(statement);
        if (call < 0 || Receiver(call) >= 0 && Kind(Receiver(call)) != "this") return -1;
        int[] arguments = Args(call);
        if (tracked.Any(parameter => UniqueResourceSlot(arguments, parameter) < 0) ||
            UniqueResourceMethod(owner, this, Operation(call), arguments.Length) is not { Node: var method } ||
            !HasModifier(method, "private") || !Valid(method)) return -1;
        int body = Field(method, "body"), last = Named(body).LastOrDefault(-1);
        return Kind(last) == "throw_statement" && !HasResourceReturnBefore(body, last) ? last : -1;
    }
}
