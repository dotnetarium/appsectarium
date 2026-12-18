namespace Appsectarium;

internal sealed partial class GoDocument
{
    internal IEnumerable<(string Owner, string Field)> SqlJoinFields()
    {
        foreach (int node in calls)
        {
            var call = Site(node);
            int source = call.Arg(0);
            if (call.Canonical != "strings.Join" || Kind(source) != "selector_expression" ||
                Type(Field(source, "operand")) is not {} owner) continue;
            yield return (owner, Name(source, "field"));
        }
    }

    // A private string-slice field is fixed only when every same-package use is
    // a fixed append, a join, or a length check. Unknown aliases and escapes
    // deliberately make the whole field unproved.
    internal bool FixedSqlFieldAccesses(string owner, string field)
    {
        for (int n = 1; n < tree.Count; n++)
        {
            if (Kind(n) == "composite_literal" && Type(n) == owner && !FixedSqlFieldConstructor(n, field)) return false;
            if (Kind(n) != "selector_expression" || Name(n, "field") != field) continue;
            string? actual = Type(Field(n, "operand"));
            if (actual == null) return false;
            if (actual == owner && !FixedSqlFieldUse(n, owner, field)) return false;
        }
        return true;
    }

    private bool FixedSqlFieldConstructor(int literal, string field)
    {
        foreach (int entry in Children(Field(literal, "body")))
        {
            int pair = Kind(entry) == "literal_element" ? Children(entry).FirstOrDefault(-1) : entry;
            if (Kind(pair) != "keyed_element") return false;
            if (Text(Field(pair, "key")) != field) continue;
            int value = Field(pair, "value");
            if (Kind(value) == "literal_element") value = Children(value).FirstOrDefault(-1);
            if (Kind(value) != "composite_literal" || Type(value) != "[]string" ||
                Children(Field(value, "body")).Any(item => !FixedSqlFragment(item))) return false;
        }
        return true;
    }

    private bool FixedSqlFieldUse(int selector, string owner, string field)
    {
        foreach (int parent in tree.Ancestors(selector))
        {
            if (Kind(parent) == "assignment_statement" && FixedSqlFieldAppend(parent, owner, field) &&
                (Contains(Field(parent, "left"), selector) || Contains(Field(parent, "right"), selector))) return true;
            if (Kind(parent) != "call_expression") continue;
            var call = Site(parent);
            if (call.Arg(0) != selector) continue;
            if (call.Canonical == "strings.Join" && call.Args.Length == 2 && String(call.Arg(1)) != null) return true;
            if (call.Receiver < 0 && call.Method == "len" && Lookup(call.Function) == null &&
                !Functions.ContainsKey("len") && projectContext?.Resolve(this, null, null, "len") == null &&
                call.Args.Length == 1) return true;
        }
        return false;
    }

    private bool FixedSqlFieldAppend(int assignment, string owner, string field)
    {
        if (Name(assignment, "operator") != "=" ||
            Children(Field(assignment, "left")).ToArray() is not [var destination] ||
            Children(Field(assignment, "right")).ToArray() is not [var value] ||
            !SqlField(destination, owner, field) || Kind(value) != "call_expression") return false;
        var append = Site(value);
        return append.Receiver < 0 && append.Method == "append" && Lookup(append.Function) == null &&
            !Functions.ContainsKey("append") && projectContext?.Resolve(this, null, null, "append") == null &&
            append.Args.Length >= 2 && SqlField(append.Arg(0), owner, field) &&
            append.Args.Skip(1).All(FixedSqlFragment);
    }

    private bool SqlField(int n, string owner, string field) => Kind(n) == "selector_expression" &&
        Name(n, "field") == field && Type(Field(n, "operand")) == owner;

    private bool FixedSqlFragment(int n)
    {
        n = Unwrap(n);
        if (Kind(n) == "literal_element") return Children(n).ToArray() is [var value] && FixedSqlFragment(value);
        if (String(n) != null) return true;
        return Kind(n) == "call_expression" && Site(n) is { Canonical: "fmt.Sprintf" } format &&
            FixedNumericSqlFormat(format, 0);
    }
}
