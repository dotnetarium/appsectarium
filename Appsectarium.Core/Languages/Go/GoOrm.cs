namespace Appsectarium;

internal sealed partial class GoDocument
{
    private static bool GormQuery(string method) => method is "Where" or "Or" or "Not" or "Raw" or "Exec" or "Order" or "Select" or
        "Group" or "Having" or "Joins" or "InnerJoins" or "Table";

    private static bool GormChain(string method) => GormQuery(method) || method is "WithContext" or "Session" or "Debug" or "Model" or
        "Scopes" or "Limit" or "Offset" or "Distinct" or "Omit" or "Clauses" or "Preload" or "Unscoped" or "Set" or "InstanceSet" or
        "Attrs" or "Assign" or "First" or "Take" or "Last" or "Find" or "FindInBatches" or "FirstOrInit" or "FirstOrCreate" or
        "Create" or "CreateInBatches" or "Save" or "Update" or "Updates" or "UpdateColumn" or "UpdateColumns" or "Delete" or
        "Count" or "Pluck" or "Scan" or "Begin" or "Commit" or "Rollback" or "SavePoint" or "RollbackTo";

    private static bool XormQuery(string receiver, string method) => method is "Exec" or "Query" or "QueryString" or "QueryInterface" or
        "SQL" or "Sql" or "Where" or "Having" or "OrderBy" or "Select" or "GroupBy" or "Join" or "Table" ||
        receiver == "xorm.io/xorm.Session" && method is "And" or "Or";

    private static bool XormChain(string receiver, string method) =>
        method is "Context" or "ID" or "In" or "NotIn" or "Cols" or "Distinct" or "Limit" or "Alias" or "NoCache" or "UseBool" or
            "Asc" or "Desc" or "Omit" or "Unscoped" or "AllCols" or "MustCols" or "Where" or "Having" or "OrderBy" or "Select" or
            "GroupBy" or "Join" or "Table" or "Sql" or "SQL" ||
        (receiver == "xorm.io/xorm.Engine" ? method == "NewSession" : method is "And" or "Or");

    internal static bool ModeledMethod(string owner, string name) => owner switch
    {
        "gorm.io/gorm.DB" => GormChain(name) || name == "DB",
        "xorm.io/xorm.Engine" or "xorm.io/xorm.Session" => XormQuery(owner, name) || XormChain(owner, name),
        "database/sql.DB" or "database/sql.Tx" or "database/sql.Conn" => name is "Query" or "QueryContext" or "QueryRow" or "QueryRowContext" or
            "Exec" or "ExecContext" or "Prepare" or "PrepareContext" or "Begin" or "BeginTx" or "Conn",
        "database/sql.Stmt" => name is "Query" or "QueryContext" or "QueryRow" or "QueryRowContext" or "Exec" or "ExecContext",
        "net/http.Request" => name is "FormValue" or "PostFormValue" or "PathValue" or "Cookie" or "FormFile",
        "net/http.Client" => name == "Do",
        "net/http.ServeMux" => name == "HandleFunc",
        "net/http.ResponseWriter" => name == "Header",
        "net/url.URL" => name is "Query" or "IsAbs" or "String",
        "encoding/gob.Decoder" => name == "Decode",
        GoApi.Otto + ".Otto" => name == "Run",
        _ => false
    };

    private void CollectGorm(Call call)
    {
        if (!GormQuery(call.Method) || call.Arg(0) < 0) return;
        int structure = call.Method is "Where" or "Or" or "Not" ? OrmCondition(call.Arg(0), "gorm", 0) : -1;
        bool bindsValues = call.Method is "Where" or "Or" or "Not" or "Raw" or "Exec" or "Having" or "Joins" or "InnerJoins" or "Select";
        CollectOrmQuery(call, "gorm", 0, structure, bindsValues);
    }

