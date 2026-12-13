using System.Globalization;
using System.Text;

namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    internal const string InputFlowId = "csharp-bounded-input-flow";
    internal const string InputFlowEngine = "mehscan bounded-local-flow 1";
    internal const string InputFlowSource = "Appsectarium.Core/Languages/Dotnet/CsharpInputPaths.cs";
    public readonly List<DirectPath> Paths = [];
    private readonly Dictionary<int, List<DotnetEvidence>> inputParameters = [];

    private int FlowScope(int node) => tree.Ancestors(node).FirstOrDefault(i => Callable(Kind(i)) || Kind(i) == "anonymous_method_expression");
    private static bool Usable(DotnetEvidence e) => e.Context.Availability.State != "excluded" && e.Context.Reachability.State != "unreachable";
    private bool InControlFlow(int node, int scope)
    {
        foreach (int ancestor in tree.Ancestors(node).TakeWhile(i => i != scope))
        {
            string k = Kind(ancestor);
            if (k.Contains("if_") || k.Contains("for_") || k.Contains("while_") || k is "foreach_statement" or "conditional_expression" or
                "do_statement" or "switch_statement" or "switch_expression" or "try_statement" or "catch_clause") return true;
        }
        return false;
    }

    private void LinkInputParameters(int target, DotnetEvidence sink)
    {
        // The flow pass starts at the smallest syntax node covering the operand.
        while (Kind(target) != "identifier" && tree.Children(target).FirstOrDefault(c => tree[c].Start == tree[target].Start && tree[c].End == tree[target].End, -1) is int child && child >= 0) target = child;
        requestTargets.Add((target, sink));
        int scope = FlowScope(target);
        if (!inputParameters.TryGetValue(scope, out var sources)) return;
        bool conditional = InControlFlow(target, scope);
        var pathProtections = sink.Capability == "redirect" ? RedirectProtections(target) : PathProtections(target, sink);
        foreach (var input in sources)
        {
            if (sink.Capability == "file_upload" && input.Capability != "http_request_data") continue;
            if (!Usable(input) || input.Location.End.ByteOffset > tree[target].Start) continue;
            string name = input.Captures!["parameter"].Text;
            if (!Identifier(name)) continue;
            var protections = EncoderProtections(target, sink, input, name, conditional);
            if (sink.RuleId == ScriptCall && !conditional && pathProtections != null && IdentifierNodes(target).Any(n => Text(n) == name))
                protections = pathProtections;
            if (sink.Capability == "redirect" && pathProtections != null && !conditional && redirectControls.Any(c =>
                pathProtections.Contains(c.Item) && IdentifierNodes(c.Value).Any(n => Text(n) == name))) protections = pathProtections;
            List<PathStep> initial = [];
            if (input.RuleId == Forwarded)
            {
                string handler = input.Tags.Contains("minimal-api-handoff") ? "route" : "controller";
                for (int i = 0; input.Captures.TryGetValue(HandoffRole(i) + "_call", out var call); i++)
                {
                    string next = input.Captures.GetValueOrDefault(HandoffRole(i + 1) + "_parameter")?.Text ?? name;
                    initial.Add(new("alias", call.Location, null, (i == 0 ? handler : "service") + " call into " + next));
                }
                initial.Add(new("assignment", input.Location, null, "unique callee parameter " + name));
            }
            if (!conditional && protections != null && (input.RuleId != Forwarded || Effects(scope).Refs.Count == 0))
            {
                AddInputPath(input, sink, [.. initial], false, protections);
                continue;
            }
            var tracked = new Dictionary<string, (PathStep[] Steps, int Since, string? Reason)>(StringComparer.Ordinal)
                { [name] = ([.. initial], input.Location.End.ByteOffset, null) };

            (PathStep[] Steps, string? Reason)? Read(int node)
            {
                if (input.RuleId == Forwarded && ReferenceTargets(Effects(scope), scope, node) is {} references)
                {
                    var result = references.Where(Identifier).Select(ReadStorage)
                        .Where(p => p.HasValue).MinBy(p => p!.Value.Steps.Length);
                    return result is {} read ? (read.Steps, references.Count == 1 ? read.Reason : UncertainWrite) : null;
                }
                return ReadStorage(Text(node));

                (PathStep[] Steps, string? Reason)? ReadStorage(string symbol)
                {
                    if (!tracked.TryGetValue(symbol, out var value)) return null;
                    if (input.RuleId != Forwarded) return (value.Steps, null);
                    if (!CarriesParameter(scope, node, symbol, value.Since, out var reason, out _)) return null;
                    return (value.Steps, value.Reason ?? reason);
                }
            }

            for (int n = scope + 1; n < target; n++)
            {
                if (tree[n].Start < input.Location.End.ByteOffset || tree[n].End > tree[target].Start ||
                    Kind(n) is not ("variable_declarator" or "assignment_expression") || FlowScope(n) != scope ||
                    !conditional && InControlFlow(n, scope)) continue;
                bool declaration = Kind(n) == "variable_declarator";
                if (declaration && input.RuleId == Forwarded && TupleDeclaration(n) is {} tuple)
                {
                    foreach (var (part, value) in tuple) Track(n, part, value);
                    continue;
                }
                int left = tree.Field(n, declaration ? "name" : "left");
                int right = declaration ? Initializer(n) : tree.Field(n, "right");
                Track(n, left, right);
            }

            void Track(int n, int left, int right)
            {
                if (right < 0 || right == left || left < 0 || Kind(right) == "ref_expression") return;
                string local = Text(left).Trim();
                if (!Identifier(local)) return;
                right = UnwrapCopy(right);
                (PathStep[] Steps, string? Reason)? previous = null;
                if (Kind(right) is "identifier" or "member_access_expression" or "element_access_expression" or "conditional_access_expression")
                {
                    bool projection = true;
                    for (int child = right; child < tree[right].Next; child++)
                        if (Kind(child) is "invocation_expression" or "object_creation_expression" or "binary_expression" or
                            "conditional_expression" or "lambda_expression" or "assignment_expression") { projection = false; break; }
                    if (projection)
                        foreach (int id in IdentifierNodes(right).OrderBy(Text, StringComparer.Ordinal))
                            if (Read(id) is {} read && (previous == null || read.Steps.Length < previous.Value.Steps.Length)) previous = read;
                }
                if (input.RuleId == Forwarded && ReferenceTargets(Effects(scope), scope, left) != null) return;
                tracked.Remove(local);
                if (previous is {} prior && prior.Steps.Length - initial.Count < 4)
                    tracked[local] = ([.. prior.Steps, Alias(n, local)], tree[n].End, prior.Reason);
            }

            int best = -1;
            PathStep[]? path = null;
            string? uncertainty = null;
            foreach (int n in IdentifierNodes(target))
                if (Read(n) is {} followed && (path == null || followed.Steps.Length < path.Length))
                    (best, path, uncertainty) = (n, followed.Steps, followed.Reason);
            protections ??= pathProtections;
            if (path == null) continue;
            if (sink.Capability == "redirect" && RedirectPresence(target, scope) is {} presence) path = [.. path, presence];
            AddInputPath(input, sink, [.. path, Alias(best, "ASP.NET-bound parameter " + name)], conditional, protections, uncertainty);
        }
    }

    private IEnumerable<int> IdentifierNodes(int node)
    {
        for (int n = node; n < tree[node].Next; n++)
            if (Kind(n) == "identifier" && Identifier(Text(n)) &&
                !(Kind(tree[n].Parent) is "member_access_expression" or "conditional_access_expression" && tree.FieldName(n) == "name"))
                yield return n;
    }

    private PathStep Alias(int n, string symbol) => new("alias", source.Locate(tree[n].Start, tree[n].End), null, symbol);

    private void AddInputPath(DotnetEvidence input, DotnetEvidence sink, PathStep[] aliases, bool conditional = false, DotnetEvidence[]? protections = null,
        string? reason = null, string[]? cwes = null)
    {
        if (input.RuleId == Forwarded)
            reason ??= input.Tags.FirstOrDefault(tag => tag is UncertainWrite or UncertainCall);
        string state = protections != null ? "Protected" : conditional || reason != null ? "Unknown" : aliases.Length == 0 ? "Direct" : "Propagated";
        var protectionSteps = protections?.Select(e => new PathStep("protection", e.Location, e.Id)) ?? [];
        Location sourceLocation = input.RuleId == Forwarded ? input.Captures!["controller_source"].Location : input.Location;
        PathStep[] steps = [new("source", sourceLocation, input.Id), .. aliases, .. protectionSteps, new("sink", sink.Location, sink.Id)];
        var key = new StringBuilder().Append(input.Id).Append('\0').Append(sink.Id).Append('\0').Append(state);
        foreach (var step in steps)
        {
            string kind = step.Kind switch { "ineffective_protection" => "IneffectiveProtection", "alias" => "Alias", "source" => "Source", "protection" => "Protection", "assignment" => "Assignment", _ => "Sink" };
            key.Append(CultureInfo.InvariantCulture, $"\0{kind}\0{step.Location.Start.ByteOffset}\0{step.Location.End.ByteOffset}");
        }
        // Supplemental evidence must be visible to changed-line filtering without
        // changing the identity of an existing source-to-operation relationship.
        if (input.RuleId == Forwarded)
            steps = ExpandHandoffSteps(input.Captures!, steps);
        List<string> reasons = [];
        if (input.Confidence != "high") reasons.Add("source_observation_not_high_confidence");
        string? binding = input.RuleId switch
        {
            Controller or Minimal or Forwarded => "aspnet_parameter_binding_is_syntactic", Grpc => "grpc_parameter_binding_is_syntactic",
            Hub => "signalr_parameter_binding_is_syntactic", Wcf => "wcf_contract_implementation_binding_is_syntactic", _ => null
        };
        if (binding != null) reasons.Add(binding);
        if (input.RuleId == Forwarded)
            reasons.AddRange(["controller_service_parameter_summary_is_syntactic", "runtime_dispatch_unverified",
                HandoffReason(input.Captures!)]);
        if (reason != null) reasons.Add(reason);
        if (conditional) reasons.Add(protections == null ? "control_flow_context_not_modeled" : sink.Capability == "redirect" ? "redirect_validation_guard_is_syntactic" : "value_transform_protection_is_syntactic");
        Paths.Add(new(EvidenceId.Hash("path-", key.ToString()), input.Id, sink.Id, sink.Capability, cwes ?? (sink.RuleId switch { XmlSink => ["CWE-502"], ScriptInclude => ["CWE-79"], _ => sink.CweCandidates! }),
            state.ToLowerInvariant(), steps, reasons.Count > 0 ? [.. reasons] : null, new(InputFlowEngine, 4), protections?.Select(e => e.Id).ToArray()));
    }
}
