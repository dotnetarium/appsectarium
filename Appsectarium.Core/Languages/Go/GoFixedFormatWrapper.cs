namespace Appsectarium;

internal sealed partial class GoDocument
{
    // A source-owned formatter can preserve fixed SQL text even when it quotes
    // every argument differently for different database dialects. Prove the
    // complete, bounded body; the helper name has no special meaning.
    private GoProject.Function? FixedFormattingWrapper(Call call, int depth, GoProject? project)
    {
        var context = projectContext ?? project;
        if (context == null || call.Args.Length < 1 || depth >= 7 ||
            call.Receiver >= 0 && call.Module == null || call.Receiver < 0 && Lookup(call.Function) != null) return null;
        var target = context.Resolve(this, call.Module, null, call.Method);
        return target is {} function && function.Document.FixedFormatterBody(function.Node) &&
            call.Args.All(arg => FixedQuery(arg, depth + 1, context)) ? function : null;
    }

    private bool FixedFormatterBody(int function)
    {
        if (!Valid(function) || Kind(function) != "function_declaration" || Text(Field(function, "result")) != "string") return false;
        int[] parameters = Children(Field(function, "parameters")).ToArray();
        if (parameters is not [var formatParameter, var argsParameter] ||
            Kind(formatParameter) != "parameter_declaration" || Kind(argsParameter) != "variadic_parameter_declaration" ||
            Text(Field(formatParameter, "type")) != "string" || Text(Field(argsParameter, "type")) != "string") return false;
        string format = Name(formatParameter, "name"), args = Name(argsParameter, "name");
        if (format.Length == 0 || args.Length == 0 || format == args) return false;
        int[] statements = Statements(Field(function, "body"));
        if (statements is not [var allocation, var loop, var returned] || Kind(allocation) != "short_var_declaration" ||
            Kind(loop) != "for_statement" || Kind(returned) != "return_statement") return false;
        int outputNode = Single(Field(allocation, "left")), makeNode = Single(Field(allocation, "right"));
        if (Kind(outputNode) != "identifier" || Kind(makeNode) != "call_expression" ||
            Text(Field(makeNode, "function")) != "make") return false;
        string output = Text(outputNode);
        if (output == format || output == args) return false;
        var makeArguments = Children(Field(makeNode, "arguments")).ToArray();
        if (makeArguments is not [var slice, var length] || Kind(slice) != "slice_type" ||
            Text(Field(slice, "element")) is not ("any" or "interface{}") ||
            Kind(length) != "call_expression" || Text(Field(length, "function")) != "len" ||
            Children(Field(length, "arguments")).ToArray() is not [var measured] ||
            Kind(measured) != "identifier" || Text(measured) != args) return false;

        int range = Children(loop).FirstOrDefault(n => Kind(n) == "range_clause", -1);
        int indexNode = Single(Field(range, "left"));
        if (Kind(range) != "range_clause" || Kind(indexNode) != "identifier" ||
            Kind(Field(range, "right")) != "identifier" || Text(Field(range, "right")) != args ||
            !tree.Children(range).Any(n => Text(n) == ":=")) return false;
        string index = Text(indexNode);
        if (index == format || index == args || index == output) return false;
        int[] loopBody = Statements(Field(loop, "body"));
        if (loopBody is not [var choice] || Kind(choice) != "if_statement" ||
            !SafeFormatterCondition(Field(choice, "condition"))) return false;
        int[] thenBody = Statements(Field(choice, "consequence")), elseBody = Statements(Field(choice, "alternative"));
        if (thenBody is not [var thenAssignment] || elseBody is not [var elseAssignment] ||
            !FormatterAssignment(thenAssignment, output, args, index) ||
            !FormatterAssignment(elseAssignment, output, args, index)) return false;

        int result = Single(Children(returned).FirstOrDefault(-1));
        if (Kind(result) != "call_expression") return false;
        int formatter = Field(result, "function");
        if (Kind(formatter) != "selector_expression" || Imported(Field(formatter, "operand")) != "fmt" ||
            Name(formatter, "field") != "Sprintf") return false;
        int[] returnArguments = Children(Field(result, "arguments")).ToArray();
        return returnArguments is [var template, var spread] && Kind(template) == "identifier" && Text(template) == format &&
            Kind(spread) == "variadic_argument" && Children(spread).ToArray() is [var values] &&
            Kind(values) == "identifier" && Text(values) == output;
    }

    private int[] Statements(int block)
    {
        int list = Children(block).FirstOrDefault(n => Kind(n) == "statement_list", -1);
        return Children(list).ToArray();
    }

    private int Single(int list) => Children(list).ToArray() is [var value] ? value : -1;

    private bool SafeFormatterCondition(int condition)
    {
        condition = Unwrap(condition);
        if (Kind(condition) is "true" or "false") return true;
        if (Kind(condition) != "selector_expression") return false;
        return Imported(Field(condition, "operand")) != null;
    }

    private bool FormatterAssignment(int assignment, string output, string args, string index)
    {
        if (Kind(assignment) != "assignment_statement" || Name(assignment, "operator") != "=") return false;
        int destination = Single(Field(assignment, "left")), value = Single(Field(assignment, "right"));
        return Kind(destination) == "index_expression" && Text(Field(destination, "operand")) == output &&
            Text(Field(destination, "index")) == index && FixedFormatterElement(value, args, index);
    }

    private bool FixedFormatterElement(int n, string args, string index)
    {
        n = Unwrap(n);
        if (Kind(n) is "interpreted_string_literal" or "raw_string_literal") return true;
        if (Kind(n) == "index_expression")
            return Text(Field(n, "operand")) == args && Text(Field(n, "index")) == index;
        return Kind(n) == "binary_expression" && Name(n, "operator") == "+" &&
            FixedFormatterElement(Field(n, "left"), args, index) && FixedFormatterElement(Field(n, "right"), args, index);
    }
}
