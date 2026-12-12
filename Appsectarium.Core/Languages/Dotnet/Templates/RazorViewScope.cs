using System.Text;

namespace Appsectarium;

// A view inherits imports up to the nearest project. Inspect C# declarations
// only for projects where the caller encountered a relevant view expression.
internal sealed class RazorViewScope
{
    private readonly HashSet<string> projects = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguous = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Lazy<bool>> shadowed = new(StringComparer.Ordinal);

    internal RazorViewScope(IEnumerable<SourceFile> files, Func<SourceFile, bool> mayShadow)
    {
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
        foreach (var group in files.Where(f => f.Language == AstGrep.Language.Csharp).GroupBy(f => Project(f.Relative)))
            shadowed[group.Key] = new(() => group.Any(mayShadow));
    }

    internal bool IsShadowed(string path)
    {
        string project = Project(path);
        return ambiguous.Contains(project) || shadowed.GetValueOrDefault(project)?.Value == true;
    }

    internal string? UniqueProjectDirectory(string path)
    {
        string directory = Project(path);
        return projects.Contains(directory) && !ambiguous.Contains(directory) ? directory : null;
    }

    internal IEnumerable<(string Path, string? Source)> Imports(string path)
    {
        string project = Project(path);
        for (string directory = DirectoryOf(path); ; directory = DirectoryOf(directory[..^1]))
        {
            if (imports.TryGetValue(directory, out var source)) yield return (directory + "_ViewImports.cshtml", source);
            if (directory == project) yield break;
        }
    }

    private static string DirectoryOf(string path) => path[..(path.LastIndexOf('/') + 1)];

    internal string Project(string path)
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
}
