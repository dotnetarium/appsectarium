namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    internal const string MatchedSqlNames = "dapper_placeholder_names_match";
    internal const string FixedSqlChoices = "fixed_identifier_choices";

    // Check a deliberately small binding shape. The driver and deployment remain outside this proof.
    private bool DapperNamesMatch(int sql, int values)
    {
        if (Kind(sql) != "string_literal" || Kind(values) != "anonymous_object_creation_expression" ||
            tree[values].HasError || tree[sql].HasError || tree[sql].End - tree[sql].Start > 8192 ||
            tree[values].End - tree[values].Start > 2048) return false;
        string literal = Text(sql);
        if (literal.Length < 3 || literal.Contains('\\') || literal.Contains("{=", StringComparison.Ordinal)) return false;
        var tokens = new SqlTokens(literal.AsSpan(1, literal.Length - 2));
        var markers = new HashSet<string>(StringComparer.Ordinal);
        for (var token = tokens.Next(); !token.IsEmpty; token = tokens.Next())
        {
            if (token is ['?'] or [':'] || token.StartsWith("$")) return false;
            if (!token.StartsWith("@")) continue;
            string name = token[1..].ToString();
            if (!Identifier(name)) return false;
            markers.Add(name);
        }
        if (tokens.Incomplete || markers.Count == 0) return false;
        // Only simple anonymous object initializers, with no nested expressions or conversions.
        string members = Text(values);
        int start = members.IndexOf('{'), end = members.LastIndexOf('}');
        if (start < 0 || end <= start) return false;
        foreach (string member in members[(start + 1)..end].Split(','))
        {
            var parts = member.Split('=');
            if (parts.Length > 2 || !Identifier(parts[^1].Trim()) || !markers.Remove(parts[0].Trim())) return false;
        }
        return markers.Count == 0;
    }

    // A closed set of names establishes a structural constraint, not permission to use a particular choice.
    private int SqlIdentifierChoices(int expression, int depth = 0)
    {
        int n = SqlExpression(expression);
        if (n < 0 || depth >= 8 || tree[n].HasError || tree[n].Next - n > 256) return -1;
        switch (Kind(n))
        {
            case "identifier" or "member_access_expression":
                return SqlIdentifierChoices(SqlValueInitializer(n), depth + 1);
            case "interpolated_string_expression":
                int hole = SingleOrDefaultWhenOne(Children(n, "interpolation"), _ => true);
                if (hole < 0) return -1;
                int part = SingleOrDefaultWhenOne(Named(hole), c => Kind(c) is not ("interpolation_brace" or "comment"));
                return SqlIdentifierChoices(part, depth + 1);
            case "binary_expression" when Text(tree.Field(n, "operator")) == "+":
                int left = tree.Field(n, "left"), right = tree.Field(n, "right");
                if (SqlStringLiteral(left)) return SqlIdentifierChoices(right, depth + 1);
                if (SqlStringLiteral(right)) return SqlIdentifierChoices(left, depth + 1);
                return -1;
            case "conditional_expression":
                return Choice(tree.Field(n, "consequence")) && Choice(tree.Field(n, "alternative")) ? n : -1;
            case "switch_expression":
                int count = 0;
                foreach (int arm in Children(n, "switch_expression_arm"))
                {
                    int result = Named(arm).LastOrDefault(c => Kind(c) != "comment", -1);
                    if (Kind(result) == "throw_expression") continue;
                    if (!Choice(result)) return -1;
                    count++;
                }
                return count > 0 ? n : -1;
            default: return -1;
        }

        bool Choice(int value) => Kind(value) == "string_literal" && Text(value) is { Length: > 2 and <= 258 } text &&
            text[1..^1].Split('.').All(Identifier);
    }
}
