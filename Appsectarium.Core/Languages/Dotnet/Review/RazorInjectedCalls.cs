using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private const string InjectedCallRole = "razor_injected_call";

    private static JsonObject InjectedOperand(string value, JsonNode location) => new()
    {
        ["kind"] = "local_operand_origin", ["role"] = InjectedCallRole, ["value"] = value, ["location"] = Copy(location)
    };

    // A shared question about a declared service, never an encoding proof.
    // Allow one varying member read followed only by positional Boolean flags.
    [GeneratedRegex(@"^([A-Za-z_]\w*)\.([A-Za-z_]\w*)\(\s*[A-Za-z_]\w*\.[A-Za-z_]\w*\s*((?:,\s*(?:true|false)\s*)+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex InjectedCall();

    [GeneratedRegex(@"^@inject\s+([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\s+([A-Za-z_]\w*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Injection();

    [GeneratedRegex(@"\b\w+\b(?!\s*\.)", RegexOptions.CultureInvariant)]
    private static partial Regex BareRazorIdentifier();

    private static JsonObject? InjectedTextCall(string expression, string path, SourceText source, Lazy<RazorViewScope> scope)
    {
        var call = InjectedCall().Match(expression);
        if (!call.Success) return null;
        string receiver = call.Groups[1].Value;
        string[] lines = Encoding.UTF8.GetString(source.Bytes).TrimStart('\uFEFF').Split('\n');
        string? type = null;
        int declaration = 0;
        bool preamble = true;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            preamble &= line.StartsWith("@inject ", StringComparison.Ordinal) || line.StartsWith("@model ", StringComparison.Ordinal) ||
                line.StartsWith("@using ", StringComparison.Ordinal);
            if (!line.Contains(receiver, StringComparison.Ordinal)) continue;
            if (preamble && Injection().Match(line) is { Success: true } injection && injection.Groups[2].Value == receiver)
            {
                if (type != null) return null;
                type = injection.Groups[1].Value;
                declaration = i + 1;
            }
            else if (BareRazorIdentifier().Matches(line).Any(m => m.Value == receiver)) return null;
        }
        if (type == null || scope.Value.Imports(path).Any(i => i.Source == null ||
            i.Source.Contains(receiver, StringComparison.Ordinal) && BareRazorIdentifier().Matches(i.Source).Any(m => m.Value == receiver)))
            return null;
        // An unqualified type can refer to a different namespace next door.
        string boundary = type.Contains('.') && scope.Value.UniqueProjectDirectory(path) is {} project
            ? "project=" + (project.Length == 0 ? "." : project) : "view=" + path;
        string flags = string.Concat(call.Groups[3].Value.Where(c => !char.IsWhiteSpace(c)));
        string value = $"{boundary} | {type}.{call.Groups[2].Value}(*{flags}) | html-text";
        var site = source.Slice(declaration, declaration, out bool truncated);
        return truncated ? null : InjectedOperand(value, JsonSerializer.SerializeToNode(site.Location, OutputContext.Default.Location)!);
    }
}
