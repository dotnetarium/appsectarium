namespace Appsectarium;

internal sealed partial class JavaDocument
{
    internal const string RepositoryQueryRule = "java-spring-data-custom-query";
    internal const string FixedRepositoryQueryProof = "fixed_java_repository_query";
    private const string RepositoryQuery = "org.springframework.data.jpa.repository.Query";
    private const string RepositoryParam = "org.springframework.data.repository.query.Param";

    private void CollectRepositoryDeclarations()
    {
        foreach (int method in methods)
        {
            int owner = Ancestor(method, TypeDeclaration);
            if (Kind(owner) != "interface_declaration") continue;
            foreach (int annotation in Annotations(method))
            {
                if (!AnnotationIs(annotation, RepositoryQuery)) continue;
                int query = AnnotationValue(annotation, "value");
                bool native = Literal(AnnotationValue(annotation, "nativeQuery")).Value is BooleanLiteral { Value: true };
                Add(annotation, RepositoryQueryRule, "sensitive_operation", "database_query",
                    new() { ["query"] = annotation }, ["CWE-89"], ["database", "spring-data", native ? "native-query" : "jpql-query"], "high",
                    PersistenceEngine, operandFacts: RepositoryQueryFacts(method, annotation, query));
                if (RepositoryQueryText(query) is not {} text) continue;
                var placeholders = new HashSet<string>(StringComparer.Ordinal);
                ReadQuerySlots(text, placeholders);
                bool bound = Parameters(method).SelectMany(Annotations).Any(bind => AnnotationIs(bind, RepositoryParam) &&
                    Literal(AnnotationValue(bind, "value")).Value is StringLiteral name && placeholders.Contains(name.Value));
                if (bound)
                    Add(annotation, "java-spring-data-named-parameter-control", "validation", "sql_parameterization", [], ["CWE-89"],
                        ["database", "spring-data", "named-parameter"], "high", PersistenceEngine);
            }
        }
    }

    private OperandFact[]? RepositoryQueryFacts(int method, int annotation, int query)
    {
        if (!Valid(method) || !StandardRepositoryQueryOptions(annotation) ||
            RepositoryQueryText(query, forProof: true) is not {} text ||
            string.IsNullOrWhiteSpace(text) || text.IndexOfAny(['#', '$', '`']) >= 0) return null;
        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        if (!ReadQuerySlots(text, placeholders)) return null;
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (int parameter in Parameters(method))
        {
            // These Spring Data arguments can change query construction or the result projection.
            string type = FieldText(parameter, "type");
            int generic = type.IndexOf('<');
            if (Kind(parameter) != "formal_parameter" ||
                ShortName(generic >= 0 ? type[..generic].TrimEnd() : type) is "Pageable" or "Sort" or "Limit" or "ScrollPosition" or "Class") return null;
            if (Annotations(parameter).Where(bind => AnnotationIs(bind, RepositoryParam)).ToArray() is not [int bind] ||
                Named(Field(bind, "arguments")).Count() != 1 ||
                RepositoryQueryText(AnnotationValue(bind, "value"), forProof: true) is not { Length: > 0 } name ||
                !bound.Add(name)) return null;
        }
        if (!placeholders.SetEquals(bound)) return null;

        var capture = Capture(annotation);
        var facts = new List<OperandFact>
        {
            new("query", "query_structure", capture.Location, capture.Text, [FixedRepositoryQueryProof]),
            new("query", "semantic_definition", Location(query), text, [])
        };
        if (bound.Count > 0)
        {
            var parameters = Capture(Field(method, "parameters"));
            facts.Add(new("parameters", "semantic_definition", parameters.Location, parameters.Text, []));
        }
        return [.. facts];
    }

    private bool StandardRepositoryQueryOptions(int annotation)
    {
        var arguments = Named(Field(annotation, "arguments")).ToArray();
        return arguments is [int argument] && Kind(argument) != "element_value_pair" ||
            arguments.All(a => Kind(a) == "element_value_pair" && (FieldText(a, "key") switch
            {
                "value" => true,
                "nativeQuery" => Literal(Field(a, "value")).Value is BooleanLiteral,
                _ => false
            })) && arguments.Select(a => FieldText(a, "key")).Distinct(StringComparer.Ordinal).Count() == arguments.Length;
    }

