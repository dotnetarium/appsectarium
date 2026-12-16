namespace Appsectarium;

internal sealed partial class JavaDocument
{
    internal const string CommandPermissionRole = "java_command_permission";
    internal const string CommandGuardRole = "java_command_permission_guard";
    internal const string CommandDenialRole = "java_command_permission_denial";
    internal const string CommandResourceRole = "java_command_resource_selector";
    internal const string CommandBuilderRole = "java_command_builder_definition";
    internal const string CommandDerivationRole = "java_command_permission_definition";
    internal static readonly string[] CommandReviewChecks = ["effective_service_binding", "alternate_authorization_branches", "caller_resource_authority"];

    private sealed record CommandValue(int Expression, int CallerArgument);
    private sealed record CommandConstruction(ProjectType Builder, ProjectType Payload, CommandValue?[] Arguments, List<OperandFact> Steps);

    private OperandFact[]? CommandAuthorizationFacts(int method)
    {
        int body = Field(method, "body"), result = Named(body).LastOrDefault(-1);
        if (Kind(result) != "return_statement") return null;
        int call = Named(result).FirstOrDefault(-1), receiver = Receiver(call);
        if (Operation(call).Length == 0 || SqlNameCanBeShadowed(receiver) || Lookup(receiver) is not { IsField: true } service ||
            service.Scope != Ancestor(method, TypeDeclaration) || !HasModifier(tree[tree[service.Name].Parent].Parent, "final") ||
            Args(call) is not [int commandNode] || OperationsInMethod(method).Count(n => Operation(n) == Operation(call)) != 1) return null;
        if (SourceCommandType(service.Type, project) is not { Interface: true } contract) return null;
        int command = commandNode;
        if (Kind(command) == "identifier")
        {
            if (CommandLocal(command, call) is not {} binding || writes.ContainsKey(binding.Name)) return null;
            int declaration = tree[tree[binding.Name].Parent].Parent;
            if (tree[declaration].Parent != body || !HasModifier(declaration, "final")) return null;
            command = binding.Value;
        }
        if (TraceCommandConstruction(command) is not {} construction ||
            FindPermissionGuard(contract, Operation(call), construction.Payload, project) is not {} guard) return null;

        var payload = construction.Payload.Document;
        if (payload.TracePermission(construction, guard.Getter, project) is not {} permission) return null;
        var facts = new List<OperandFact>
        {
            new(CommandPermissionRole, "semantic_definition", Location(commandNode), permission.Value, []),
            new(CommandDerivationRole, "semantic_definition", permission.Definition.Location, permission.Definition.Text, []),
            new(CommandGuardRole, "semantic_definition", guard.Call.Location, guard.Call.Text, CommandReviewChecks),
            new(CommandDenialRole, "semantic_definition", guard.Denial.Location, guard.Denial.Text, [])
        };
        facts.AddRange(construction.Steps);
        foreach (int selector in permission.Selectors.Distinct())
        {
            if (Lookup(selector) is not {} parameter || !SameUnchangedParameter(selector, parameter.Name) ||
                !Annotations(tree[parameter.Name].Parent).Any(a => JaxRsAnnotation(a, "PathParam"))) continue;
            var capture = Capture(selector);
            facts.Add(new(CommandResourceRole, "semantic_definition", capture.Location, capture.Text, []));
        }
        return [.. facts];
    }

