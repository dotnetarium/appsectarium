using AstGrep;
using System.Text;
using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private static List<JsonObject> JavaMutationMarkers(SourceFile file, SourceText source, IEnumerable<JsonObject> known)
    {
        Dictionary<int, JsonObject> Routes(string rule) => known.Where(e => Str(e["rule_id"]) == rule)
            .ToDictionary(e => (int)Num(e["location"]!["start"]!["byte_offset"])!.Value);
        var spring = Routes("java-http-entrypoint");
        var routes = spring.Keys.ToHashSet();
        var jaxRs = Routes(JavaDocument.JaxRsEntrypoint);
        var jaxRsRoutes = jaxRs.Keys.ToHashSet();
        if (routes.Count == 0 && jaxRsRoutes.Count == 0) return [];
        var document = new JavaDocument(file.Relative, new SyntaxTree(Language.Java, source.Bytes), source);
        List<JsonObject> markers = [];
        foreach (var (start, end, symbol, calls, verb, routeStart) in document.MutationHandlers(routes, jaxRsRoutes))
        {
            if (symbol.Length == 0 || Bootstrap(symbol)) continue;
            string? effect = MutationEffect(symbol + " " + string.Join(' ', calls)) ?? (verb switch
            {
                "DELETE" => "delete",
                "PUT" or "PATCH" => "update",
                "POST" when calls.Any(name => name.StartsWith("import", StringComparison.Ordinal) ||
                    name.StartsWith("upload", StringComparison.Ordinal)) => "update",
                _ => null
            });
            if (effect == null) continue;
            string excerpt = Encoding.UTF8.GetString(source.Bytes.AsSpan(start, end - start));
            var handlers = calls.Where(name => name != symbol && MutationVerbs.Any(verb => name.Contains(verb, StringComparison.OrdinalIgnoreCase)) &&
                !GenericMutation(name.ToLowerInvariant())).Order(StringComparer.Ordinal).Take(6).ToArray();
            if (MutationEvidence(file, source, known, start, end, excerpt, symbol, effect, handlers) is not {} marker) continue;
            if (Str(marker["rule_id"]) == "framework-authorization-review-marker")
            {
                var entrypoint = (verb == null ? spring : jaxRs).GetValueOrDefault(routeStart);
                if (entrypoint?["context"]?["operand_facts"] is JsonArray facts && (verb == null ||
                    Objects(facts).Any(fact => Str(fact["role"]) == JavaDocument.CommandGuardRole)))
                    marker["context"]!["operand_facts"] = facts.DeepClone();
            }
            markers.Add(marker);
        }
        return markers;
    }
}
