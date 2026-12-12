using System.Text;
using System.Text.Json.Nodes;

namespace Appsectarium;

// Count syntax, never infer parameterization or the deployed database from an execution keyword.
internal sealed class SqlSyntaxCoverage
{
    private char[] buffer = [];
    private int files, skipped, incomplete, named, variable, batches, executeSql, unknown;
    private int routines, calls, immediate, usingClauses, prepareFrom, ambiguous, unsupported, implicitCalls;
    private int tsqlFiles, postgresFiles, mysqlFiles, oracleFiles, mixedFiles, unknownFiles;

    internal JsonObject Summary() => new()
    {
        ["files_read"] = files, ["files_skipped"] = skipped, ["incomplete_files"] = incomplete,
        ["named_calls"] = named, ["variable_calls"] = variable, ["parenthesized_batches"] = batches,
        ["sp_executesql_calls"] = executeSql, ["unclassified_exec"] = unknown
    };

    internal JsonObject Dialects() => new()
    {
        ["tsql_files"] = tsqlFiles, ["postgresql_files"] = postgresFiles, ["mysql_files"] = mysqlFiles,
        ["oracle_files"] = oracleFiles, ["mixed_files"] = mixedFiles, ["undetermined_files"] = unknownFiles,
        ["routine_declarations"] = routines, ["call_statements"] = calls, ["execute_immediate"] = immediate,
        ["execute_using"] = usingClauses, ["prepare_from"] = prepareFrom, ["ambiguous_execute"] = ambiguous,
        ["unsupported_forms"] = unsupported, ["possible_implicit_calls"] = implicitCalls
    };

    [Flags]
    private enum Dialect { None = 0, Tsql = 1, Postgres = 2, MySql = 4, Oracle = 8 }

    internal void Read(SourceFile file)
    {
        byte[] bytes;
        try { bytes = SourceText.ReadBytes(file); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            skipped++;
            return;
        }
        files++;
        var dialect = Path.GetExtension(Path.GetFileNameWithoutExtension(file.Relative)).ToLowerInvariant() switch
        {
            ".tsql" or ".mssql" => Dialect.Tsql,
            ".pgsql" or ".postgresql" => Dialect.Postgres,
            ".mysql" or ".mariadb" => Dialect.MySql,
            ".plsql" or ".oracle" => Dialect.Oracle,
            _ => Dialect.None
        };
        // Reuse one decode buffer across files. UTF-8 needs at most one UTF-16 code unit per byte.
        if (buffer.Length < bytes.Length) buffer = new char[Math.Max(bytes.Length, buffer.Length * 2)];
        int length = Encoding.UTF8.GetChars(bytes, buffer);
        if (ReadStatements(buffer.AsSpan(0, length), ref dialect, body: false)) incomplete++;
        switch (dialect)
        {
            case Dialect.None: unknownFiles++; break;
            case Dialect.Tsql: tsqlFiles++; break;
            case Dialect.Postgres: postgresFiles++; break;
            case Dialect.MySql: mysqlFiles++; break;
            case Dialect.Oracle: oracleFiles++; break;
            default: mixedFiles++; break;
        }
    }

    private static bool Is(ReadOnlySpan<char> token, string word) =>
        token.Length == word.Length && token.Equals(word, StringComparison.OrdinalIgnoreCase);
    private static bool Name(ReadOnlySpan<char> t) => !t.IsEmpty && (char.IsLetter(t[0]) || t[0] is '_' or '#' or '[' or '"' or '`');

