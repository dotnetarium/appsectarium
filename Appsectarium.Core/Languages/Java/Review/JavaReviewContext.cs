using System.Text.Json;
using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private static string? JavaAuthorizationEngine(string? role) => role switch
    {
        JavaDocument.CommandPermissionRole or JavaDocument.CommandGuardRole or JavaDocument.CommandResourceRole or
            JavaDocument.CommandBuilderRole or JavaDocument.CommandDerivationRole or JavaDocument.CommandDenialRole =>
            "mehscan java-command-authorization 1",
        JavaDocument.SpringAuthorityRole or JavaDocument.SpringMethodSecurityRole or JavaDocument.SpringSecurityConditionRole =>
            "mehscan java-spring-method-authorization 1",
        _ when JavaDocument.IsSpringResourceGuardRole(role) => "mehscan java-resource-authorization 1",
        _ => null
    };

    private static JsonObject[] SharedJavaAuthorizationExcerpts(IEnumerable<JsonElement> reviews) => reviews
        .Where(review => review.TryGetProperty("language", out var language) && language.ValueEquals("java"))
        .SelectMany(review => Array(review, "facts"))
        .Where(f => f.TryGetProperty("role", out var role) && role.ValueEquals("captured_definition_context") &&
            f.TryGetProperty("excerpt", out var excerpt) && excerpt.ValueKind == JsonValueKind.String && excerpt.GetString()!.Length > 0 &&
            f.TryGetProperty("provenance", out var provenance) && provenance.ValueKind == JsonValueKind.Object &&
            provenance.TryGetProperty("engine", out var engine) && engine.ValueKind == JsonValueKind.String &&
            engine.GetString()!.StartsWith("mehscan java-", StringComparison.Ordinal))
        .DistinctBy(f => f.GetRawText(), StringComparer.Ordinal).Select(f => JsonObject.Create(f)!).ToArray();

    private static IEnumerable<JsonObject> JavaAuthorizationExcerpts(JsonObject anchor, IEnumerable<JsonObject> facts, JsonObject? context)
    {
        if (Str(anchor["rule_id"]) != "framework-authorization-review-marker") yield break;
        var operands = Objects(anchor["context"]?["operand_facts"]).Where(f => Str(f["kind"]) == "semantic_definition" &&
            JavaAuthorizationEngine(Str(f["role"])) != null).ToArray();
        foreach (var excerpt in facts)
        {
            if (Str(excerpt["role"]) != "captured_definition_context" || Str(excerpt["provenance"]?["engine"]) is not {} engine) continue;
            var location = excerpt["location"];
            if (operands.Any(f => JavaAuthorizationEngine(Str(f["role"])) == engine && Str(f["value"]) == Str(excerpt["symbol"]) &&
                ExcerptContains(location, f["location"]) && !AlreadyInContext(context, f["location"]))) yield return excerpt;
        }

        static bool ExcerptContains(JsonNode? window, JsonNode? operand) => Str(window?["path"]) == Str(operand?["path"]) &&
            Num(window?["start"]?["byte_offset"]) is {} start && Num(window?["end"]?["byte_offset"]) is {} end &&
            Num(operand?["start"]?["byte_offset"]) is {} first && Num(operand?["end"]?["byte_offset"]) is {} last &&
            start <= first && first < last && last <= end;

        static bool AlreadyInContext(JsonObject? window, JsonNode? operand)
        {
            var location = window?["location"];
            if (window == null || Flag(window["truncated"]) || Str(location?["path"]) != Str(operand?["path"])) return false;
            if (Num(location?["start_byte_offset"]) is {} start && Num(location?["end_byte_offset"]) is {} end)
                return Num(operand?["start"]?["byte_offset"]) >= start && Num(operand?["end"]?["byte_offset"]) <= end;
            return Num(operand?["start"]?["line"]) >= Num(location?["start_line"]) && Num(operand?["end"]?["line"]) <= Num(location?["end_line"]);
        }
    }

    private sealed partial class JobRenderer
    {
        private bool JavaPathFacts(List<JsonObject> facts, JsonObject source, JsonObject sink)
        {
            bool related = JavaRelatedFacts(facts, source) | JavaRelatedFacts(facts, sink);
            if (V(source, "rule_id") is not ("java-spring-controller-service-parameter-source" or "java-spring-controller-service-multipart-source"))
                return related;
            var call = source["captures"]?["controller_call"];
            var location = call?["location"];
            if (location == null || Str(location["path"]) is not {} path || !input.Files.ContainsKey(path)) return related;
            bool truncated = false;
            facts.Add(SourceFact("caller_context", Str(call?["text"]) ?? GroupSymbol(source), location,
                checked((int)Num(location["start"]!["line"])!.Value), checked((int)Num(location["end"]!["line"])!.Value),
                Words(source, "related_evidence").FirstOrDefault(), "mehscan java-controller-service-summary 1", ref truncated));
            return related || truncated;
        }
        private bool JavaRelatedFacts(List<JsonObject> facts, JsonObject anchor)
        {
            string rule = V(anchor, "rule_id");
            bool truncated = false;
            if (rule is "java-persisted-user-command-construction-source" or "java-jackson-object-deserialization")
                foreach (string id in Words(anchor, "related_evidence").Take(4))
                {
                    if (!input.Evidence.TryGetValue(id, out var item) || !input.Files.ContainsKey(EvidencePath(item))) continue;
                    facts.Add(SourceFact("captured_definition_context", GroupSymbol(item), item["location"]!,
                        Start(item), End(item), id, V(item["provenance"]!, "engine"), ref truncated, margin: 3));
                }
            if (rule == "java-proved-shell-helper-invocation" && anchor["captures"]?["helper_execution"]?["location"] is {} location &&
                Str(location["path"]) is {} path && input.Files.ContainsKey(path))
                facts.Add(SourceFact("helper_definition_context", GroupSymbol(anchor), location,
                    (int)Num(location["start"]!["line"])!.Value, (int)Num(location["end"]!["line"])!.Value, null,
                    "mehscan java-upload-storage-summary 1", ref truncated, margin: 3));
            if (rule == "java-spring-data-resource-access")
            {
                truncated |= JavaCaptureFact(facts, anchor, "repository_definition", "mehscan java-spring-data-resource-summary 1");
                truncated |= JavaCaptureFact(facts, anchor, "selector_definition", "mehscan java-spring-data-resource-summary 1");
            }
            if (rule == "framework-authorization-review-marker")
                foreach (var fact in Objects(anchor["context"]?["operand_facts"]))
                {
                    string? engine = JavaAuthorizationEngine(Str(fact["role"]));
                    if (engine == null) continue;
                    if (fact["location"] is not {} definition || Str(definition["path"]) is not {} definitionPath || !input.Files.ContainsKey(definitionPath)) continue;
                    facts.Add(SourceFact("captured_definition_context", V(fact, "value"), definition, Start(fact), End(fact), null, engine, ref truncated, margin: 2));
                }
            if (Tagged(anchor, JavaDocument.OperandResearchTag) && Objects(anchor["context"]?["operand_facts"]).FirstOrDefault(f =>
                V(f, "role") == "query" && V(f, "kind") == "semantic_definition") is {} producer)
                facts.Add(SourceFact("query_producer_context", GroupSymbol(anchor), producer["location"]!, Start(producer), End(producer),
                    null, "mehscan java-persistence-policy 1", ref truncated, margin: 2));
            return truncated;
        }

        private bool JavaCaptureFact(List<JsonObject> facts, JsonObject anchor, string capture, string engine)
        {
            if (anchor["captures"]?[capture] is not JsonObject item || item["location"] is not {} location ||
                Str(location["path"]) is not {} path || !input.Files.ContainsKey(path)) return false;
            bool truncated = false;
            facts.Add(SourceFact("captured_definition_context", GroupSymbol(anchor), location,
                Start(item), End(item), null, engine, ref truncated, margin: 3));
            return truncated;
        }

    }
}
