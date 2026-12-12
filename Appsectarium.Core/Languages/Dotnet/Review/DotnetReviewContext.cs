using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private sealed partial class JobRenderer
    {
        private bool DotnetPathFacts(List<JsonObject> facts, JsonObject source, JsonObject sink, JsonNode candidateSink, JsonObject[] steps)
        {
            string sinkRule = V(sink, "rule_id");
            bool auxiliary = false;
            if (sinkRule == "csharp-request-controlled-role-assignment") auxiliary |= csharpNames.Value.PrivilegeAssignment(facts, candidateSink);
            auxiliary |= csharpNames.Value.Enrich(facts, [source, sink], steps);
            if (sinkRule == "csharp-request-controlled-role-assignment")
                facts.RemoveAll(f => V(f, "role") == "reference_use_context" || V(f, "role") == "helper_definition_context" && V(f, "symbol") != CaptureText(source, "type"));
            return auxiliary;
        }

        private ObservationFacts DotnetObservationFacts(List<JsonObject> facts, JsonObject anchor, JsonObject[] items)
        {
            string path = EvidencePath(anchor);
            if (input.InjectedCalls.TryGetValue(V(anchor, "id"), out var call))
                facts.Add(NeighborhoodFact(InjectedCallRole, V(call, "value"), Copy(call["location"])!, "", "textual",
                    "Razor @inject declaration and literal call options; verify implementation and overload per site"));
            bool truncated = input.Files[path].Language == AstGrep.Language.Csharp && csharpNames.Value.Enrich(facts, items, null);
            if (Tagged(anchor, CsharpDocument.SqlOperandResearchTag) && Objects(anchor["context"]?["operand_facts"]).FirstOrDefault(f =>
                V(f, "role") == "query" && V(f, "kind") == "semantic_definition") is {} producer)
                facts.Add(SourceFact("query_producer_context", GroupSymbol(anchor), producer["location"]!, Start(producer), End(producer),
                    null, "mehscan csharp-query-summary 1", ref truncated, margin: 2));
            if (Razor.PositionFor(V(anchor, "rule_id")) is {} position &&
                (position == RazorPosition.Text || RazorFact(anchor, "local_operand_origin") != null) &&
                CaptureText(anchor, "html") is {} expression && RazorStoredModel.HasProperty(expression))
                truncated |= storedModel.Value.AddFacts(anchor, sources[path], facts);
            return new(truncated, false);
        }
    }
}
