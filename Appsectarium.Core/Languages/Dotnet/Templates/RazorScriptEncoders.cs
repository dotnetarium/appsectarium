using System.Text;

namespace Appsectarium;

// A short encoder name can come from an ancestor _ViewImports.cshtml. Keep the
// search inside the discovered project, including in a single-file diff.
internal sealed class RazorScriptEncoders
{
    private const string Encoder = "JavaScriptEncoder";
    private const string Call = Encoder + ".Default.Encode(";
    private const string Namespace = "System.Text.Encodings.Web";
    private readonly HashSet<string> projects = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguous = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Lazy<bool>> shadowed = new(StringComparer.Ordinal);

    internal RazorScriptEncoders(ScanContext context)
    {
        var files = context.Discovered;
        foreach (var file in files)
        {
            if (file.Relative.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                string directory = DirectoryOf(file.Relative);
                if (!projects.Add(directory)) ambiguous.Add(directory);
            }
            else if (Path.GetFileName(file.Relative) == "_ViewImports.cshtml")
                imports[DirectoryOf(file.Relative)] = Read(file);
        }
        // Reuse the C# pass's source snapshots. A scoped scan can omit C#
        // files, so check the remaining files only if a view needs a proof.
        var known = context.RazorEncoderShadows;
        foreach (var group in files.Where(f => f.Language == AstGrep.Language.Csharp).GroupBy(f => Project(f.Relative)))
            shadowed[group.Key] = new(() => group.Any(f =>
                known != null && known.TryGetValue(f.Relative, out bool value) ? value : MayShadow(f)));
    }

    private static string DirectoryOf(string path) => path[..(path.LastIndexOf('/') + 1)];

    private string Project(string path)
    {
        string directory = DirectoryOf(path);
        while (directory.Length > 0 && !projects.Contains(directory))
            directory = DirectoryOf(directory[..^1]);
        return directory;
    }

    private static string? Read(SourceFile file)
    {
        try { return Encoding.UTF8.GetString(SourceText.ReadBytes(file, scanInput: true)); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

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
        string project = Project(doc.Path);
        if (ambiguous.Contains(project) || MayShadow(doc.Text) || shadowed.GetValueOrDefault(project)?.Value == true) return null;
        string? binding = expression.StartsWith("global::", StringComparison.Ordinal) ? "fully_qualified" :
            ImportsEncoder(doc.Text) ? doc.Path : null;
        for (string directory = DirectoryOf(doc.Path); ; directory = DirectoryOf(directory[..^1]))
        {
            if (imports.TryGetValue(directory, out var source))
            {
                if (source == null || MayShadow(source)) return null;
                if (binding == null && ImportsEncoder(source)) binding = directory + "_ViewImports.cshtml";
            }
            if (directory == project) return binding;
        }
    }
}
