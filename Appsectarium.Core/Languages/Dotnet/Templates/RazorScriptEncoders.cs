using System.Text;

namespace Appsectarium;

// A short encoder name can come from an ancestor _ViewImports.cshtml. Keep the
// search inside the discovered project, including in a single-file diff.
internal sealed class RazorScriptEncoders
{
    private const string Encoder = "JavaScriptEncoder";
    private const string Call = Encoder + ".Default.Encode(";
    private const string Namespace = "System.Text.Encodings.Web";
    private readonly RazorViewScope scope;
    private readonly HashSet<string> unverifiedLists;

    internal RazorScriptEncoders(ScanContext context)
    {
        // Reuse the C# pass's source snapshots. A scoped scan can omit C#
        // files, so check the remaining files only if a view needs a proof.
        var known = context.RazorEncoderShadows;
        scope = new(context.Discovered, f =>
            known != null && known.TryGetValue(f.Relative, out bool value) ? value : MayShadow(f));
        unverifiedLists = context.Discovered.Where(f => f.Language == AstGrep.Language.Csharp &&
            context.RazorListCheckedFiles?.Contains(f.Relative) != true)
            .Select(f => scope.Project(f.Relative)).ToHashSet(StringComparer.Ordinal);
    }

    internal bool CheckListScope(TemplateDocument doc) =>
        !unverifiedLists.Contains(scope.Project(doc.Path)) && !RazorScriptLists.MayShadow(doc.Text) &&
        scope.Imports(doc.Path).All(i => i.Source != null && !RazorScriptLists.MayShadow(i.Source));

    private static bool MayShadow(SourceFile file)
    {
        try { return MayShadow(SourceText.ReadBytes(file, scanInput: true)); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    internal static bool MayShadow(byte[] bytes) =>
        bytes.AsSpan().IndexOf("JavaScriptEncoder"u8) >= 0 && MayShadow(Encoding.UTF8.GetString(bytes));

    // Ambiguous aliases, injected services, declarations and non-default
    // instances cannot establish the framework default's behavior.
    private static bool MayShadow(string source) =>
        source.Replace(Call, "", StringComparison.Ordinal).Contains(Encoder, StringComparison.Ordinal);

    private static bool ImportsEncoder(string source)
    {
        foreach (var segment in source.AsSpan().TrimStart('\uFEFF').EnumerateLines())
        {
            var line = segment.Trim();
            if (line.IsEmpty || line.StartsWith("@*") && line.EndsWith("*@")) continue;
            if (line.TrimEnd(';').TrimEnd().SequenceEqual("@using " + Namespace)) return true;
            if (!line.StartsWith("@") || line.Contains("@*", StringComparison.Ordinal) || line.Contains('{')) break;
        }
        return false;
    }

    internal string? Resolve(TemplateDocument doc, string expression)
    {
        if (!doc.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) ||
            !expression.StartsWith(Call, StringComparison.Ordinal) &&
            !expression.StartsWith("global::" + Namespace + "." + Call, StringComparison.Ordinal)) return null;
        // Close handles ordinary quoted arguments. Leave comments, verbatim,
        // raw and interpolated strings to review rather than guessing their end.
        if (expression.Contains("/*") || expression.Contains("//") || expression.Contains("@") ||
            expression.Contains("$") || expression.Contains("\"\"\"") ||
            RazorBindings.Close(expression, expression.IndexOf('(')) != expression.Length - 1) return null;
        if (MayShadow(doc.Text) || scope.IsShadowed(doc.Path)) return null;
        string? binding = expression.StartsWith("global::", StringComparison.Ordinal) ? "fully_qualified" :
            ImportsEncoder(doc.Text) ? doc.Path : null;
        foreach (var (path, source) in scope.Imports(doc.Path))
        {
            if (source == null || MayShadow(source)) return null;
            if (binding == null && ImportsEncoder(source)) binding = path;
        }
        return binding;
    }
}
