namespace Appsectarium;

internal sealed partial class JavaDocument
{
    internal const string FixedSqlTextProof = "fixed_java_sql_text";
    private static readonly string[] SqlKnownBaseTypes = ["java.lang.Object", "org.springframework.jdbc.core.RowMapper"];
    private readonly HashSet<int> fixedSqlHelpers = [];
    private HashSet<(int Method, string Name)>? sqlShadowNames;

    private sealed class FixedSqlAnalysis
    {
        internal int Budget = 768;
        internal List<OperandFact>? Definitions;
        internal int DefinitionCount => Definitions?.Count ?? 0;
    }

    private void RecordSqlShadow(int declaration, int name)
    {
        if (Kind(name) == "identifier") (sqlShadowNames ??= []).Add((Method(declaration), Text(name)));
    }

    private bool SqlNameCanBeShadowed(int use) => Kind(use) == "identifier" &&
        sqlShadowNames?.Contains((Method(use), Text(use))) == true;

    private bool FixedSqlText(int expression, out List<OperandFact>? definitions)
    {
        var analysis = new FixedSqlAnalysis();
        bool fixedText = FixedSqlText(expression, 64, analysis);
        definitions = analysis.Definitions;
        return fixedText;
    }

    private bool FixedSqlText(int expression, int depth, FixedSqlAnalysis analysis)
    {
        if (--analysis.Budget < 0 || depth == 0 || !Valid(expression)) return false;
        int n = Unwrap(expression);
        depth--;
        switch (Kind(n))
        {
            case "string_literal":
                return !Named(n).Any(child => Kind(child) == "string_interpolation");
            case "character_literal" or "decimal_integer_literal" or "hex_integer_literal" or "binary_integer_literal" or
                "octal_integer_literal" or "decimal_floating_point_literal" or "hex_floating_point_literal" or "true" or "false":
                return true;
            case "binary_expression" when FieldText(n, "operator") == "+":
                return FixedSqlText(Field(n, "left"), depth, analysis) && FixedSqlText(Field(n, "right"), depth, analysis);
            case "ternary_expression":
                return FixedSqlText(Field(n, "consequence"), depth, analysis) && FixedSqlText(Field(n, "alternative"), depth, analysis);
            case "identifier" or "field_access":
                return SqlBinding(n) is {} binding ? FixedSqlText(SqlInitializer(binding), depth, analysis) :
                    FixedSqlLocal(n, depth, analysis) || FixedSqlConstant(n, analysis);
            case "method_invocation" when Args(n).Length == 0:
                if (Operation(n) == "toString")
                {
                    int checkpoint = analysis.DefinitionCount;
                    if (FixedSqlBuilder(Receiver(n), depth, analysis)) return true;
                    analysis.Definitions?.RemoveRange(checkpoint, analysis.DefinitionCount - checkpoint);
                }
                return FixedSqlHelper(SqlHelperTarget(n), depth, analysis);
            default:
                return false;
        }
    }

    private bool FixedSqlLocal(int use, int depth, FixedSqlAnalysis analysis)
    {
        if (Kind(use) != "identifier" || SqlNameCanBeShadowed(use) || Lookup(use) is not { IsField: false, Value: >= 0 } local ||
            !writes.TryGetValue(local.Name, out var assignments) || assignments.Count > 16 ||
            Method(use) != Method(local.Name) || SqlOwner(use) != SqlOwner(local.Name) || !Valid(local.Scope)) return false;
        int declarator = tree[local.Name].Parent;
        if (!Valid(declarator) || Field(declarator, "dimensions") >= 0 ||
            !SqlStringType(tree[declarator].Parent, project, ref analysis.Budget) ||
            !FixedSqlLocalValue(local.Value, depth, analysis)) return false;

        // Any replacement can reach the read. For appends, also bound the number of updates per local lifetime.
        foreach (int write in assignments)
        {
            if (!Valid(write) || Method(write) != Method(use) || Kind(tree[write].Parent) != "expression_statement") return false;
            string op = FieldText(write, "operator");
            if (op != "=" && (op != "+=" || RepeatedSqlUpdate(write, local.Scope))) return false;
            if (!FixedSqlLocalValue(Field(write, "right"), depth, analysis)) return false;
        }
        var definitions = analysis.Definitions ??= [];
        var initializer = Capture(local.Value);
        definitions.Add(new("query", "semantic_definition", initializer.Location, initializer.Text, []));
        foreach (int write in assignments)
        {
            var assignment = Capture(write);
            definitions.Add(new("query", "semantic_definition", assignment.Location, assignment.Text, []));
        }
        return true;
    }

