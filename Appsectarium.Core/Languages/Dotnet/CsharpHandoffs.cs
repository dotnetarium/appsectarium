namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public const string Forwarded = "csharp-controller-service-parameter-source";
    public sealed record HandoffOwner(string Name, int Arity, bool Interface, ImportScope Imports, string? PartialProject);
    public sealed record HandoffMethod(HandoffOwner Owner, string Name, SourceMatch[] Parameters, string[] Types, bool[] Optional, int File);
    public sealed record HandoffValue(int From, string? Member, SourceMatch[] Copies, string? Uncertainty);
    public sealed record HandoffCall(HandoffMethod Caller, HandoffValue Value, string? ReceiverType, string Receiver,
        string Method, string[] Names, int Argument, SourceMatch Operand, Location Call, string? SourceRule);
    public sealed record Handoff(HandoffMethod Target, int Index, HandoffCall First, HandoffCall? Second);
    public sealed class HandoffFile
    {
        public readonly Dictionary<int, HandoffOwner> Owners = [];
        public readonly List<(HandoffOwner Owner, string Base)> Bases = [];
        public readonly List<(HandoffOwner Owner, string Name, string Type, bool Data)> Members = [];
        public readonly List<HandoffMethod> Methods = [];
        public readonly List<HandoffCall> Calls = [];
    }

    public static bool MayBindController(ReadOnlySpan<byte> text) => text.IndexOf("Controller"u8) >= 0 ||
        text.IndexOf("Http"u8) >= 0 || text.IndexOf("AcceptVerbs"u8) >= 0 || text.IndexOf("MapGet"u8) >= 0 ||
        text.IndexOf("MapPost"u8) >= 0 || text.IndexOf("MapPut"u8) >= 0 || text.IndexOf("MapPatch"u8) >= 0 || text.IndexOf("MapDelete"u8) >= 0;

    public HandoffFile ReadHandoffs(int fileIndex, ImportScope project, string? projectKey)
    {
        var result = new HandoffFile();
        int fileNamespace = Children(0, "file_scoped_namespace_declaration").FirstOrDefault(-1);
        var imports = new ImportScope(Children(0, "using_directive").Select(Text), project);
        for (int n = 0; n < tree.Count; n++)
        {
            if (Kind(n) is "class_declaration" or "record_declaration" or "interface_declaration")
            {
                var parents = tree.Ancestors(n).Where(i => Kind(i) is "namespace_declaration" or "class_declaration" or "record_declaration").Reverse().ToArray();
                string name = string.Join('.', parents.Select(i => Compact(Name(i))).Append(Name(n)));
                if (fileNamespace >= 0) name = Compact(Name(fileNamespace)) + "." + name;
                var scope = parents.Length == 0 ? imports : new ImportScope(parents.SelectMany(i => Children(tree.Field(i, "body"), "using_directive")).Select(Text), imports);
                int arity = Children(n, "type_parameter_list").SelectMany(i => Children(i, "type_parameter")).Count();
                var declared = new HandoffOwner(name, arity, Kind(n) == "interface_declaration", scope, Modifier(n, "partial") ? projectKey : null);
                result.Owners.Add(n, declared);
                if (!declared.Interface)
                    foreach (int b in Bases(n))
                        if (HandoffType(b) is {} type) result.Bases.Add((declared, type));
                foreach (int p in Children(n, "parameter_list").SelectMany(list => Children(list, "parameter")))
                    result.Members.Add((declared, Name(p), ParameterType(p), Kind(n) == "record_declaration"));
            }
            else if (Kind(n) is "field_declaration" or "property_declaration" && !Modifier(n, "static") &&
                result.Owners.TryGetValue(Owner(n), out var owner))
            {
                if (Kind(n) == "field_declaration")
                {
                    int decl = Children(n, "variable_declaration").FirstOrDefault(-1);
                    foreach (int field in Children(decl, "variable_declarator"))
                        result.Members.Add((owner, Name(field), TypeName(Text(tree.Field(decl, "type"))), true));
                }
                else
                {
                    int accessors = tree.Field(n, "accessors");
                    bool auto = accessors >= 0 && !Children(accessors, "accessor_declaration").Any(a => tree.Field(a, "body") >= 0);
                    result.Members.Add((owner, Name(n), TypeName(Text(tree.Field(n, "type"))), auto));
                }
            }
        }

        var memberNames = result.Members.Select(m => (m.Owner, m.Name)).ToHashSet();
        // Only route lambdas already recognized by CollectHttp may seed a handoff.
        foreach (int method in methods.Concat(inputParameters.Keys.Where(k => Kind(k) == "lambda_expression")))
        {
            bool minimal = Kind(method) == "lambda_expression";
            if (!result.Owners.TryGetValue(Owner(method), out var declared))
            {
                if (!minimal) continue;
                declared = new("<top-level>", 0, false, imports, null);
            }
            if (!minimal && (!Identifier(Name(method)) || Modifier(method, "static") || Children(method, "type_parameter_list").Any())) continue;
            int[] parameters = [.. Parameters(method)];
            if (parameters.Length == 0 || parameters.Any(p => !Identifier(Name(p)) ||
                Children(p, "modifier").Any(m => Text(m) is "out" or "ref" or "in"))) continue;
            inputParameters.TryGetValue(method, out var sources);
            var record = new HandoffMethod(declared, minimal ? sources![0].EnclosingSymbol! : Name(method),
                parameters.Select(p => Capture(tree.Field(p, "name"))).ToArray(), parameters.Select(ParameterType).ToArray(),
                parameters.Select(p => tree.Children(p).Any(child => Kind(child) == "=")).ToArray(), fileIndex);
            if (!minimal) result.Methods.Add(record);
            if (declared.Interface || invocations.Count == 0) continue;

            Dictionary<string, List<(int Scope, int Node, string? Type)>> locals = new(StringComparer.Ordinal);
            foreach (int p in parameters)
            {
                bool boundInput = sources != null && (Binding(p) != null || !IsService(p, Terminal(ParameterType(p))));
                AddLocal(Name(p), method, p, boundInput ? null : HandoffType(tree.Field(p, "type")));
            }
            for (int n = method + 1; n < tree[method].Next; n++)
            {
                if (Skip(n)) { n = tree[n].Next - 1; continue; }
                if (Kind(n) != "variable_declarator") continue;
                int scope = tree.Ancestors(n).FirstOrDefault(a => Kind(a) is "block" or "for_statement" or "for_each_statement" or "using_statement" or "fixed_statement", method);
                string? type = HandoffType(tree.Field(tree[n].Parent, "type"));
                AddLocal(Name(n), scope, n, type == "var" ? null : type);
            }
            for (int n = method + 1; n < tree[method].Next; n++)
            {
                if (Skip(n)) { n = tree[n].Next - 1; continue; }
                if (Kind(n) != "invocation_expression") continue;
                int fn = tree.Field(n, "function");
                if (Kind(fn) != "member_access_expression" || !Identifier(Name(fn))) continue;
                int receiver = tree.Field(fn, "expression");
                bool self = Kind(receiver) == "member_access_expression" && Text(tree.Field(receiver, "expression")) == "this";
                string name = self ? Name(receiver) : Text(receiver);
                if (!Identifier(name)) continue;
                string? receiverType = null;
                if (!self && Local(name, n) is { } local)
                {
                    if (local.Type == null || tree[local.Node].End > tree[n].Start) continue;
                    receiverType = local.Type;
                }
                else if (declared.PartialProject == null && !memberNames.Contains((declared, name))) continue;
                var args = Children(tree.Field(n, "arguments"), "argument").ToArray();
                if (args.Length == 0 || args.Any(a => tree.Children(a).Any(child => Kind(child) is "ref" or "out" or "in"))) continue;
                string[]? names = null;
                for (int i = 0; i < args.Length; i++)
                {
                    int value = Named(args[i]).LastOrDefault(k => Kind(k) != "comment", -1);
                    if (Origin(value, 0) is not {} origin) continue;
                    var sourceRule = sources?.FirstOrDefault(s => s.RuleId is Controller or Minimal && Usable(s) &&
                        s.Location == record.Parameters[origin.From].Location)?.RuleId;
                    result.Calls.Add(new(record, origin, receiverType, name, Name(fn), names ??= args.Select(Name).ToArray(),
                        i, Capture(value), source.Locate(tree[n].Start, tree[n].End), sourceRule));
                }
            }

            void AddLocal(string name, int scope, int node, string? type)
            {
                if (!locals.TryGetValue(name, out var list)) locals.Add(name, list = []);
                list.Add((scope, node, type));
            }

            (int Node, string? Type)? Local(string name, int use)
            {
                if (!locals.TryGetValue(name, out var list)) return null;
                var match = list.Where(v => ContainsNode(v.Scope, use)).OrderByDescending(v => v.Scope).FirstOrDefault();
                return match.Scope == 0 ? null : (match.Node, match.Type);
            }

            HandoffValue? Origin(int use, int depth)
            {
                while (Kind(use) == "parenthesized_expression") use = Named(use).FirstOrDefault(-1);
                if (Kind(use) == "member_access_expression")
                {
                    int root = tree.Field(use, "expression");
                    if (Kind(root) != "identifier" || Origin(root, depth) is not { Member: null, Copies.Length: 0 } origin ||
                        !CarriesParameter(method, use, Compact(Text(use)), out var write)) return null;
                    return origin with { Member = Name(use), Uncertainty = origin.Uncertainty ?? write };
                }
                if (Kind(use) != "identifier") return null;
                string name = Text(use);
                if (Local(name, use) is not {} local || tree[local.Node].End > tree[use].Start ||
                    !CarriesParameter(method, use, name, out var uncertainty)) return null;
                int from = Array.IndexOf(parameters, local.Node);
                if (from >= 0) return new(from, null, [], uncertainty);
                if (depth >= 4 || Kind(local.Node) != "variable_declarator" ||
                    Origin(Initializer(local.Node), depth + 1) is not {} prior) return null;
                return prior with { Copies = [.. prior.Copies, Capture(local.Node)], Uncertainty = prior.Uncertainty ?? uncertainty };
            }
        }
        return result;

        bool Skip(int n) => Callable(Kind(n)) || Kind(n) == "anonymous_method_expression";
        int Owner(int n) => tree.Ancestors(n).FirstOrDefault(a => Kind(a) is "class_declaration" or "record_declaration" or "interface_declaration", -1);
    }

    private const string UncertainWrite = "handoff_parameter_may_have_changed";
    private const string UncertainCall = "handoff_call_condition_unresolved";
    private readonly Dictionary<int, List<(int Node, string Name)>> parameterWrites = [];

    // Only index writes for methods with a potential handoff. The final operand can use the same check.
    private bool CarriesParameter(int method, int use, string name, out string? uncertainty)
    {
        regions ??= new(source.Bytes);
        string reach = Reach(use).State, availability = regions.At(tree[use].Start, tree[use].End).State;
        uncertainty = reach == "unknown" || availability != "always" ? UncertainCall : null;
        if (reach == "unreachable" || availability == "excluded") return false;
        if (!parameterWrites.TryGetValue(method, out var writes))
        {
            parameterWrites.Add(method, writes = []);
            for (int n = method + 1; n < tree[method].Next; n++)
            {
                if (Callable(Kind(n)) || Kind(n) == "anonymous_method_expression") { n = tree[n].Next - 1; continue; }
                if (Kind(n) == "assignment_expression")
                    writes.Add((n, Compact(Text(tree.Field(n, "left")))));
                else if (Kind(n) == "argument" && tree.Children(n).Any(child => Kind(child) is "ref" or "out"))
                    writes.Add((n, Text(Named(n).LastOrDefault(-1))));
            }
        }
        foreach (var (node, written) in writes)
        {
            if (written != name || tree[node].End > tree[use].Start ||
                regions.At(tree[node].Start, tree[node].End).State == "excluded" || !regions.CanCoexist(tree[node], tree[use])) continue;
            var writeReach = Reach(node).State;
            if (writeReach == "unreachable") continue;
            int right = tree.Field(node, "right");
            if (right < 0 || writeReach == "unknown" || !regions.Covers(tree[node], tree[use]) ||
                InControlFlow(node, method) && !BranchContains(node, use) || Text(tree.Field(node, "operator")) != "=")
            {
                uncertainty = UncertainWrite;
                continue;
            }
            if (Text(right) == name) continue;
            if (!IdentifierNodes(right).Any(id => Text(id) == name)) return false;
            uncertainty = UncertainWrite;
        }
        return true;
    }

    private string? HandoffType(int n)
    {
        string type = TypeName(Text(n));
        return Identifier(Terminal(type.Split('<', 2)[0])) ? type : null;
    }

    private static PathStep[] ExpandHandoffSteps(Dictionary<string, SourceMatch> captures, PathStep[] steps)
    {
        List<PathStep> expanded = [steps[0]];
        foreach (var step in steps.Skip(1))
        {
            if (step.Location == captures["controller_call"].Location) AddCall("controller", step);
            else if (step.Location == captures.GetValueOrDefault("service_call")?.Location) AddCall("service", step);
            else expanded.Add(step);
        }
        return [.. expanded];

        void AddCall(string role, PathStep step)
        {
            if (role == "service")
            {
                var parameter = captures["service_parameter"];
                expanded.Add(new("assignment", parameter.Location, null, "intermediate parameter " + parameter.Text));
            }
            for (int i = 0; captures.TryGetValue($"{role}_copy_{i}", out var copy); i++)
                expanded.Add(new("alias", copy.Location, null, copy.Text));
            var argument = captures[role + "_argument"];
            expanded.Add(new("alias", argument.Location, null, "argument " + argument.Text));
            expanded.Add(step);
            string prefix = "additional_" + role + "_";
            foreach (var pair in captures)
                if (pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                    expanded.Add(new("alias", pair.Value.Location, null, "alternate " + role + " site " + pair.Value.Text));
        }
    }

    public void AddHandoffs(IEnumerable<Handoff> handoffs)
    {
        var parameters = methods.SelectMany(method => Parameters(method).Select(p => (Method: method, Name: tree.Field(p, "name"))))
            .Where(p => p.Name >= 0).ToLookup(p => tree[p.Name].Start);
        foreach (var group in handoffs.GroupBy(h => (h.Target, h.Index, h.First.Caller, h.First.Value.From, h.First.Value.Member,
            h.Second?.Caller, h.Second?.Value.From, h.Second?.Value.Member, Uncertainty: h.First.Value.Uncertainty ?? h.Second?.Value.Uncertainty)))
        {
            var h = group.First();
            var target = h.Target.Parameters[h.Index];
            var param = parameters[target.Location.Start.ByteOffset].FirstOrDefault(p => tree[p.Name].End == target.Location.End.ByteOffset);
            if (param.Name == 0) continue;
            var input = h.First.Caller.Parameters[h.First.Value.From];
            var key = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{file.Relative}\0{Forwarded}\0{target.Location.Start.ByteOffset}\0{input.Location.Path}\0{h.First.Call.Start.ByteOffset}\0{input.Location.Start.ByteOffset}\0{h.Second?.Call.Start.ByteOffset ?? 0}");
            var captures = new Dictionary<string, SourceMatch> { ["parameter"] = target, ["controller_source"] = input,
                ["controller_call"] = new(h.First.Method, h.First.Call), ["controller_action"] = new(h.First.Caller.Name, input.Location) };
            AddArgument(h.First, "controller");
            if (h.Second is {} forwarded)
            {
                captures.Add("service_parameter", forwarded.Caller.Parameters[forwarded.Value.From]);
                captures.Add("service_call", new(forwarded.Method, forwarded.Call));
                AddArgument(forwarded, "service");
            }
            // Keep alternate call sites on one review, including a changed second invocation.
            foreach (var other in group.Skip(1))
            {
                if (other.First.Call != h.First.Call) AddAlternate(other.First, "controller");
                if (other.Second is {} second && second.Call != h.Second?.Call) AddAlternate(second, "service");
            }
            void AddAlternate(HandoffCall call, string role)
            {
                if (!captures.TryAdd($"additional_{role}_call_{call.Call.Start.ByteOffset}", new(call.Method, call.Call))) return;
                foreach (var copy in call.Value.Copies) captures.TryAdd($"additional_{role}_copy_{copy.Location.Start.ByteOffset}", copy);
            }
            void AddArgument(HandoffCall call, string role)
            {
                captures.Add(role + "_argument", call.Operand);
                if (call.Value.Member is {} member) captures.Add(role + "_member", new(member, call.Operand.Location));
                for (int i = 0; i < call.Value.Copies.Length; i++) captures.Add($"{role}_copy_{i}", call.Value.Copies[i]);
            }
            var item = new DotnetEvidence(EvidenceId.Hash("ev-", key), Forwarded, "source", "http_request_data", target.Location, h.Target.Name,
                captures, ["CWE-20"], ["http", "request", "attacker-controlled", "aspnet-core", h.Second == null ? "controller-service-handoff" : "controller-service-repository-handoff",
                    h.Second == null ? "single-hop" : "two-hop", "unique-syntactic-target"], "medium", new("ast", "mehscan csharp-controller-service-summary 1", 1),
                new(false, Reach(param.Name), (regions ??= new(source.Bytes)).At(tree[param.Name].Start, tree[param.Name].End)),
                [EvidenceId.For(input.Location.Path, h.First.SourceRule!, input.Location.Start.ByteOffset, input.Location.End.ByteOffset)]);
            if ((h.First.Value.Uncertainty ?? h.Second?.Value.Uncertainty) is {} uncertainty)
                item = item with { Tags = [.. item.Tags, uncertainty] };
            if (h.First.SourceRule == Minimal) item = item with { Tags = [.. item.Tags, "minimal-api-handoff"] };
            Evidence.Add(item);
            if (!inputParameters.TryGetValue(param.Method, out var list)) inputParameters.Add(param.Method, list = []);
            list.Add(item);
        }
    }
}
