using System.Text.RegularExpressions;

namespace Appsectarium;

internal sealed partial class GoDocument
{
    private void CollectDatabase(Call call)
    {
        string? receiver = MethodReceiver(call);
        string method = call.Method;
        bool context = method.EndsWith("Context", StringComparison.Ordinal);
        string operation = context ? method[..^7] : method;
        if (receiver == "gorm.io/gorm.DB")
        {
            CollectGorm(call);
            return;
        }
        if (receiver is "xorm.io/xorm.Engine" or "xorm.io/xorm.Session")
        {
            CollectXorm(call, receiver);
            return;
        }
        if (Family(receiver, GoApi.Mongo) && receiver!.EndsWith(".Collection", StringComparison.Ordinal))
        {
            if (method is "Find" or "FindOne" or "FindOneAndUpdate" or "FindOneAndDelete" or
                "FindOneAndReplace" or "UpdateOne" or "UpdateMany" or "ReplaceOne" or
                "DeleteOne" or "DeleteMany" or "CountDocuments" or "Distinct" &&
                call.Arg(method == "Distinct" ? 2 : 1) >= 0) CollectMongoFilter(call);
            else if (method is "Aggregate" or "Watch" && call.Arg(1) >= 0) CollectMongoPipeline(call);
            else if (method == "BulkWrite" && call.Arg(1) >= 0) CollectMongoBulk(call);
            return;
        }
        if (receiver == "database/sql.Stmt" && operation is "Query" or "QueryRow" or "Exec")
        {
            CollectPrepared(call, context);
            return;
        }
        bool standard = receiver is "database/sql.DB" or "database/sql.Tx" or "database/sql.Conn";
        bool pgx = Family(receiver, GoApi.Pgx);
        bool sqlx = Family(receiver, "github.com/jmoiron/sqlx");
        if (!standard && !pgx && !sqlx)
        {
            CollectXormInterface(call, receiver);
            return;
        }
        if (operation is not ("Query" or "QueryRow" or "Exec" or "Prepare" or "NamedExec" or "NamedQuery" or "Get" or "Select" or "Queryx" or "QueryRowx" or "Preparex" or "PrepareNamed")) return;
        if (!sqlx && operation is "NamedExec" or "NamedQuery" or "Get" or "Select" or "Queryx" or "QueryRowx" or "Preparex" or "PrepareNamed") return;
        int at = pgx && operation == "Prepare" ? 2 : pgx || context ? 1 : 0;
        if (operation is "Get" or "Select") ++at;
        int query = call.Arg(at);
        if (query < 0) return;
        string rule = pgx ? "go-extended-pgx-query" : sqlx && !standard ? "go-extended-sqlx-query" : "go-database-query";
        var operands = Operands(("query", query), ("context", context || pgx ? call.Arg(0) : -1),
            ("arguments", call.Arg(at + 1)), ("database", standard ? -1 : call.Receiver), ("destination", operation is "Get" or "Select" ? call.Arg(at - 1) : -1));
        for (int i = at + 2; i < call.Args.Length; i++) operands.Add("bound_argument_" + (i - at - 1), call.Args[i]);
        Catalog(call.Node, rule, operands);
        if (operation == "Prepare" && String(query) == null)
            Synthetic(call.Node, "go-dynamic-sql-prepare", "sink", "database_query", Cwes("CWE-89"),
                ["database", "sql", "prepare", "dynamic-query", "query-role:sql-text"], Operands(("query", query)), GrpcEngine, "high");
        if (call.Arg(at + 1) >= 0 && FixedQuery(query, 0))
            Catalog(call.Node, "go-sql-parameterization", Operands(("parameter", call.Arg(at + 1)), ("query", query)));
    }

