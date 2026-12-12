using AstGrep;

namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    private const string CommandText = "csharp-sql-command-text", DapperQuery = "csharp-dapper-database-query",
        DatabaseQuery = "csharp-database-query", SqlBinding = "csharp-sql-parameterization", StoredProcedure = "query-role:stored-procedure-name";
    public static readonly string[] DatabaseRuleIds = [CommandText, DapperQuery, DatabaseQuery, SqlBinding];
    private static readonly Lazy<PatternSet<RulePattern>> DatabasePatterns = new(() => RuleCatalog.CompileCsharp(CsharpPatternPass.Database));

    private enum SqlMode { Text, Procedure, Unknown }

    private SqlMode ReadSqlMode(int value)
    {
        value = SqlExpression(value);
        if (Kind(value) != "member_access_expression" || tree[value].HasError) return SqlMode.Unknown;
        string type = TypeName(Text(tree.Field(value, "expression")));
        if (type == "CommandType")
        {
            if (declaredTypes.Contains(type) || ReceiverDeclarations(type).Any() || Literal(value).Value is EnumLiteral ||
                usings.Any(u => u.StartsWith("usingCommandType=", StringComparison.Ordinal) ||
                    u.StartsWith("globalusingCommandType=", StringComparison.Ordinal))) return SqlMode.Unknown;
        }
        else if (!TypeIs(type, "System.Data.CommandType")) return SqlMode.Unknown;
        return Name(value) switch
        {
            "StoredProcedure" => SqlMode.Procedure,
            "Text" => SqlMode.Text,
            _ => SqlMode.Unknown
        };
    }

    private SqlMode AdoMode(int site, int creation, string? receiver)
    {
        int scope = FlowScope(site);
        if (receiver != null && DatabaseIndex().Events.TryGetValue((scope, receiver), out var events) &&
            events.Any(n => n < site && Kind(n) == "assignment_expression")) return SqlMode.Unknown;
        int target = tree.Field(tree.Field(site, "left"), "expression");
        int local = creation < 0 && Kind(target) == "identifier" ? SqlLocalDeclaration(target) : -1;
        int initializer = tree.Field(local < 0 ? creation : Initializer(local), "initializer");
        int mode = -1;
        foreach (int assignment in Children(initializer, "assignment_expression"))
        {
            if (Text(tree.Field(assignment, "left")) != "CommandType") continue;
            if (mode >= 0) return SqlMode.Unknown;
            mode = assignment;
        }
        if (mode >= 0 && local >= 0 && !Adjacent(FindAncestor(local, "local_declaration_statement"), tree[site].Parent))
            return SqlMode.Unknown;
        if (creation >= 0 && Kind(tree[creation].Parent) == "variable_declarator")
            receiver = Name(tree[creation].Parent);
        if (receiver != null && commandModes.TryGetValue((scope, receiver), out var writes))
        {
            // Only an adjacent write in the same block binds to this command. A later use
            // of the same receiver must not change the role of an earlier statement.
            if (mode >= 0 || writes.Count != 1) return SqlMode.Unknown;
            int write = writes[0], statement = tree[write].Parent;
            int assigned = tree.Field(tree.Field(write, "left"), "expression");
            if (Compact(Text(assigned)) != (creation >= 0 ? receiver : Compact(Text(target)))) return SqlMode.Unknown;
            int current = creation >= 0 ? FindAncestor(creation, "local_declaration_statement") : tree[site].Parent;
            if (Kind(statement) != "expression_statement" || !Adjacent(current, statement)) return SqlMode.Unknown;
            mode = write;
        }
        return mode < 0 ? SqlMode.Text : ReadSqlMode(tree.Field(mode, "right"));

        bool Adjacent(int a, int b)
        {
            if (a < 0 || b < 0 || tree[a].Parent != tree[b].Parent || Kind(tree[a].Parent) != "block") return false;
            int next = tree[Math.Min(a, b)].Next;
            while (next < Math.Max(a, b) && Kind(next) == "comment") next = tree[next].Next;
            return next == Math.Max(a, b);
        }
    }

    private readonly Dictionary<(int Scope, string Receiver), List<int>> commandModes = [];

    public void CollectDatabase()
    {
        if (tree.Source.IndexOf("CommandType"u8) >= 0)
            for (int n = 0; n < tree.Count; n++)
            {
                if (Kind(n) != "assignment_expression") continue;
                int left = tree.Field(n, "left");
                if (Name(left) != "CommandType" || CommandReceiver(left) is not {} receiver) continue;
                var key = (FlowScope(n), receiver);
                if (!commandModes.TryGetValue(key, out var writes)) commandModes.Add(key, writes = []);
                writes.Add(n);
            }
        if (tree.Source.IndexOf("Command"u8) >= 0 || tree.Source.IndexOf("Sql"u8) >= 0 || tree.Source.IndexOf("AddWithValue"u8) >= 0 || tree.Source.IndexOf("DataAdapter"u8) >= 0)
        {
            foreach (var hit in Scanner.Matches(tree, source, DatabasePatterns.Value, true, null))
            {
                var rule = hit.Rule.Definition;
                if (rule.Id == DatabaseQuery && hit.Matcher.CaptureFirstNode(hit.Rule.Captures["query"]) is int query)
                    AddSqlQuery(hit.Node, query, rule.Id, [.. rule.Tags],
                        mode: Kind(hit.Node) == "object_creation_expression" ? AdoMode(hit.Node, hit.Node, null) : SqlMode.Text);
                else if (rule.Id == SqlBinding && hit.Matcher.CaptureFirstNode(hit.Rule.Captures["parameter"]) is int key &&
                    hit.Matcher.CaptureFirstNode(hit.Rule.Captures["value"]) is int value)
                {
                    var item = AddObservation(hit.Node, key, rule.Id, rule.Kind, rule.Capability, "parameter", rule.Cwe, rule.Tags,
                        "ast-grep 0.45.1", rule.Confidence);
                    item.Captures!.Add("value", Capture(value));
                    item.Context.Literals!.Add("value", Literal(value));
                }
            }
        }
        if (tree.Source.IndexOf("CommandText"u8) >= 0) CollectCommandText();
        if (!Imports("Dapper")) return;
        foreach (int call in invocations)
        {
            int fn = tree.Field(call, "function");
            if (Kind(fn) != "member_access_expression") continue;
            string method = Name(fn).Split('<', 2)[0].Trim();
            if (method is not ("Query" or "QueryAsync" or "QueryFirst" or "QueryFirstAsync" or "QueryFirstOrDefault" or "QueryFirstOrDefaultAsync"
                or "QuerySingle" or "QuerySingleAsync" or "QuerySingleOrDefault" or "QuerySingleOrDefaultAsync" or "Execute" or "ExecuteAsync"
                or "ExecuteScalar" or "ExecuteScalarAsync" or "ExecuteReader" or "ExecuteReaderAsync" or "QueryMultiple" or "QueryMultipleAsync")) continue;
            string receiver = Text(tree.Field(fn, "expression")).Trim();
            if (!Identifier(receiver) || !DatabaseConnection(call, receiver)) continue;
            var args = Children(tree.Field(call, "arguments"), "argument").ToArray();
            int arg = args.FirstOrDefault(n => Name(n) is "sql" or "command", args.FirstOrDefault(-1));
            if (Name(arg) is not ("" or "sql" or "command")) continue;
            int query = SqlExpression(arg);
            if (query < 0) continue;
            Dictionary<string, SourceMatch> captures = [];
            List<OperandFact> facts = [];
            int text = DapperCommand(call, method, arg, query, captures, facts, out var mode);
            AddSqlQuery(call, query, DapperQuery, ["database", "sql", "dapper", "typed-receiver"],
                captures: captures, facts: [.. facts], sqlText: text, mode: mode);
        }
    }

    private void CollectCommandText()
    {
        for (int n = 0; n < tree.Count; n++)
        {
            if (Kind(n) != "assignment_expression" || Text(tree.Field(n, "operator")) is not ("=" or "+=")) continue;
            int left = tree.Field(n, "left"), query = tree.Field(n, "right");
            if (query < 0 || Name(left) != "CommandText" && Text(left) != "CommandText") continue;
            string? name = CommandReceiver(left);
            string kind;
            int creation = -1;
            if (name != null)
            {
                if (DatabaseReceiver(n, name, true)) kind = "typed-receiver";
                else if (ExecutedFactory(n, name)) kind = "factory-created-receiver";
                else continue;
            }
            else
            {
                if (Text(left).Trim() != "CommandText") continue;
                creation = tree.Ancestors(n).FirstOrDefault(i => Kind(i) is "object_creation_expression" or "implicit_object_creation_expression", -1);
                if (creation < 0) continue;
                name = Text(tree.Field(creation, "type")).Trim();
                if (!DbType(name, true))
                {
                    int decl = FindAncestor(creation, "variable_declarator");
                    name = Text(tree.Field(FindAncestor(decl, "variable_declaration"), "type")).Trim();
                    if (!DbType(name, true)) continue;
                }
                kind = "typed-object-initializer";
            }
            List<string> tags = ["database", "sql", "ado-net", "command-text", kind];
            if (Text(tree.Field(n, "operator")) == "+=") tags.Add("command-text-append");
            Dictionary<string, SourceMatch> captures = new() { ["command"] = Capture(left) with { Text = name } };
            List<OperandFact> facts = [];
            if (creation >= 0)
            {
                facts.Add(OriginFact("command", creation, "command_initializer"));
                if (tree[creation].End - tree[creation].Start <= 2048) captures["command_origin"] = Capture(creation);
            }
            else if (Text(left).Trim() == name + ".CommandText") DbLocalOrigin(n, query, name, "command", captures, facts);
            else facts.Add(BoundaryFact("command", left, "field_or_nonlocal_receiver"));
            AddSqlQuery(n, query, CommandText, tags, captures: captures, facts: [.. facts],
                mode: AdoMode(n, creation, creation < 0 ? name : null));
        }

        bool ExecutedFactory(int site, string receiver)
        {
            if (!PriorDatabaseDeclarations(site, receiver).Any(n =>
            {
                int init = Initializer(n);
                if (init < 0) return false;
                if (Compact(Text(init)).Contains(".Database.GetDbConnection().CreateCommand(", StringComparison.Ordinal)) return true;
                for (int c = init; c < tree[init].Next; c++)
                {
                    if (Kind(c) != "invocation_expression") continue;
                    int fn = tree.Field(c, "function");
                    string obj = Text(tree.Field(fn, "expression")).Trim();
                    return Name(fn) == "CreateCommand" && Identifier(obj) && DatabaseConnection(n, obj);
                }
                return false;
            })) return false;
            int scope = FlowScope(site);
            foreach (int call in invocations)
            {
                if (tree[call].Start <= tree[site].End || call >= tree[scope].Next) continue;
                int fn = tree.Field(call, "function");
                if (Text(tree.Field(fn, "expression")).Trim() == receiver && Name(fn) is "ExecuteReader" or "ExecuteReaderAsync" or "ExecuteNonQuery" or
                    "ExecuteNonQueryAsync" or "ExecuteScalar" or "ExecuteScalarAsync" or "ExecuteXmlReader" or "ExecuteXmlReaderAsync") return true;
            }
            return false;
        }
    }

    private string? CommandReceiver(int left)
    {
        if (Kind(left) != "member_access_expression") return null;
        int obj = tree.Field(left, "expression");
        string text = Text(obj).Trim();
        if (Identifier(text)) return text;
        return Kind(obj) == "member_access_expression" && Text(tree.Field(obj, "expression")).Trim() == "this" && Identifier(Name(obj)) ? Name(obj) : null;
    }
}