    private void CollectXorm(Call call, string receiver)
    {
        if (!XormQuery(receiver, call.Method)) return;
        int slot = call.Method == "Join" ? 2 : 0;
        if (call.Arg(slot) < 0) return;
        bool canUseObject = call.Method is "Where" or "And" or "Or";
        bool bindsValues = call.Method is "Where" or "And" or "Or" or "SQL" or "Sql" or "Join" or "Exec" or "Query" or "QueryString" or "QueryInterface";
        int structure = canUseObject ? OrmCondition(call.Arg(slot), "xorm", 0) : -1;
        CollectOrmQuery(call, "xorm", slot, structure, bindsValues);
    }

    private void CollectOrmQuery(Call call, string orm, int slot, int structure, bool bindsValues)
    {
        int query = call.Arg(slot);
        int parameter = bindsValues ? call.Arg(slot + 1) : -1;
        bool structured = structure >= 0;
        List<string> tags = ["database", orm, call.Method];
        if (structured) tags.AddRange(["query-role:structured-filter", "query-structure:" + orm + "-condition-object"]);
        var operands = Operands(("query", query), ("structured_filter", structured ? query : -1), ("parameters", parameter));
        int dynamicKey = structured ? -1 : DynamicOrmKey(query);
        if (dynamicKey >= 0) operands.Add("dynamic_operand", dynamicKey);
        if (parameter >= 0)
            for (int i = slot + 2; i < call.Args.Length; i++) operands.Add("bound_argument_" + (i - slot - 1), call.Args[i]);
        OperandFact[]? facts = structured ? [new("query", "query_structure", Location(structure), Text(structure), ["fixed_go_orm_condition"])] :
            dynamicKey >= 0 ? [new("query", "local_operand_origin", Location(dynamicKey), Text(dynamicKey), ["dynamic_orm_key"])] : null;
        Synthetic(call.Node, "go-" + orm + "-query", "sink", "database_query", Cwes("CWE-89"), [.. tags], operands,
            facts: facts);
        if (!structured && parameter >= 0 && FixedQuery(query, 0))
            Catalog(call.Node, "go-sql-parameterization", Operands(("parameter", parameter), ("query", query)));
    }

    // ORM condition objects are API data, not a SQL string. Only close a direct,
    // source-visible tree whose SQL fragments and identifier slots are fixed.
    private int OrmCondition(int n, string orm, int depth)
    {
        if (depth >= 8) return -1;
        int literal = StructuredCondition(n);
        if (literal >= 0) return literal;
        if (orm == "xorm")
        {
            int builderMap = StructuredXormBuilderMap(n, depth);
            if (builderMap >= 0) return builderMap;
        }
        n = Unwrap(n);
        if (Kind(n) != "call_expression") return -1;
        var call = Site(n);
        if (orm == "xorm")
        {
            if (call.Canonical is "xorm.io/builder.And" or "xorm.io/builder.Or" &&
                call.Args.Length > 0 && call.Args.All(arg => OrmCondition(arg, orm, depth + 1) >= 0)) return n;
            if (call.Canonical == "xorm.io/builder.Expr" && call.Args.Length > 0 && FixedQuery(call.Arg(0), 0) &&
                call.Args.Skip(1).All(arg => SafeGormBoundValue(arg, depth + 1))) return n;
            if (call.Canonical == "xorm.io/builder.In" && call.Args.Length > 1 && FixedQuery(call.Arg(0), 0) &&
                call.Args.Skip(1).All(arg => SafeXormInValue(arg, depth + 1))) return n;
            return -1;
        }
        if (MethodReceiver(call) != "gorm.io/gorm.DB" || call.Receiver < 0) return -1;
        if (call.Method is "Where" or "Or" or "Not")
        {
            if (call.Args.Length == 0 ||
                OrmCondition(call.Arg(0), orm, depth + 1) < 0 && !FixedQuery(call.Arg(0), 0) ||
                call.Args.Skip(1).Any(arg => !SafeGormBoundValue(arg, depth + 1))) return -1;
        }
        else if (call.Method is not ("WithContext" or "Debug" or "Table" or "Select" or "Joins" or "Order" or "Limit" or "Offset"))
            return -1;
        else if (call.Method is "Table" or "Select" or "Joins" or "Order" &&
            (call.Args.Length == 0 || !FixedQuery(call.Arg(0), 0) ||
                call.Args.Skip(1).Any(arg => !SafeGormBoundValue(arg, depth + 1)))) return -1;
        int receiver = Unwrap(call.Receiver);
        return Kind(receiver) == "call_expression" ? OrmCondition(receiver, orm, depth + 1) >= 0 ? n : -1 :
            n;
    }