    private void CollectPrepared(Call call, bool context)
    {
        var prepare = Site(OriginValue(call.Receiver));
        if (prepare.Method is not ("Prepare" or "PrepareContext") ||
            MethodReceiver(prepare) is not ("database/sql.DB" or "database/sql.Tx" or "database/sql.Conn")) return;
        int query = prepare.Arg(prepare.Method == "PrepareContext" ? 1 : 0);
        if (query < 0 || !FixedQuery(query, 0)) return;
        int first = context ? 1 : 0;
        var operands = Operands(("query", query), ("arguments", call.Arg(first)), ("context", context ? call.Arg(0) : -1));
        for (int i = first + 1; i < call.Args.Length; i++) operands.Add("bound_argument_" + (i - first), call.Args[i]);
        Catalog(call.Node, "go-database-query", operands);
        if (call.Arg(first) >= 0)
            Catalog(call.Node, "go-sql-parameterization", Operands(("parameter", call.Arg(first)), ("query", query)));
    }

    private static int IdParameter(string query)
    {
        if (query.AsSpan().ContainsAny('\'', '"', '`')) return -1;
        var match = SqlIdSlot().Match(query);
        if (!match.Success) return -1;
        var slot = match.Groups[1];
        if (slot.Value == "?") return query.AsSpan(0, slot.Index).Count('?');
        return int.TryParse(slot.ValueSpan[1..], out int position) ? position - 1 : -1;
    }

