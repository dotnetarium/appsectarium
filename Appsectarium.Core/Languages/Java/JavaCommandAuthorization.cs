namespace Appsectarium;

internal sealed partial class JavaDocument
{
    private const string CommandService = "org.apache.fineract.commands.service.PortfolioCommandSourceWritePlatformService";
    private const string CommandBuilder = "org.apache.fineract.commands.service.CommandWrapperBuilder";
    private const string CommandWrapper = "org.apache.fineract.commands.domain.CommandWrapper";
    private const string CommandConstants = "org.apache.fineract.commands.domain.CommandWrapperConstants";
    private const string CommandUser = "org.apache.fineract.useradministration.domain.AppUser";
    private const string CommandDispatch = "logCommandSource";

    internal const string CommandPermissionRole = "java_command_permission";
    internal const string CommandGuardRole = "java_command_permission_guard";
    internal const string CommandResourceRole = "java_command_resource_selector";
    internal const string CommandBuilderRole = "java_command_builder_definition";
    internal const string CommandDerivationRole = "java_command_permission_definition";
    internal static readonly string[] CommandReviewChecks = ["effective_service_binding", "alternate_authorization_branches", "caller_resource_authority"];

    internal sealed record CommandAuthorization(ProjectType Builder, ProjectType Constants, Location Derivation, Location Guard, string GuardText);

    internal static CommandAuthorization? FindCommandAuthorization(JavaProject project)
    {
        if (project.Find(CommandBuilder) is not { Bases.Length: 0 } builder || project.Find(CommandConstants) is not {} constants ||
            project.Find(CommandWrapper) is not {} wrapper || project.Find(CommandService) is not { Interface: true } contract ||
            project.UniqueDirectImplementation(CommandService) is not {} service ||
            !service.Document.Annotations(service.Node).Any(a => service.Document.AnnotationIs(a, "org.springframework.stereotype.Service")) ||
            contract.Document.CommandMethod(contract.Node, project, requireBody: false) < 0 || !builder.Document.PlainCommandBuilderAllocation(builder.Node)) return null;
        if (builder.Document.CommandPermissionDerivation(builder, wrapper, project) is not {} derivation ||
            service.Document.CommandGuard(service.Node, project) is not {} guard) return null;
        return new(builder, constants, derivation, guard.Location, guard.Text);
    }

    private bool PlainCommandBuilderAllocation(int owner)
    {
        var members = Named(Field(owner, "body")).ToArray();
        return !members.Any(n => Kind(n) is "constructor_declaration" or "block" or "static_initializer") &&
            members.Where(n => Kind(n) == "field_declaration").SelectMany(Named).Where(n => Kind(n) == "variable_declarator")
                .Select(n => Field(n, "value")).All(value => value < 0 || Literal(value).State == "known");
    }

    private int CommandMethod(int owner, JavaProject context, bool requireBody)
    {
        var matches = Named(Field(owner, "body")).Where(n => Kind(n) == "method_declaration" &&
            FieldText(n, "name") == CommandDispatch && Parameters(n).Count() == 1).Take(2).ToArray();
        return matches is [int method] && Valid(method) && (!requireBody || Field(method, "body") >= 0) &&
            CommandType(Field(Parameters(method).Single(), "type"), CommandWrapper, context) ? method : -1;
    }

    private SourceMatch? CommandGuard(int owner, JavaProject context)
    {
        int method = CommandMethod(owner, context, requireBody: true);
        if (method < 0) return null;
        int wrapper = ParameterName(method, 0);
        var calls = OperationsInMethod(method).ToArray();
        var dispatches = calls.Where(n => Operation(n) == "executeCommand" && Args(n) is [int command, ..] &&
            SameUnchangedParameter(command, wrapper) && Reach(n).State == "reachable").Take(2).ToArray();
        if (dispatches is not [int dispatch]) return null;
        var guards = calls.Where(n => Operation(n) == "validateHasPermissionTo" && Args(n) is [int argument] &&
            LocalBefore(argument, n) is { Value: int permission } && Operation(permission) == "getTaskPermissionName" &&
            Args(permission).Length == 0 && SameUnchangedParameter(Receiver(permission), wrapper) &&
            LocalBefore(Receiver(n), n) is { Type: int userType, Value: int authentication } && CommandType(userType, CommandUser, context) &&
            Operation(authentication) == "authenticatedUser" && Args(authentication) is [int subject] && SameUnchangedParameter(subject, wrapper) &&
            Kind(tree[n].Parent) == "expression_statement" && n < dispatch && Reach(n).State == "reachable").Take(2).ToArray();
        return guards is [int guard] ? Capture(guard) : null;
    }