    // xorm.io/builder's comparison maps are condition syntax, not raw SQL text.
    // Accept only source-visible keys and scalar bound values at this use.
    private int StructuredXormBuilderMap(int n, int depth)
    {
        if (depth >= 8) return -1;
        n = Unwrap(n);
        if (Kind(n) == "identifier")
        {
            if (Lookup(n) is not { Scope: > 0, Value: >= 0, Slot: 0 } binding ||
                !Stable(binding, n, future: true) || OtherUsesOfFilter(binding, n)) return -1;
            n = Unwrap(binding.Value);
        }
        if (Kind(n) != "composite_literal" || Type(n) is not ("xorm.io/builder.Eq" or "xorm.io/builder.Ne" or
            "xorm.io/builder.Gt" or "xorm.io/builder.Gte" or "xorm.io/builder.Lt" or "xorm.io/builder.Lte")) return -1;
        var entries = Children(Field(n, "body")).ToArray();
        if (entries.Length == 0) return -1;
        foreach (int entry in entries)
        {
            int pair = Kind(entry) == "literal_element" ? Children(entry).FirstOrDefault(-1) : entry;
            if (Kind(pair) != "keyed_element") return -1;
            int key = Field(pair, "key"), value = Field(pair, "value");
            if (Kind(key) == "literal_element") key = Children(key).FirstOrDefault(-1);
            if (Kind(value) == "literal_element") value = Children(value).FirstOrDefault(-1);
            if (String(key) is not { Length: > 0 } || !SafeGormBoundValue(value, depth + 1)) return -1;
        }
        return n;
    }

    private bool SafeGormBoundValue(int n, int depth)
    {
        if (depth >= 8) return false;
        n = Unwrap(n);
        if (Kind(n) is "interpreted_string_literal" or "raw_string_literal" or "int_literal" or
            "float_literal" or "true" or "false" or "nil") return true;
        if (Kind(n) == "unary_expression" && Name(n, "operator") is "!" or "+" or "-")
            return SafeGormBoundValue(Field(n, "operand"), depth + 1);
        if (Kind(n) == "binary_expression" && Name(n, "operator") is "==" or "!=" or "<" or ">" or "<=" or ">=" or "&&" or "||" or "+" or "-" or "*" or "/" or "%")
            return SafeGormBoundValue(Field(n, "left"), depth + 1) && SafeGormBoundValue(Field(n, "right"), depth + 1);
        if (Kind(n) == "call_expression")
        {
            if (OrmCondition(n, "gorm", depth + 1) >= 0) return true;
            var call = Site(n);
            if (call.Canonical == "gorm.io/gorm.Expr") return false;
            if (MethodReceiver(call) == "net/http.Request" && call.Method is "FormValue" or "PostFormValue" or "PathValue") return true;
        }
        // A scalar expression is passed as a bound value, never as SQL syntax.
        return Type(n) is "string" or "bool" or "int" or "int8" or "int16" or "int32" or "int64" or
            "uint" or "uint8" or "uint16" or "uint32" or "uint64" or "float32" or "float64";
    }

    private bool SafeXormInValue(int n, int depth)
    {
        if (SafeGormBoundValue(n, depth)) return true;
        string? type = Type(n);
        return type is "[]string" or "[]bool" or "[]int" or "[]int8" or "[]int16" or "[]int32" or "[]int64" or
            "[]uint" or "[]uint8" or "[]uint16" or "[]uint32" or "[]uint64";
    }