    [GeneratedRegex(@"\bwhere\s+(?:[a-z_]\w*\.)?(?:id|[a-z_]\w*_id)\s*=\s*(\?|\$[1-9]\d*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SqlIdSlot();

    private bool FixedQuery(int n, int depth, GoProject? project = null)
    {
        n = Unwrap(n);
        if (!Valid(n) || depth >= 8) return false;
        if (Kind(n) is "interpreted_string_literal" or "raw_string_literal") return true;
        if (Kind(n) == "identifier")
        {
            int initializer = Initializer(n, future: true);
            if (initializer >= 0) return FixedQuery(initializer, depth + 1, project);
            if (Lookup(n) is {} binding) return FixedLocalSqlWrites(binding, n, depth + 1, project);
            var context = projectContext ?? project;
            return context?.ResolveConstant(this, Text(n)) is { } constant &&
                constant.Document.FixedQuery(constant.Node, depth + 1, context);
        }
        if (Kind(n) == "binary_expression" && Name(n, "operator") == "+")
            return FixedQuery(Field(n, "left"), depth + 1, project) && FixedQuery(Field(n, "right"), depth + 1, project);
        if (Kind(n) != "call_expression") return false;
        var call = Site(n);
        if (call.Canonical == "fmt.Sprintf")
            return call.Args.Length > 0 &&
                (call.Args.All(arg => Literal(arg).State == "known" || FixedQuery(arg, depth + 1, project)) ||
                 FixedNumericSqlFormat(call, depth));
        if (call.Canonical == "strings.Join" && call.Args.Length == 2 && String(call.Arg(1)) != null &&
            Kind(call.Arg(0)) == "selector_expression" &&
            Type(Field(call.Arg(0), "operand")) is {} fieldOwner &&
            (projectContext ?? project)?.FixedSqlField(this, fieldOwner, Name(call.Arg(0), "field")) == true) return true;
        if (FixedFormattingWrapper(call, depth, project) != null) return true;
        var methodContext = projectContext ?? project;
        if (call.Receiver >= 0 && call.Module == null && call.Args.Length == 0 &&
            Type(call.Receiver) is {} owner && methodContext?.IsStruct(this, owner) == true &&
            methodContext.Resolve(this, null, owner, call.Method) is { } method)
        {
            var methodBody = method.Document.Field(method.Node, "body");
            var methodReturns = method.Document.Subtree(methodBody).Where(i => method.Document.Kind(i) == "return_statement" &&
                method.Document.Function(i) == method.Node).ToArray();
            if (methodReturns.Length > 0 && methodReturns.All(r => method.Document.Children(method.Document.Children(r).FirstOrDefault(-1))
                    .ToArray() is [var value] && method.Document.FixedQuery(value, depth + 1, methodContext))) return true;
        }
        if (call.Receiver >= 0 || call.Args.Length != 0 || Lookup(call.Function) != null ||
            !Functions.TryGetValue(call.Method, out var candidates) || candidates is not [var target]) return false;
        var body = Field(target, "body");
        var returns = Subtree(body).Where(i => Kind(i) == "return_statement" && Function(i) == target).ToArray();
        return returns.Length > 0 && returns.All(r => Children(Children(r).FirstOrDefault(-1)).ToArray() is [var value] && FixedQuery(value, depth + 1, project));
    }

    // Decimal formatting of an integer can change a placeholder index or LIMIT,
    // but cannot introduce SQL tokens from a request string. Restrict the format
    // to plain %d slots so Go's bad-verb diagnostic cannot echo a string value.
    private bool FixedNumericSqlFormat(Call call, int depth)
    {
        string? format = String(call.Arg(0));
        if (format == null || call.Args.Length < 2) return false;
        int slots = 0;
        for (int i = 0; i < format.Length; i++)
        {
            if (format[i] != '%') continue;
            if (++i == format.Length) return false;
            if (format[i] == '%') continue;
            if (format[i] != 'd') return false;
            slots++;
        }
        return slots == call.Args.Length - 1 && call.Args.Skip(1).All(arg => IntegerSqlExpression(arg, depth + 1));
    }

    private bool IntegerSqlExpression(int n, int depth)
    {
        if (depth >= 8) return false;
        n = Unwrap(n);
        if (Kind(n) == "int_literal") return true;
        if (Kind(n) == "identifier" && Initializer(n, future: true) is >= 0 and var initializer)
            return IntegerSqlExpression(initializer, depth + 1);
        if (Kind(n) == "unary_expression" && Name(n, "operator") is "+" or "-")
            return IntegerSqlExpression(Field(n, "operand"), depth + 1);
        if (Kind(n) == "binary_expression" && Name(n, "operator") is "+" or "-" or "*" or "/" or "%")
            return IntegerSqlExpression(Field(n, "left"), depth + 1) && IntegerSqlExpression(Field(n, "right"), depth + 1);
        if (Kind(n) == "call_expression")
        {
            var call = Site(n);
            return call.Receiver < 0 && call.Method == "len" && Lookup(call.Function) == null &&
                !Functions.ContainsKey("len") && projectContext?.Resolve(this, null, null, "len") == null &&
                call.Args.Length == 1;
        }
        return Type(n) is "int" or "int8" or "int16" or "int32" or "int64" or
            "uint" or "uint8" or "uint16" or "uint32" or "uint64";
    }

    private bool FixedLocalSqlWrites(Binding binding, int use, int depth, GoProject? project)
    {
        if (binding.Scope == 0 || binding.Value < 0 || binding.Slot != 0 || addresses.Contains(Text(use)) ||
            depth >= 8 || Function(binding.Declaration) != Function(use) ||
            !FixedQuery(binding.Value, depth, project)) return false;
        if (!writes.TryGetValue(Text(use), out var changes)) return true;
        foreach (int write in changes)
        {
            if (write <= binding.Declaration || write >= use || Contains(write, use) || !Contains(binding.Scope, write)) continue;
            int[] left = Children(Field(write, "left")).ToArray();
            if (left.Length != 1 || Unwrap(left[0]) is not (>= 0 and var id) || Lookup(id) != binding) return false;
            if (Function(write) != Function(use) || tree.Ancestors(write).Any(a => Kind(a) == "for_statement")) return false;
            string operation = tree.Children(write).Select(Text).FirstOrDefault(t => t is "=" or "+=" or ":=") ?? "";
            if (operation is not ("=" or "+=" or ":=")) return false;
            int[] right = Children(Field(write, "right")).ToArray();
            if (right is not [var value] || !FixedQuery(value, depth + 1, project)) return false;
        }
        return true;
    }

    private void FinalizeSql()
    {
        foreach (var key in observations.Keys.ToArray())
        {
            var observation = observations[key];
            var item = observation.Item;
            if (item is not { Kind: "sink", Capability: "database_query", CweCandidates: ["CWE-89"], Captures: {} captures } ||
                !observation.Operands.TryGetValue("query", out int query) || item.Tags.Contains("query-role:structured-filter")) continue;
            var queryCapture = captures["query"];
            List<OperandFact> facts = [.. item.Context.OperandFacts ?? []];
            List<string> tags = [.. item.Tags];
            if (!tags.Contains("query-role:sql-text")) tags.Add("query-role:sql-text");
            if (FixedQuery(query, 0))
            {
                facts.Add(new("query", "query_structure", queryCapture.Location, queryCapture.Text, [FixedSqlProof]));
                foreach (var definition in FixedQueryDefinitions(query))
                    facts.Add(new("query", "semantic_definition", definition.Document.Location(definition.Node),
                        definition.Document.Text(definition.Node), ["fixed_query_producer"]));
                if (Kind(Unwrap(query)) == "call_expression" && FixedFormattingWrapper(Site(Unwrap(query)), 0, null) is { } helper)
                    facts.Add(new("query", "semantic_definition", helper.Document.Location(helper.Node),
                        helper.Document.Text(helper.Node), ["fixed_query_format_wrapper"]));
            }
            else
            {
                if (!tags.Contains("review-origin:decision-critical")) tags.Add("review-origin:decision-critical");
                tags.Add(SqlResearchTag);
                if (!captures.ContainsKey("dynamic_operand")) captures["dynamic_operand"] = queryCapture;
                int producer = OriginValue(query);
                if (producer != Unwrap(query))
                {
                    facts.Add(new("query", "semantic_definition", Location(producer), "local_query_initializer", ["query_producer_and_per_site_execution"]));
                    facts.Add(new("query", "local_operand_origin", Location(producer), Text(producer),
                        ["initializer_and_callable_contract", "producer_or_caller_control", "exact_interpretation_and_effect"]));
                }
                int function = Function(observation.Node);
                if (function >= 0) facts.Add(new("resource_operation", "query_structure", Location(function), "local_callable_context", ["query_api_and_execution"]));
                int expression = producer >= 0 ? producer : query;
                if (Kind(expression) == "binary_expression" || Site(expression).Canonical == "fmt.Sprintf")
                {
                    tags.AddRange(["dynamic-query-composition", expression == query ? "query-composition:inline-expression" : "query-composition:bounded-local-alias", "dynamic-origin:local-expression"]);
                    captures["query_composition"] = Capture(expression);
                    foreach (var definition in DynamicQueryMethods(expression))
                    {
                        string body = definition.Document.Text(definition.Node);
                        facts.Add(new("query", "semantic_definition", definition.Document.Location(definition.Node),
                            body.Length <= 1600 ? body : body[..1600], ["query_fragment_producer", "verify_all_writes_and_callers"]));
                    }
                }
                else tags.AddRange(["dynamic-query-operand", "query-operand:nonliteral", "dynamic-origin:unknown"]);
            }
            observations[key] = observation with { Item = item with { Tags = [.. tags], Context = item.Context with { OperandFacts = [.. facts] } } };
        }
    }

    private IEnumerable<GoProject.Function> DynamicQueryMethods(int expression)
    {
        if (projectContext == null) yield break;
        var seen = new HashSet<(GoDocument, int)>();
        foreach (int part in Subtree(expression))
        {
            int node = Kind(part) == "identifier" ? OriginValue(part) : part;
            if (Kind(node) != "call_expression") continue;
            var call = Site(node);
            if (call.Receiver < 0 || call.Module != null || Type(call.Receiver) is not {} owner) continue;
            if (projectContext.Resolve(this, null, owner, call.Method) is not {} definition ||
                !seen.Add((definition.Document, definition.Node))) continue;
            yield return definition;
            if (seen.Count == 3) yield break;
        }
    }

    private IEnumerable<(GoDocument Document, int Node)> FixedQueryDefinitions(int query)
    {
        int n = Unwrap(query);
        if (Kind(n) != "identifier") yield break;
        if (Lookup(n) is {} binding)
        {
            if (binding.Value < 0) yield break;
            yield return (this, binding.Value);
            if (!writes.TryGetValue(Text(n), out var changes)) yield break;
            foreach (int write in changes)
            {
                if (write <= binding.Declaration || write >= n || !Contains(binding.Scope, write)) continue;
                int left = Children(Field(write, "left")).FirstOrDefault(-1);
                if (Lookup(Unwrap(left)) == binding) yield return (this, write);
            }
            yield break;
        }
        if (projectContext?.ResolveConstant(this, Text(n)) is { } constant)
            yield return (constant.Document, constant.Node);
    }
}