    private CommandConstruction? TraceCommandConstruction(int command)
    {
        if (Kind(command) != "method_invocation" || Args(command).Length != 0) return null;
        var invocations = new List<int>();
        int creation = Receiver(command);
        while (Kind(creation) == "method_invocation" && invocations.Count < 12)
        {
            invocations.Add(creation);
            creation = Receiver(creation);
        }
        if (invocations.Count == 0 || Kind(creation) != "object_creation_expression" || Args(creation).Length != 0 ||
            Named(creation).Any(n => Kind(n) == "class_body") || SourceCommandType(Field(creation, "type"), project) is not { Bases.Length: 0 } builder ||
            !builder.Document.PlainCommandBuilderAllocation(builder.Node)) return null;

        var document = builder.Document;
        var terminal = document.Implementations(builder.Node, Operation(command), 0).Take(2).ToArray();
        if (terminal is not [int build]) return null;
        int constructed = document.CommandResult(build);
        if (document.Kind(constructed) != "object_creation_expression" ||
            document.Named(constructed).Any(n => document.Kind(n) == "class_body") ||
            document.SourceCommandType(document.Field(constructed, "type"), project) is not { Bases.Length: 0 } payload) return null;

        var fields = new Dictionary<string, CommandValue>(StringComparer.Ordinal);
        var steps = new List<OperandFact>();
        for (int index = invocations.Count - 1; index >= 0; index--)
        {
            int call = invocations[index];
            int[] arguments = Args(call);
            var methods = document.Implementations(builder.Node, Operation(call), arguments.Length).Take(2).ToArray();
            if (methods is not [int method] || document.CommandBuilderAssignments(method) is not {} assignments) return null;
            int[] parameters = document.Parameters(method).Select(parameter => document.Field(parameter, "name")).ToArray();
            foreach (int assignment in assignments)
            {
                int expression = document.Field(assignment, "right");
                int indexOfParameter = Array.FindIndex(parameters, name => document.SameUnchangedParameter(expression, name));
                fields[document.AssignedCommandField(assignment)] = new(expression, indexOfParameter >= 0 ? arguments[indexOfParameter] : -1);
            }
            steps.Add(new(CommandBuilderRole, "semantic_definition", document.Location(document.Field(method, "name")), Operation(call), []));
        }
        return new(builder, payload, document.Args(constructed).Select(n => fields.GetValueOrDefault(document.CommandFieldName(n))).ToArray(), steps);
    }

    private bool PlainCommandBuilderAllocation(int owner)
    {
        var members = Named(Field(owner, "body")).ToArray();
        return !members.Any(n => Kind(n) is "constructor_declaration" or "block" or "static_initializer") &&
            members.Where(n => Kind(n) == "field_declaration").SelectMany(Named).Where(n => Kind(n) == "variable_declarator")
                .Select(n => Field(n, "value")).All(value => value < 0 || Literal(value).State == "known");
    }

    private int[]? CommandBuilderAssignments(int method)
    {
        if (!Valid(method) || HasModifier(method, "static")) return null;
        var statements = Named(Field(method, "body")).ToArray();
        int result = statements.LastOrDefault(-1);
        if (Kind(result) != "return_statement" || Kind(Named(result).FirstOrDefault(-1)) != "this") return null;
        var assignments = new List<int>();
        foreach (int statement in statements.SkipLast(1))
        {
            if (Kind(statement) != "expression_statement" || Named(statement).ToArray() is not [int assignment] ||
                AssignedCommandField(assignment).Length == 0) return null;
            int rhs = Field(assignment, "right");
            if (rhs < 0 || Enumerable.Range(rhs, tree[rhs].Next - rhs).Any(n => Kind(n) is "this" or "assignment_expression" or "lambda_expression" ||
                Kind(n) == "method_invocation" && Receiver(n) < 0)) return null;
            assignments.Add(assignment);
        }
        return [.. assignments];
    }

    private (string Value, SourceMatch Definition, int[] Selectors)? TracePermission(CommandConstruction construction, string getter, JavaProject context)
    {
        int owner = construction.Payload.Node;
        if (CommandGetter(owner, getter) is not {} property) return null;
        var constructors = Named(Field(owner, "body")).Where(n => Kind(n) == "constructor_declaration" &&
            Parameters(n).Count() == construction.Arguments.Length).Take(2).ToArray();
        if (constructors is not [int constructor] || !Valid(constructor)) return null;
        var assignments = Named(Field(constructor, "body")).Where(n => Kind(n) == "expression_statement").Select(n => Named(n).FirstOrDefault(-1))
            .ToLookup(AssignedCommandField);
        if (assignments[Text(property.Name)].ToArray() is not [int assignment] || Lookup(Field(assignment, "left")) != property) return null;
        int expression = Field(assignment, "right");

        int[] parameters = Parameters(constructor).Select(parameter => Field(parameter, "name")).ToArray();
        string? permission = PermissionExpression(expression, parameters, construction, context, 12);
        if (permission is not { Length: > 0 }) return null;
        var selectors = new List<int>();
        for (int i = 0; i < parameters.Length; i++)
        {
            if (construction.Arguments[i] is not { CallerArgument: >= 0 } value) continue;
            if (assignments.Any(group => group.Key.Length != 0 && group.Take(2).ToArray() is [int write] &&
                Lookup(Field(write, "left")) is { IsField: true } field && IsFinalField(field) &&
                SameUnchangedParameter(Field(write, "right"), parameters[i])))
                selectors.Add(value.CallerArgument);
        }
        return (permission, Capture(expression), [.. selectors]);
    }