    private bool ReadStatements(ReadOnlySpan<char> text, ref Dialect dialect, bool body)
    {
        var tokens = new SqlTokens(text);
        bool routine = false, plpgsql = false, truncated = false, first = true;
        for (var token = tokens.Next(); !token.IsEmpty; token = tokens.Next())
        {
            var look = tokens;
            if (first && Name(token) && look.Next().SequenceEqual(".") && Name(look.Next()) &&
                look.Next() is [] or [';']) implicitCalls++;
            if (token.Length < 2) { first = false; continue; }
            first = Is(token, "go");
            if (Is(token, "create") || Is(token, "alter"))
            {
                look = tokens;
                var kind = look.Next();
                if (Is(token, "create") && Is(kind, "or"))
                {
                    var modifier = look.Next();
                    if (Is(modifier, "alter") || Is(modifier, "replace")) kind = look.Next();
                }
                routine = Is(kind, "proc") || Is(kind, "procedure") || Is(kind, "function");
                plpgsql = false;
                if (routine) { routines++; tokens = look; }
            }
            if (Is(token, "language") && Is(tokens.Peek(), "plpgsql")) { dialect |= Dialect.Postgres; plpgsql = true; }
            if (!body && routine && Is(token, "as") && tokens.Peek() is ['$', .., '$'])
            {
                var block = tokens.Next();
                int tag = block[1..].IndexOf('$') + 2;
                if (tag < 2 || tag * 2 > block.Length || !block.EndsWith(block[..tag], StringComparison.Ordinal))
                {
                    unsupported++;
                    routine = false;
                    continue;
                }
                dialect |= Dialect.Postgres;
                // Inspect only a routine declared as PL/pgSQL. Other dollar strings remain data.
                look = tokens;
                if (Is(look.Next(), "language") && Is(look.Next(), "plpgsql") || plpgsql)
                    truncated |= ReadStatements(block[tag..^tag], ref dialect, body: true);
                else unsupported++;
                routine = false;
                continue;
            }
            if (Is(token, "call")) { calls++; continue; }
            if (Is(token, "prepare"))
            {
                look = tokens;
                if (Name(look.Next()) && Is(look.Next(), "from")) { prepareFrom++; dialect |= Dialect.MySql; }
                else unsupported++;
                continue;
            }
            if (!Is(token, "exec") && !Is(token, "execute")) continue;
            var target = tokens.Next();
            if (Is(target, "as") || Is(target, "on") || Is(target, "to") || Is(target, "from")) continue;
            if (Is(target, "immediate")) { immediate++; continue; }
            if (Is(token, "execute") && HasUsing(tokens)) { usingClauses++; continue; }
            if (body || (dialect & ~Dialect.Tsql) != 0)
            {
                if (Is(token, "exec")) dialect |= Dialect.Tsql;
                unsupported++;
                continue;
            }
            bool explicitTsql = Is(token, "exec") || target.StartsWith("@") || dialect == Dialect.Tsql;
            if (target.StartsWith("@") && tokens.Peek().SequenceEqual("="))
            {
                tokens.Next();
                target = tokens.Next();
            }
            if (target.StartsWith("@")) variable++;
            else if (target.SequenceEqual("(")) batches++;
            else
            {
                while (Name(target) && tokens.Peek().SequenceEqual(".")) { tokens.Next(); target = tokens.Next(); }
                if (!Name(target)) { unknown++; continue; }
                if (Is(target, "sp_executesql") || Is(target, "[sp_executesql]") || Is(target, "\"sp_executesql\"")) executeSql++;
                else if (explicitTsql) named++;
                else { ambiguous++; continue; }
            }
            dialect |= Dialect.Tsql;
        }
        return truncated || tokens.Incomplete;
    }

    private static bool HasUsing(SqlTokens tokens)
    {
        for (int i = 0; i < 64; i++)
        {
            var token = tokens.Next();
            if (token.IsEmpty || token.SequenceEqual(";") || Is(token, "exec") || Is(token, "execute")) break;
            if (Is(token, "using")) return true;
        }
        return false;
    }
}

internal ref struct SqlTokens(ReadOnlySpan<char> input)
{
    private readonly ReadOnlySpan<char> text = input;
    private int pos;
    internal bool Incomplete { get; private set; }

    internal readonly ReadOnlySpan<char> Peek()
    {
        var copy = this;
        return copy.Next();
    }

    internal ReadOnlySpan<char> Next()
    {
        while (pos < text.Length)
        {
            int start = pos;
            char c = text[pos++];
            if (char.IsWhiteSpace(c) || c == '\uFEFF') continue;
            if (c == '-' && pos < text.Length && text[pos] == '-')
            {
                while (pos < text.Length && text[pos] is not ('\r' or '\n')) pos++;
                continue;
            }
            if (c == '/' && pos < text.Length && text[pos] == '*')
            {
                pos++;
                int depth = 1;
                while (depth > 0 && pos < text.Length)
                {
                    char ch = text[pos++];
                    if (pos == text.Length) break;
                    if (ch == '/' && text[pos] == '*') { pos++; depth++; }
                    else if (ch == '*' && text[pos] == '/') { pos++; depth--; }
                }
                if (depth != 0) { Incomplete = true; return default; }
                continue;
            }
            // Quoted identifiers and strings are opaque, including PostgreSQL dollar quotes.
            if (c == '$')
            {
                int endTag = pos;
                while (endTag < text.Length && (char.IsLetterOrDigit(text[endTag]) || text[endTag] == '_')) endTag++;
                if (endTag < text.Length && text[endTag] == '$' && !char.IsDigit(text[pos]))
                {
                    var tag = text[start..(endTag + 1)];
                    int end = text[(endTag + 1)..].IndexOf(tag, StringComparison.Ordinal);
                    if (end < 0) { Incomplete = true; pos = text.Length; return default; }
                    pos = endTag + 1 + end + tag.Length;
                    return text[start..pos];
                }
            }
            if (c is '\'' or '"' or '[' or '`')
            {
                char end = c == '[' ? ']' : c;
                while (pos < text.Length)
                {
                    if (text[pos++] != end) continue;
                    if (pos < text.Length && text[pos] == end) { pos++; continue; }
                    return text[start..pos];
                }
                Incomplete = true;
                return default;
            }
            if (char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$')
                while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] is '_' or '@' or '#' or '$')) pos++;
            return text[start..pos];
        }
        return default;
    }
}