    private bool FixedSqlLocalValue(int expression, int depth, FixedSqlAnalysis analysis) =>
        Kind(expression) == "null_literal" || FixedSqlText(expression, depth, analysis);

    private Binding? SqlBinding(int use)
    {
        int owner = SqlOwner(use);
        if (owner < 0 || SqlNameCanBeShadowed(use) || Lookup(use) is not {} binding || owner != SqlOwner(binding.Name) || !Valid(tree[binding.Name].Parent))
            return null;
        // A syntax error in the scope can hide a write from the binding index.
        if (!binding.IsField) return Method(use) == Method(binding.Name) && Valid(binding.Scope) && !writes.ContainsKey(binding.Name) ? binding : null;
        return Contains(binding.Scope, use) && HasModifier(tree[tree[binding.Name].Parent].Parent, "final") ? binding : null;
    }

    private int SqlInitializer(Binding binding)
    {
        if (!writes.TryGetValue(binding.Name, out var assignments)) return binding.Value;
        if (!binding.IsField || binding.Value >= 0 || assignments is not [int assignment] || FieldText(assignment, "operator") != "=") return -1;
        // A blank final field can be proved when its sole write is in its own constructor.
        int owner = SqlOwner(binding.Name), constructor = Method(assignment);
        return Kind(constructor) == "constructor_declaration" && SqlOwner(constructor) == owner &&
            Kind(tree[assignment].Parent) == "expression_statement" && tree[tree[assignment].Parent].Parent == Field(constructor, "body")
            ? Field(assignment, "right") : -1;
    }

    private int SqlOwner(int n) => Ancestor(n, kind => kind is "class_body" or "interface_body" or "enum_body") is int body && body >= 0 &&
        TypeDeclaration(Kind(tree[body].Parent)) ? tree[body].Parent : -1;

    private int SqlLexicalType(string name, int use)
    {
        if (name.Length == 0 || name.Contains('.') || localTypeNames.Contains(name) || SqlOwner(use) < 0 ||
            tree.Ancestors(use).Any(n => (TypeDeclaration(Kind(n)) || MethodDeclaration(Kind(n))) && SqlTypeParameter(n, name))) return -1;
        for (int owner = SqlOwner(use); owner >= 0; owner = SqlOwner(owner))
        {
            if (FieldText(owner, "name") == name) return owner;
            int member = Named(Field(owner, "body")).FirstOrDefault(n => TypeDeclaration(Kind(n)) && FieldText(n, "name") == name, -1);
            if (member >= 0) return member;
            // An inherited member type can hide a name from the surrounding declaration.
            if (SqlInheritedNames(owner)) return -1;
        }
        return Named(0).FirstOrDefault(n => TypeDeclaration(Kind(n)) && FieldText(n, "name") == name, -1);
    }

    private IEnumerable<int> SqlBaseTypes(int owner) => Named(owner)
        .Where(n => Kind(n) is "superclass" or "super_interfaces" or "extends_interfaces")
        .SelectMany(Named).SelectMany(n => Kind(n) == "type_list" ? Named(n) : [n]);

    private bool SqlInheritedNames(int owner) => SqlBaseTypes(owner).Any(type => !TypeAny(Text(type), SqlKnownBaseTypes, type));

    private bool SqlTypeParameter(int declaration, string name) => Named(Field(declaration, "type_parameters"))
        .Any(parameter => Text(Named(parameter).FirstOrDefault(n => Kind(n) == "type_identifier", -1)) == name);