    private string? PermissionExpression(int expression, int[] parameters, CommandConstruction construction, JavaProject context, int depth)
    {
        if (depth == 0 || !Valid(expression)) return null;
        if (Kind(expression) == "string_literal") return RepositoryQueryText(expression, forProof: true);
        if (Kind(expression) == "binary_expression" && FieldText(expression, "operator") == "+")
            return PermissionExpression(Field(expression, "left"), parameters, construction, context, depth - 1) is {} left &&
                PermissionExpression(Field(expression, "right"), parameters, construction, context, depth - 1) is {} right ? left + right : null;
        int slot = Array.FindIndex(parameters, parameter => SameUnchangedParameter(expression, parameter));
        return slot >= 0 && construction.Arguments[slot] is {} value
            ? construction.Builder.Document.CommandConstant(value.Expression, context)
            : null;
    }

    private Binding? CommandGetter(int owner, string name)
    {
        var getters = Implementations(owner, name, 0).Take(2).ToArray();
        if (getters is [int getter])
            return Lookup(CommandResult(getter)) is { IsField: true } direct && direct.Scope == owner && IsFinalField(direct) ? direct : null;
        if (getters.Length != 0 || !name.StartsWith("get", StringComparison.Ordinal) ||
            !Annotations(owner).Any(a => AnnotationIs(a, "lombok.Getter") && !Named(Field(a, "arguments")).Any())) return null;
        return Named(Field(owner, "body")).Where(n => Kind(n) == "field_declaration" && HasModifier(n, "final") &&
                !HasModifier(n, "static") && !Annotations(n).Any(a => AnnotationIs(a, "lombok.Getter")))
            .SelectMany(Named).Where(n => Kind(n) == "variable_declarator")
            .Select(n => Field(n, "name")).Where(n => Text(n) is { Length: > 0 } field && name == "get" + char.ToUpperInvariant(field[0]) + field[1..])
            .Select(n => Lookup(n)).OfType<Binding>().SingleOrDefaultWhenUnique();
    }

    private string? CommandConstant(int value, JavaProject context)
    {
        if (Kind(value) == "string_literal") return RepositoryQueryText(value, forProof: true);
        string member;
        ProjectType? constants;
        if (Kind(value) == "identifier" && Lookup(value) == null)
        {
            member = Text(value);
            var imports = staticImports.Where(import => ShortName(import) == member).Take(2).ToArray();
            constants = imports is [string imported] ? context.Find(imported[..imported.LastIndexOf('.')]) : null;
        }
        else if (Kind(value) == "field_access" && Field(value, "object") is int qualifier && Lookup(qualifier) == null)
        {
            member = FieldText(value, "field");
            constants = SourceCommandType(qualifier, context);
        }
        else return null;
        if (constants == null) return null;
        int budget = 48;
        var document = constants.Document;
        int field = document.SqlConstantDeclaration(constants.Node, member, context, ref budget);
        return field >= 0 ? document.RepositoryQueryText(document.Field(field, "value"), forProof: true) : null;
    }

    private ProjectType? SourceCommandType(int type, JavaProject context)
    {
        string observed = Text(type);
        if (type < 0 || context.Find(TypeReference(observed)) is not {} resolved) return null;
        string shortName = ShortName(resolved.QualifiedName);
        if (tree.Ancestors(type).Any(n => SqlTypeParameter(n, shortName)) ||
            nestedTypes.TryGetValue(shortName, out var owners) && owners.Any(owner => Contains(owner, type))) return null;
        int generic = observed.IndexOf('<');
        string rawType = generic < 0 ? observed : observed[..generic].TrimEnd();
        return TypeMatches(observed, resolved.QualifiedName, type, context.TypeNames) ||
            rawType == shortName && resolved.Document.Package == Package ? resolved : null;
    }

    private Binding? CommandLocal(int use, int before) => Lookup(use) is { IsField: false } local && Stable(local, before) &&
        Method(local.Name) == Method(before) ? local : null;

    private bool IsFinalField(Binding field) => HasModifier(tree[tree[field.Name].Parent].Parent, "final");

    private int CommandResult(int method) => Named(Field(method, "body")).ToArray() is [int result] && Kind(result) == "return_statement"
        ? Named(result).FirstOrDefault(-1) : -1;

    private string CommandFieldName(int n) => Kind(n) == "field_access" && Kind(Field(n, "object")) == "this" ? FieldText(n, "field") : "";
    private string AssignedCommandField(int n) => Kind(n) == "assignment_expression" && FieldText(n, "operator") == "="
        ? CommandFieldName(Field(n, "left")) : "";
}