    // A map or struct type says nothing about how its query keys were chosen.
    // Prove the literal's keys at this use, and refuse aliases that may have escaped.
    private int StructuredCondition(int n)
    {
        int expression = Unwrap(n);
        if (Kind(expression) == "identifier")
        {
            if (Lookup(expression) is not { Scope: > 0 } binding ||
                !Stable(binding, expression, future: true) || addresses.Contains(Text(expression)) ||
                OtherUsesOfFilter(binding, expression)) return -1;
            expression = Unwrap(Initializer(expression, future: true));
        }
        if (Kind(expression) != "composite_literal") return -1;
        string? type = Type(expression);
        bool map = type?.StartsWith("map[string]", StringComparison.Ordinal) == true;
        bool structure = type?.StartsWith("struct{", StringComparison.Ordinal) == true ||
            type is {} named && (localTypes.TryGetValue(named, out int declaration) && declaration >= 0 &&
                Kind(Field(declaration, "type")) == "struct_type" || projectContext?.IsStruct(this, named) == true);
        if (!map && !structure) return -1;
        var body = Children(Field(expression, "body")).ToArray();
        if (body.Length == 0) return -1;
        foreach (int entry in body)
        {
            int pair = Kind(entry) == "literal_element" ? Children(entry).FirstOrDefault(-1) : entry;
            if (Kind(pair) != "keyed_element") return -1;
            int key = Field(pair, "key");
            if (Kind(key) == "literal_element") key = Children(key).FirstOrDefault(-1);
            if (map ? String(key) is not { Length: > 0 } : Kind(key) is not ("field_identifier" or "identifier")) return -1;
            if (map && String(key)!.StartsWith('$')) return -1;
            int value = Field(pair, "value");
            if (Kind(value) == "literal_element") value = Children(value).FirstOrDefault(-1);
            if (!StructuredOrmValue(value)) return -1;
        }
        return expression;
    }

    private bool StructuredOrmValue(int n)
    {
        n = Unwrap(n);
        if (Kind(n) is "interpreted_string_literal" or "raw_string_literal" or "int_literal" or "float_literal" or
            "true" or "false" or "nil") return true;
        if (Kind(n) == "call_expression")
        {
            var call = Site(n);
            return MethodReceiver(call) == "net/http.Request" && call.Method is "FormValue" or "PostFormValue" or "PathValue";
        }
        if (Kind(n) is not ("identifier" or "selector_expression")) return false;
        return Type(n) is "string" or "bool" or "int" or "int8" or "int16" or "int32" or "int64" or
            "uint" or "uint8" or "uint16" or "uint32" or "uint64" or "float32" or "float64";
    }

    private bool OtherUsesOfFilter(Binding binding, int use)
    {
        int function = Function(use);
        if (function < 0) return true;
        foreach (int node in Subtree(function))
        {
            if (node == binding.Name || node == use || Kind(node) != "identifier" || Text(node) != Text(use)) continue;
            if (Lookup(node) == binding) return true;
        }
        return false;
    }

    private int DynamicOrmKey(int query)
    {
        int expression = Unwrap(query);
        Binding? binding = Kind(expression) == "identifier" ? Lookup(expression) : null;
        if (binding is { Value: >= 0 }) expression = Unwrap(binding.Value.Value);
        if (Kind(expression) == "composite_literal" && Type(expression)?.StartsWith("map[string]", StringComparison.Ordinal) == true)
        {
            foreach (int entry in Children(Field(expression, "body")))
            {
                int pair = Kind(entry) == "literal_element" ? Children(entry).FirstOrDefault(-1) : entry;
                if (Kind(pair) != "keyed_element") continue;
                int key = Field(pair, "key");
                if (Kind(key) == "literal_element") key = Children(key).FirstOrDefault(-1);
                if (String(key) == null) return key;
            }
        }
        if (binding is not {} local || Function(query) is not (>= 0 and var function)) return -1;
        foreach (int node in Subtree(function))
        {
            if (Kind(node) != "index_expression" || Field(node, "operand") is not (>= 0 and var operand) ||
                Lookup(operand) != local) continue;
            int key = Field(node, "index");
            if (key >= 0) return key;
        }
        return -1;
    }
}