    private Location? CommandPermissionDerivation(ProjectType builder, ProjectType wrapper, JavaProject context)
    {
        var builds = Implementations(builder.Node, "build", 0).Take(2).ToArray();
        if (builds is not [int build] || Named(Field(build, "body")).ToArray() is not [int returnNode] || Kind(returnNode) != "return_statement") return null;
        int creation = Named(returnNode).SingleOrDefault(-1);
        if (Kind(creation) != "object_creation_expression" || !CommandType(Field(creation, "type"), CommandWrapper, context) ||
            Named(creation).Any(n => Kind(n) == "class_body")) return null;
        int[] arguments = Args(creation);
        int action = Array.FindIndex(arguments, n => Text(n) == "this.actionName");
        int entity = Array.FindIndex(arguments, n => Text(n) == "this.entityName");
        int resource = Array.FindIndex(arguments, n => Text(n) == "this.entityId");
        return action >= 0 && entity >= 0 && resource >= 0 ? wrapper.Document.CommandPermissionAssignment(wrapper.Node, arguments.Length, action, entity, resource) : null;
    }

    private Location? CommandPermissionAssignment(int owner, int arity, int action, int entity, int resource)
    {
        var constructors = Named(Field(owner, "body")).Where(n => Kind(n) == "constructor_declaration" && Parameters(n).Count() == arity).Take(2).ToArray();
        if (constructors is not [int constructor] || !Valid(constructor)) return null;
        int body = Field(constructor, "body");
        var assignments = Named(body).Where(n => Kind(n) == "expression_statement").Select(n => Named(n).FirstOrDefault(-1))
            .ToLookup(CommandFieldAssignment);
        if (assignments["taskPermissionName"].ToArray() is not [int assignment] || assignments["entityId"].ToArray() is not [int selection] ||
            !SameUnchangedParameter(Field(selection, "right"), ParameterName(constructor, resource)) ||
            Lookup(Field(assignment, "left")) is not { IsField: true } slot ||
            !HasModifier(tree[tree[slot.Name].Parent].Parent, "final") || !CommandPermissionGetter(owner, slot)) return null;
        int value = Field(assignment, "right"), left = Field(value, "left");
        return Kind(value) == "binary_expression" && FieldText(value, "operator") == "+" && Kind(left) == "binary_expression" &&
            FieldText(left, "operator") == "+" && Literal(Field(left, "right")).Value is StringLiteral { Value: "_" } &&
            SameUnchangedParameter(Field(left, "left"), ParameterName(constructor, action)) &&
            SameUnchangedParameter(Field(value, "right"), ParameterName(constructor, entity)) ? Location(assignment) : null;
    }

    private bool CommandPermissionGetter(int owner, Binding slot)
    {
        var getters = Implementations(owner, "getTaskPermissionName", 0).Take(2).ToArray();
        if (getters is [int getter])
            return Named(Field(getter, "body")).ToArray() is [int result] && Kind(result) == "return_statement" &&
                Lookup(Named(result).FirstOrDefault(-1)) == slot;
        return getters.Length == 0 && Annotations(owner).Any(a => AnnotationIs(a, "lombok.Getter") && !Named(Field(a, "arguments")).Any()) &&
            !Annotations(tree[tree[slot.Name].Parent].Parent).Any(a => AnnotationIs(a, "lombok.Getter"));
    }

    private bool CommandType(int type, string canonical, JavaProject context) =>
        type >= 0 && TypeReference(Text(type)) == canonical && TypeMatches(Text(type), canonical, type, context.TypeNames) &&
        !tree.Ancestors(type).Any(n => SqlTypeParameter(n, ShortName(canonical)));

    private Binding? LocalBefore(int use, int n) => Lookup(use) is { IsField: false } local && Stable(local, n) &&
        Method(local.Name) == Method(n) ? local : null;

    private string CommandFieldAssignment(int n) => Kind(n) == "assignment_expression" && FieldText(n, "operator") == "=" &&
        Kind(Field(Field(n, "left"), "object")) == "this" ? FieldText(Field(n, "left"), "field") : "";