    private bool InheritedNameIsUnshadowed(int owner, string name, JavaProject context, int depth, ref int budget,
        bool includeFields = false, string? additionalKnownBase = null)
    {
        if (depth == 0 || budget < 0) return false;
        foreach (int type in SqlBaseTypes(owner))
        {
            if (!Valid(type)) return false;
            string reference = Text(type);
            if (TypeAny(reference, SqlKnownBaseTypes, type, context.TypeNames) || additionalKnownBase != null &&
                TypeMatches(reference, additionalKnownBase, type, context.TypeNames)) continue;
            if (--budget < 0 || SqlSourceBaseName(owner, type, context) is not {} canonical || context.Find(canonical) is not {} parent ||
                parent.Document.SqlDeclaresMember(parent.Node, name, includeFields) ||
                !parent.Document.InheritedNameIsUnshadowed(parent.Node, name, context, depth - 1, ref budget, includeFields, additionalKnownBase)) return false;
        }
        return true;
    }

    private string? SqlSourceBaseName(int owner, int type, JavaProject context)
    {
        // Resolve source base names from top-level declarations. Nested base names can
        // depend on enclosing and inherited members outside this lookup.
        if (tree[owner].Parent != 0) return null;
        if (Kind(type) == "generic_type") type = Named(type).FirstOrDefault(-1);
        string reference = Text(type);
        if (Kind(type) is not ("type_identifier" or "scoped_type_identifier")) return null;
        int dot = reference.IndexOf('.');
        string first = dot < 0 ? reference : reference[..dot];
        if (SqlTypeParameter(owner, first) || staticImports.Any(import => ShortName(import) == "*" || ShortName(import) == first)) return null;
        var matchingImports = imports.Where(import => ShortName(import) == first).Take(2).ToArray();
        if (dot >= 0)
            return matchingImports.Length == 0 && !DeclaresAt(first, type) && !context.ContainsType(Package, first) ? reference : null;
        if (nestedTypes.TryGetValue(first, out var owners) && owners.Any(n => Contains(n, type))) return null;
        return matchingImports.Length switch
        {
            0 => Qualify(reference),
            1 => matchingImports[0],
            _ => null
        };
    }

    private int SqlHelperTarget(int call)
    {
        int receiver = Receiver(call), owner;
        bool exactInstance = false, typeQualifier = false;
        if (receiver < 0 || Kind(receiver) == "this") owner = SqlOwner(call);
        else if (!SqlNameCanBeShadowed(receiver) && Lookup(receiver) is {} binding &&
            SqlOwner(receiver) == SqlOwner(binding.Name) && Valid(tree[binding.Name].Parent))
        {
            string declared = Text(binding.Type);
            owner = SqlLexicalType(declared, binding.Type);
            if (SqlBinding(receiver) == null)
            {
                // Reassigning a reference to a final class cannot change its method dispatch.
                if (!FinalClass(owner)) return -1;
            }
            else
            {
                int initializer = SqlInitializer(binding);
                if (Kind(initializer) == "object_creation_expression" && !Named(initializer).Any(n => Kind(n) == "class_body"))
                {
                    int allocated = SqlLexicalType(FieldText(initializer, "type"), initializer);
                    if (declared == "var") owner = allocated;
                    exactInstance = owner >= 0 && allocated == owner;
                }
            }
        }
        else if (Kind(receiver) == "identifier" && !SqlNameCanBeShadowed(receiver) && Lookup(receiver) == null)
        {
            for (int context = SqlOwner(call); context >= 0; context = SqlOwner(context))
                if (SqlInheritedNames(context)) return -1;
            owner = SqlLexicalType(Text(receiver), receiver);
            typeQualifier = true;
        }
        else return -1;

        if (owner < 0 || !Valid(owner) || Kind(owner) != "class_declaration") return -1;
        string name = Operation(call);
        int resolved = -1;
        foreach (int method in Named(Field(owner, "body")))
        {
            if (Kind(method) != "method_declaration" || FieldText(method, "name") != name || Parameters(method).Any()) continue;
            if (resolved >= 0) return -1;
            resolved = method;
        }
        if (!Valid(resolved) || !TypeMatches(FieldText(resolved, "type"), "java.lang.String", resolved)) return -1;
        if (HasModifier(resolved, "static"))
            return typeQualifier || receiver < 0 || Kind(receiver) == "this" ? resolved : -1;
        if (typeQualifier) return -1;
        return exactInstance || HasModifier(owner, "final") || HasModifier(resolved, "final") || HasModifier(resolved, "private") ? resolved : -1;
    }

