namespace Appsectarium;

internal sealed partial class JavaDocument
{
    private static readonly string[] RestNamespaces = ["jakarta.ws.rs.", "javax.ws.rs."];
    private sealed record CommandGuard(string Getter, SourceMatch Call, SourceMatch Denial);

    private static CommandGuard? FindPermissionGuard(ProjectType contract, string dispatch, ProjectType payload, JavaProject context)
    {
        var declarations = contract.Document.CommandDispatchMethods(contract.Node, dispatch, payload, context).Take(2).ToArray();
        if (declarations.Length != 1 || context.DirectImplementations(contract.QualifiedName).SingleOrDefaultWhenUnique() is not {} service ||
            !service.Document.Annotations(service.Node).Any(annotation =>
                service.Document.AnnotationIs(annotation, "org.springframework.stereotype.Service"))) return null;
        return service.Document.FindPermissionGuard(service.Node, dispatch, payload, context);
    }

    private IEnumerable<int> CommandDispatchMethods(int owner, string dispatch, ProjectType payload, JavaProject context) =>
        Named(Field(owner, "body")).Where(n => Kind(n) == "method_declaration" && FieldText(n, "name") == dispatch &&
            Parameters(n).ToArray() is [int parameter] && SourceCommandType(Field(parameter, "type"), context) == payload);

    private CommandGuard? FindPermissionGuard(int owner, string dispatch, ProjectType payload, JavaProject context)
    {
        var declarations = CommandDispatchMethods(owner, dispatch, payload, context).Take(2).ToArray();
        if (declarations is not [int method] || !Valid(method) || HasModifier(method, "static")) return null;
        int wrapper = ParameterName(method, 0);
        int result = Named(Field(method, "body")).LastOrDefault(-1);
        int execution = Kind(result) == "return_statement" ? Named(result).FirstOrDefault(-1) : -1;
        if (Operation(execution).Length == 0 || Receiver(execution) < 0 ||
            !Args(execution).Any(arg => SameUnchangedParameter(arg, wrapper))) return null;
        var guards = new List<CommandGuard>();
        foreach (int call in OperationsInMethod(method))
        {
            if (call >= execution || Kind(tree[call].Parent) != "expression_statement" ||
                Args(call) is not [int argument] || Reach(call).State != "reachable" ||
                CommandLocal(Receiver(call), call) is not {} principal ||
                !Args(principal.Value).Any(arg => SameUnchangedParameter(arg, wrapper)) ||
                SourceCommandType(principal.Type, context) is not {} principalType) continue;

            int getter = CommandLocal(argument, call)?.Value ?? argument;
            if (Operation(getter).Length == 0 || Args(getter).Length != 0 ||
                !SameUnchangedParameter(Receiver(getter), wrapper) ||
                principalType.Document.DeniedCommand(principalType.Node, Operation(call), context) is not {} denial) continue;
            guards.Add(new(Operation(getter), Capture(call), denial));
        }
        return guards.SingleOrDefaultWhenUnique();
    }

    private SourceMatch? DeniedCommand(int owner, string name, JavaProject context)
    {
        var methods = Implementations(owner, name, 1).Take(2).ToArray();
        if (methods is not [int method] || FieldText(method, "type") != "void") return null;
        int parameter = ParameterName(method, 0);
        int type = Field(tree[parameter].Parent, "type");
        if (!TypeMatches(Text(type), "java.lang.String", type, context.TypeNames)) return null;
        foreach (int statement in Named(Field(method, "body")).Where(n => Kind(n) == "if_statement"))
        {
            int test = Field(statement, "condition");
            if (test < 0 || !Enumerable.Range(test, tree[test].Next - test).Any(n =>
                    Kind(n) == "identifier" && SameUnchangedParameter(n, parameter))) continue;
            int rejection = Field(statement, "consequence");
            if (Kind(rejection) == "block") rejection = Named(rejection).LastOrDefault(-1);
            if (Kind(rejection) != "throw_statement") continue;
            int exception = Named(rejection).FirstOrDefault(-1);
            if (Kind(exception) == "object_creation_expression" && CommandAccessDenied(Field(exception, "type"), context))
                return Capture(rejection);
        }
        return null;
    }

    private bool CommandAccessDenied(int type, JavaProject context)
    {
        string observed = Text(type);
        if (TypeMatches(observed, "java.lang.SecurityException", type, context.TypeNames) ||
            TypeMatches(observed, "org.springframework.security.access.AccessDeniedException", type, context.TypeNames)) return true;
        var declared = SourceCommandType(type, context);
        foreach (string rest in RestNamespaces)
        {
            if (TypeMatches(observed, rest + "ForbiddenException", type, context.TypeNames)) return true;
            if (declared == null) continue;
            string contract = rest + "ext.ExceptionMapper";
            var mappers = context.DirectImplementations(contract).Where(mapper =>
                mapper.Document.MapsException(mapper.Node, contract, declared, rest, context)).Take(2).ToArray();
            if (mappers is [var single] && single.Document.ReturnsForbidden(single.Node, declared, rest, context)) return true;
        }
        return false;
    }

    private bool MapsException(int owner, string contract, ProjectType exception, string rest, JavaProject context) =>
        Annotations(owner).Any(annotation => AnnotationIs(annotation, rest + "ext.Provider")) &&
        SqlBaseTypes(owner).Where(n => Kind(n) == "generic_type" && TypeReference(Text(n)) == contract)
            .SelectMany(Named).Where(n => Kind(n) == "type_arguments")
            .Any(n => Named(n).ToArray() is [int argument] && SourceCommandType(argument, context) == exception);

    private bool ReturnsForbidden(int owner, ProjectType exception, string rest, JavaProject context)
    {
        var methods = Implementations(owner, "toResponse", 1).Take(2).ToArray();
        if (methods is not [int method] || SourceCommandType(Field(Parameters(method).Single(), "type"), context) != exception) return false;
        int result = Named(Field(method, "body")).LastOrDefault(-1);
        int expression = Kind(result) == "return_statement" ? Named(result).FirstOrDefault(-1) : -1;
        for (int depth = 0; depth < 8 && Kind(expression) == "method_invocation"; depth++, expression = Receiver(expression))
        {
            if (Operation(expression) != "status" || Args(expression) is not [int status] || Lookup(Receiver(expression)) != null ||
                !TypeMatches(Text(Receiver(expression)), rest + "core.Response", expression, context.TypeNames)) continue;
            int type = Field(status, "object");
            return Literal(status).Value is NumberLiteral { Value: "403" } ||
                FieldText(status, "field") == "FORBIDDEN" && Lookup(type) == null &&
                TypeMatches(Text(type), rest + "core.Response.Status", type, context.TypeNames);
        }
        return false;
    }
}
