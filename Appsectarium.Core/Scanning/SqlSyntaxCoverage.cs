using System.Text;
using System.Text.Json.Nodes;

namespace Appsectarium;

// Lexical coverage only. A batch call says nothing about the origin or safety of its contents.
internal sealed class SqlSyntaxCoverage
{
    private int files, skipped, incomplete, named, variable, batches, executeSql, unknown;

    internal JsonObject Summary() => new()
    {
        ["files_read"] = files, ["files_skipped"] = skipped, ["incomplete_files"] = incomplete,
        ["named_calls"] = named, ["variable_calls"] = variable, ["parenthesized_batches"] = batches,
        ["sp_executesql_calls"] = executeSql, ["unclassified_exec"] = unknown
    };

    internal void Read(SourceFile file)
    {
        string text;
        try { text = Encoding.UTF8.GetString(SourceText.ReadBytes(file)); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            skipped++;
            return;
        }
        files++;
        int pos = 0;
        bool truncated = false;
        for (var token = Next(); !token.IsEmpty; token = Next())
        {
            if (!Is(token, "exec") && !Is(token, "execute")) continue;
            var target = Next();
            if (Is(target, "as") || Is(target, "on") || Is(target, "to") || Is(target, "from")) continue;
            if (target.StartsWith("@"))
            {
                int saved = pos;
                if (!Next().SequenceEqual("=")) { pos = saved; variable++; continue; }
                target = Next();
            }
            if (target.SequenceEqual("(")) { batches++; continue; }
            if (target.StartsWith("@")) { variable++; continue; }
            while (!target.IsEmpty && NameStart(target[0]))
            {
                int saved = pos;
                if (!Next().SequenceEqual(".")) { pos = saved; break; }
                target = Next();
            }
            if (target.IsEmpty || !NameStart(target[0])) unknown++;
            else if (Is(target, "sp_executesql") || Is(target, "[sp_executesql]") || Is(target, "\"sp_executesql\"")) executeSql++;
            else named++;
        }

        if (truncated) incomplete++;

        static bool Is(ReadOnlySpan<char> token, string word) => token.Equals(word, StringComparison.OrdinalIgnoreCase);
        static bool NameStart(char c) => char.IsLetter(c) || c is '_' or '#' or '[' or '"';
        ReadOnlySpan<char> Next()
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
                    if (depth != 0) { truncated = true; return default; }
                    continue;
                }
                if (c is '\'' or '"' or '[')
                {
                    char end = c == '[' ? ']' : c;
                    while (pos < text.Length)
                    {
                        if (text[pos++] != end) continue;
                        if (pos < text.Length && text[pos] == end) { pos++; continue; }
                        return text.AsSpan(start, pos - start);
                    }
                    truncated = true;
                    return default;
                }
                if (char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$')
                    while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] is '_' or '@' or '#' or '$')) pos++;
                return text.AsSpan(start, pos - start);
            }
            return default;
        }
    }
}