    private bool FixedSqlHelper(int method, int depth, FixedSqlAnalysis analysis)
    {
        if (method < 0 || depth == 0 || analysis.Budget < 0) return false;
        if (fixedSqlHelpers.Contains(method)) return true;
        int body = Field(method, "body");
        if (!Valid(body)) return false;
        int checkpoint = analysis.DefinitionCount;
        bool sawReturn = false;
        for (int n = body + 1; n < tree[body].Next; n++)
        {
            if (Kind(n) is "lambda_expression" or "class_body" || TypeDeclaration(Kind(n)))
            {
                n = tree[n].Next - 1;
                continue;
            }
            if (Kind(n) != "return_statement") continue;
            if (!FixedSqlText(Named(n).FirstOrDefault(-1), depth, analysis)) return false;
            sawReturn = true;
        }
        if (sawReturn && analysis.DefinitionCount == checkpoint) fixedSqlHelpers.Add(method);
        return sawReturn;
    }

    private bool FixedSqlBuilder(int receiver, int depth, FixedSqlAnalysis analysis)
    {
        receiver = Unwrap(receiver);
        if (Kind(receiver) == "object_creation_expression") return FixedBuilderCreation(receiver, depth, analysis);
        if (Operation(receiver) == "append" && Args(receiver) is [int value] && depth > 0)
            return FixedSqlText(value, depth - 1, analysis) && FixedSqlBuilder(Receiver(receiver), depth - 1, analysis);
        if (Kind(receiver) != "identifier" || SqlBinding(receiver) is not { IsField: false } binding ||
            !FixedBuilderCreation(binding.Value, depth, analysis)) return false;

        string name = Text(binding.Name);
        for (int n = tree[binding.Name].Next; n < tree[binding.Scope].Next; n++)
        {
            if (Kind(n) != "identifier" || Text(n) != name || Lookup(n) != binding) continue;
            int call = tree[n].Parent;
            if (Receiver(call) != n || Method(call) != Method(receiver) || RepeatedSqlUpdate(call, binding.Scope)) return false;
            while (Operation(call) == "append" && Args(call) is [int appended] && FixedSqlText(appended, depth, analysis))
            {
                int parent = tree[call].Parent;
                if (Kind(parent) == "expression_statement") { call = parent; break; }
                if (Receiver(parent) != call) return false;
                call = parent;
            }
            if (Kind(call) != "expression_statement" && (Operation(call) != "toString" || Args(call).Length != 0)) return false;
        }
        return true;
    }

    private bool RepeatedSqlUpdate(int update, int scope) => Kind(scope) == "for_statement" ||
        tree.Ancestors(update).TakeWhile(parent => parent != scope).Any(parent =>
            Kind(parent) is "lambda_expression" or "class_body" or "for_statement" or "enhanced_for_statement" or "while_statement" or "do_statement");

    private bool FixedBuilderCreation(int creation, int depth, FixedSqlAnalysis analysis)
    {
        if (Kind(creation) != "object_creation_expression") return false;
        string type = FieldText(creation, "type");
        if (!TypeAny(type, ["java.lang.StringBuilder", "java.lang.StringBuffer"], creation))
            return false;
        if (!type.Contains('.'))
        {
            if (staticImports.Any(import => ShortName(import) == type)) return false;
            for (int owner = SqlOwner(creation); owner >= 0; owner = SqlOwner(owner))
                if (!InheritedNameIsUnshadowed(owner, type, project, 16, ref analysis.Budget)) return false;
        }
        return Args(creation) switch
        {
            [] => true,
            [int initial] => FixedSqlText(initial, depth, analysis),
            _ => false
        };
    }
}