    private string? RepositoryQueryText(int n, int depth = 0, bool forProof = false)
    {
        if (depth >= 8 || !Valid(n)) return null;
        n = Unwrap(n);
        if (Kind(n) == "string_literal")
        {
            if (Named(n).Any(child => Kind(child) == "string_interpolation")) return null;
            if (forProof) return PlainRepositoryString(Text(n));
            if (Literal(n).Value is StringLiteral literal) return literal.Value;
            string block = Text(n);
            // Indentation does not affect named placeholders. Leave escaped text blocks unresolved.
            return block.Length >= 6 && block.StartsWith("\"\"\"", StringComparison.Ordinal) &&
                block.EndsWith("\"\"\"", StringComparison.Ordinal) && !block.Contains('\\') ? block[3..^3] : null;
        }
        if (Kind(n) == "binary_expression" && FieldText(n, "operator") == "+")
            return RepositoryQueryText(Field(n, "left"), depth + 1, forProof) is {} left &&
                RepositoryQueryText(Field(n, "right"), depth + 1, forProof) is {} right ? left + right : null;
        if (Lookup(n) is not { IsField: true, Value: >= 0 } binding || writes.ContainsKey(binding.Name)) return null;
        int declaration = tree[tree[binding.Name].Parent].Parent;
        if (forProof && (Kind(n) != "identifier" || Ancestor(n, TypeDeclaration) != Ancestor(declaration, TypeDeclaration) ||
            Kind(declaration) != "constant_declaration" && !HasModifier(declaration, "static"))) return null;
        return Kind(declaration) == "constant_declaration" || HasModifier(declaration, "final")
            ? RepositoryQueryText(binding.Value, depth + 1, forProof) : null;
    }

    private static string? PlainRepositoryString(string literal)
    {
        if (literal.Length < 2 || literal.Contains('\\')) return null;
        if (!literal.StartsWith("\"\"\"", StringComparison.Ordinal)) return literal[1..^1];
        if (literal.Length < 6 || !literal.EndsWith("\"\"\"", StringComparison.Ordinal)) return null;

        // Java removes incidental indentation and trailing whitespace from unescaped text blocks.
        var block = literal[3..^3].Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        int start = block.IndexOf('\n');
        if (start < 0 || block.Any(c => char.IsWhiteSpace(c) && c is not (' ' or '\t' or '\f' or '\n'))) return null;
        var lines = block[(start + 1)..].Split('\n');
        int indent = LeadingWhitespace(lines[^1]);
        foreach (string line in lines)
        {
            int leading = LeadingWhitespace(line);
            if (leading < line.Length) indent = Math.Min(indent, leading);
        }
        return string.Join('\n', lines.Select(line => line[Math.Min(indent, line.Length)..].TrimEnd(' ', '\t', '\f')));

        static int LeadingWhitespace(string line)
        {
            int offset = 0;
            while (offset < line.Length && line[offset] is ' ' or '\t' or '\f') offset++;
            return offset;
        }
    }

    private static bool ReadQuerySlots(string text, HashSet<string> placeholders)
    {
        bool complete = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\'' or '"')
            {
                while (++i < text.Length)
                {
                    if (text[i] != c) continue;
                    if (i + 1 < text.Length && text[i + 1] == c) { i++; continue; }
                    break;
                }
                if (i == text.Length) return false;
            }
            else if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                while (++i < text.Length && text[i] is not ('\r' or '\n')) { }
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return false;
                if (text.AsSpan(i + 2, end - i - 2).Contains("/*", StringComparison.Ordinal)) complete = false;
                i = end + 1;
            }
            else if (c == ':' && (i == 0 || text[i - 1] != ':') && i + 1 < text.Length &&
                (char.IsAsciiLetter(text[i + 1]) || text[i + 1] == '_'))
            {
                int end = i + 2;
                while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_')) end++;
                if (end < text.Length && text[end] > 127 && !char.IsWhiteSpace(text[end])) complete = false;
                placeholders.Add(text[(i + 1)..end]);
                i = end - 1;
            }
            else if (c == '?') complete = false;
            else if (c == ':' && (i == 0 || text[i - 1] != ':') && (i + 1 == text.Length || text[i + 1] != ':')) complete = false;
        }
        return complete;
    }
}