    private OperandFact[]? CommandAuthorizationFacts(int method)
    {
        int body = Field(method, "body"), result = Named(body).LastOrDefault(-1);
        if (Kind(result) != "return_statement") return null;
        int call = Named(result).FirstOrDefault(-1), receiver = Receiver(call);
        if (Operation(call) != CommandDispatch || SqlNameCanBeShadowed(receiver) || Lookup(receiver) is not { IsField: true } service ||
            service.Scope != Ancestor(method, TypeDeclaration) || !HasModifier(tree[tree[service.Name].Parent].Parent, "final") ||
            !CommandType(service.Type, CommandService, project) ||
            Args(call) is not [int command] || OperationsInMethod(method).Count(n => Operation(n) == CommandDispatch) != 1 ||
            project.CommandAuthorization.Value is not {} authorization) return null;
        if (Kind(command) == "identifier")
        {
            if (LocalBefore(command, call) is not {} binding || writes.ContainsKey(binding.Name)) return null;
            int declaration = tree[tree[binding.Name].Parent].Parent;
            if (tree[declaration].Parent != body || !HasModifier(declaration, "final")) return null;
            command = binding.Value;
        }
        return TraceCommandBuilder(command, authorization);
    }

    private OperandFact[]? TraceCommandBuilder(int command, CommandAuthorization authorization)
    {
        if (Operation(command) != "build" || Args(command).Length != 0) return null;
        var invocations = new List<int>();
        int creation = Receiver(command);
        while (Kind(creation) == "method_invocation" && invocations.Count < 12)
        {
            invocations.Add(creation);
            creation = Receiver(creation);
        }
        if (Kind(creation) != "object_creation_expression" || Args(creation).Length != 0 || Named(creation).Any(n => Kind(n) == "class_body") ||
            !CommandType(Field(creation, "type"), CommandBuilder, project)) return null;

        var builder = authorization.Builder.Document;
        string? action = null, entity = null;
        var facts = new List<OperandFact>();
        int resource = -1;
        for (int index = invocations.Count - 1; index >= 0; index--)
        {
            int call = invocations[index];
            var arguments = Args(call);
            var methods = builder.Implementations(authorization.Builder.Node, Operation(call), arguments.Length).Take(2).ToArray();
            if (methods is not [int method] || builder.CommandBuilderAssignments(method) is not {} assignments) return null;
            foreach (int assignment in assignments)
            {
                int value = builder.Field(assignment, "right");
                switch (builder.CommandFieldAssignment(assignment))
                {
                    case "actionName": action = builder.CommandConstant(value, authorization.Constants, project); break;
                    case "entityName": entity = builder.CommandConstant(value, authorization.Constants, project); break;
                    case "entityId":
                        int slot = Array.FindIndex(builder.Parameters(method).ToArray(), parameter =>
                            builder.SameUnchangedParameter(value, builder.Field(parameter, "name")));
                        resource = slot >= 0 ? arguments[slot] : -1;
                        break;
                }
            }
            facts.Add(new(CommandBuilderRole, "semantic_definition", builder.Location(builder.Field(method, "name")), Operation(call), []));
        }
        if (action == null || entity == null) return null;
        facts.InsertRange(0, [new(CommandPermissionRole, "semantic_definition", Location(command), action + "_" + entity, []),
            new(CommandDerivationRole, "semantic_definition", authorization.Derivation, "actionName + \"_\" + entityName", []),
            new(CommandGuardRole, "semantic_definition", authorization.Guard, authorization.GuardText, CommandReviewChecks)]);
        if (resource >= 0) facts.Add(new(CommandResourceRole, "semantic_definition", Location(resource), Capture(resource).Text, []));
        return [.. facts];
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
            if (Kind(statement) != "expression_statement" || Named(statement).ToArray() is not [int assignment] || CommandFieldAssignment(assignment).Length == 0) return null;
            int rhs = Field(assignment, "right");
            if (rhs < 0 || Enumerable.Range(rhs, tree[rhs].Next - rhs).Any(n => Kind(n) is "this" or "assignment_expression" or "lambda_expression" ||
                Kind(n) == "method_invocation" && Receiver(n) < 0)) return null;
            assignments.Add(assignment);
        }
        return [.. assignments];
    }

    private string? CommandConstant(int value, ProjectType constants, JavaProject context)
    {
        if (Kind(value) == "string_literal") return RepositoryQueryText(value, forProof: true);
        string name = Text(value);
        if (Kind(value) != "identifier" || Lookup(value) != null || !staticImports.Contains(CommandConstants + "." + name) ||
            staticImports.Count(import => ShortName(import) == name) != 1) return null;
        int budget = 48;
        var document = constants.Document;
        int field = document.SqlConstantDeclaration(constants.Node, name, context, ref budget);
        return field >= 0 ? document.RepositoryQueryText(document.Field(field, "value"), forProof: true) : null;
    }
}
