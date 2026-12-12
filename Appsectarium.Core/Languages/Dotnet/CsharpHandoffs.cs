namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public const string Forwarded = "csharp-controller-service-parameter-source";
    public sealed record HandoffOwner(string Name, int Arity, bool Interface, ImportScope Imports);
    public sealed record HandoffMethod(HandoffOwner Owner, string Name, SourceMatch[] Parameters, string[] Types, int File);
    public sealed record HandoffCall(HandoffMethod Caller, int From, string Receiver, string Method, int Arity, int To, Location Call, bool Controller, string? Uncertainty);
    public sealed record Handoff(HandoffMethod Target, int Index, HandoffCall First, HandoffCall? Second);
    public sealed class HandoffFile
    {
        public readonly Dictionary<int, HandoffOwner> Owners = [];
        public readonly List<(HandoffOwner Owner, string Base)> Bases = [];
        public readonly List<HandoffMethod> Methods = [];
        public readonly List<HandoffCall> Calls = [];
    }

    public static bool MayReferenceService(ReadOnlySpan<byte> text) => text.IndexOf("Service"u8) >= 0 || text.IndexOf("Repository"u8) >= 0 ||
        text.IndexOf("Store"u8) >= 0 || text.IndexOf("Provider"u8) >= 0 || text.IndexOf("Manager"u8) >= 0;

    public static bool MayBindController(ReadOnlySpan<byte> text) => text.IndexOf("Controller"u8) >= 0 ||
        text.IndexOf("Http"u8) >= 0 || text.IndexOf("AcceptVerbs"u8) >= 0;

    public HandoffFile ReadHandoffs(int fileIndex, ImportScope project)
    {
        var result = new HandoffFile();
        bool hasCalls = MayReferenceService(tree.Source);
        Dictionary<(int Owner, string Member), string> members = [];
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
                var declared = new HandoffOwner(name, arity, Kind(n) == "interface_declaration", scope);
                result.Owners.Add(n, declared);
                if (!declared.Interface)
                    foreach (int b in Bases(n))
                        if (HandoffType(b) is {} type) result.Bases.Add((declared, type));
            }
            else if (hasCalls && Kind(n) == "field_declaration")
            {
                int decl = Children(n, "variable_declaration").FirstOrDefault(-1);
                if (HandoffType(tree.Field(decl, "type")) is {} type)
                    foreach (int field in Children(decl, "variable_declarator")) members[(Owner(n), Name(field))] = type;
            }
        }
        if (hasCalls)
            for (int n = 0; n < tree.Count; n++)
                if (Kind(n) == "property_declaration" && HandoffType(tree.Field(n, "type")) is {} type) members[(Owner(n), Name(n))] = type;
        foreach (int method in methods)
        {
            int owner = Owner(method);
            if (!result.Owners.TryGetValue(owner, out var declared) || !Identifier(Name(method)) ||
                Modifier(method, "static") || Children(method, "type_parameter_list").Any()) continue;
            int[] parameters = [.. Parameters(method)];
            if (parameters.Length == 0 || parameters.Any(p => !Identifier(Name(p)) ||
                Children(p, "modifier").Any(m => Text(m) is "out" or "ref" or "in"))) continue;
            var record = new HandoffMethod(declared, Name(method), parameters.Select(p => Capture(tree.Field(p, "name"))).ToArray(),
                parameters.Select(ParameterType).ToArray(), fileIndex);
            result.Methods.Add(record);
            if (!hasCalls || declared.Interface) continue;
            Dictionary<string, List<(int Scope, int End, string? Type)>> locals = new(StringComparer.Ordinal);
            foreach (int p in parameters) AddLocal(Name(p), method, 0, HandoffType(tree.Field(p, "type")));
            for (int n = method + 1; n < tree[method].Next; n++)
            {
                if (Skip(n)) { n = tree[n].Next - 1; continue; }
                if (Kind(n) != "variable_declarator") continue;
                int scope = tree.Ancestors(n).FirstOrDefault(a => Kind(a) is "block" or "for_statement" or "for_each_statement" or "using_statement" or "fixed_statement", method);
                string? type = HandoffType(tree.Field(tree[n].Parent, "type"));
                AddLocal(Name(n), scope, tree[n].End, type == "var" ? null : type);
            }
            for (int n = method + 1; n < tree[method].Next; n++)
            {
                if (Skip(n)) { n = tree[n].Next - 1; continue; }
                if (Kind(n) != "invocation_expression") continue;
                int fn = tree.Field(n, "function");
                if (Kind(fn) != "member_access_expression" || !Identifier(Name(fn))) continue;
                string name = Text(tree.Field(fn, "expression")).Trim();
                if (!Identifier(name)) continue;
                string? receiver = members.GetValueOrDefault((owner, name));
                if (locals.TryGetValue(name, out var scoped))
                {
                    var candidate = scoped.Where(v => ContainsNode(v.Scope, n)).OrderBy(v => tree[v.Scope].End - tree[v.Scope].Start).ThenByDescending(v => v.End).FirstOrDefault();
                    if (candidate.Scope != 0) receiver = candidate.End <= tree[n].Start ? candidate.Type : null;
                }
                if (receiver == null || !ServiceType(Terminal(receiver.Split('<', 2)[0]))) continue;
                var args = Named(tree.Field(n, "arguments")).ToArray();
                if (args.Any(a => { string raw = Text(a).Trim(); return raw.Contains(':') || raw.StartsWith("ref ", StringComparison.Ordinal) ||
                    raw.StartsWith("out ", StringComparison.Ordinal) || raw.StartsWith("in ", StringComparison.Ordinal); })) continue;
                for (int i = 0; i < args.Length; i++)
                {
                    int value = Kind(args[i]) == "argument" ? Named(args[i]).LastOrDefault(args[i]) : args[i];
                    int from = Array.FindIndex(record.Parameters, p => p.Text == Text(value).Trim());
                    if (from < 0) continue;
                    if (!CarriesParameter(method, value, record.Parameters[from].Text, out string? uncertainty)) continue;
                    bool bound = inputParameters.TryGetValue(method, out var sources) && sources.Any(s => s.RuleId == Controller && Usable(s) && s.Location == record.Parameters[from].Location);
                    result.Calls.Add(new(record, from, receiver, Name(fn), args.Length, i, source.Locate(tree[n].Start, tree[n].End), bound, uncertainty));
                }
            }
            void AddLocal(string name, int scope, int end, string? type)
            {
                if (!locals.TryGetValue(name, out var list)) locals.Add(name, list = []);
                list.Add((scope, end, type));
            }
        }
        return result;

        bool Skip(int n) => Kind(n) is "lambda_expression" or "local_function_statement" or "anonymous_method_expression" or "method_declaration";
        int Owner(int n) => tree.Ancestors(n).FirstOrDefault(a => Kind(a) is "class_declaration" or "record_declaration" or "interface_declaration", -1);
        static bool ServiceType(string s) => s.EndsWith("Service", StringComparison.Ordinal) || s.EndsWith("Repository", StringComparison.Ordinal) ||
            s.EndsWith("Store", StringComparison.Ordinal) || s.EndsWith("Provider", StringComparison.Ordinal) || s.EndsWith("Manager", StringComparison.Ordinal);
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
                    writes.Add((n, Text(tree.Field(n, "left"))));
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

    public static ILookup<int, Handoff> ResolveHandoffs(IEnumerable<HandoffFile> catalogs)
    {
        var files = catalogs.ToArray();
        var calls = files.SelectMany(f => f.Calls).ToArray();
        List<Handoff> found = [];
        if (!calls.Any(c => c.Controller)) return found.ToLookup(h => h.Target.File);
        var owners = files.SelectMany(f => f.Owners.Values).ToLookup(t => Terminal(t.Name), StringComparer.Ordinal);
        var methods = files.SelectMany(f => f.Methods).ToLookup(m => (m.Owner, m.Name, m.Parameters.Length));
        var implementations = files.SelectMany(f => f.Bases).Select(b => (b.Owner, Contract: Bind(b.Base, b.Owner)))
            .Where(b => b.Contract != null).ToLookup(b => b.Contract, b => b.Owner);
        var forwards = calls.ToLookup(c => (c.Caller, c.From));
        foreach (var controller in calls.Where(c => c.Controller))
        {
            if (Resolve(controller) is not {} service) continue;
            found.Add(new(service, controller.To, controller, null));
            foreach (var next in forwards[(service, controller.To)])
            {
                if (Resolve(next) is not {} target || service == target) continue;
                found.Add(new(target, next.To, controller, next));
            }
        }
        return found.OrderBy(h => h.Target.Parameters[h.Index].Location.Start.ByteOffset)
            .ThenBy(h => h.First.Call.Path, StringComparer.Ordinal).ThenBy(h => h.First.Call.Start.ByteOffset)
            .DistinctBy(h => (h.Target.Parameters[h.Index].Location, h.First.Call, h.First.Caller.Parameters[h.First.From].Location)).ToLookup(h => h.Target.File);

        HandoffMethod? Resolve(HandoffCall c)
        {
            if (Bind(c.Receiver, c.Caller.Owner) is not {} receiver) return null;
            var input = TypeIdentity(c.Caller.Types[c.From], c.Caller.Owner);
            if (input == null) return null;
            var signatures = methods[(receiver.Owner, c.Method, c.Arity)]
                .Where(m => TypeIdentity(m.Types[c.To], m.Owner) == input).Take(2).ToArray();
            if (signatures.Length != 1) return null;
            var signature = signatures[0];
            if (!receiver.Owner.Interface) return signature;

            // The call binds to the contract. A different overload on the concrete type is irrelevant.
            var targets = implementations[receiver].Take(2).ToArray();
            if (targets.Length != 1) return null;
            var candidates = methods[(targets[0], c.Method, c.Arity)]
                .Where(m => m.Types.Select((t, i) => TypeIdentity(t, m.Owner) is {} actual &&
                    actual == TypeIdentity(signature.Types[i], signature.Owner)).All(match => match)).Take(2).ToArray();
            return candidates.Length == 1 ? candidates[0] : null;
        }

        string? TypeIdentity(string type, HandoffOwner scope)
        {
            if (type is "string" or "System.String") return "string";
            if (!owners.Contains(Terminal(type.Split('<', 2)[0]))) return type;
            return Bind(type, scope) is {} resolved ? resolved.Owner.Name + resolved.Arguments : null;
        }

        (HandoffOwner Owner, string Arguments)? Bind(string type, HandoffOwner scope)
        {
            int open = type.IndexOf('<');
            string name = open < 0 ? type : type[..open];
            string arguments = "";
            int arity = 0;
            if (open >= 0)
            {
                // Only compare simple closed arguments. Do not guess nested generic substitutions.
                if (!type.EndsWith('>') || type.AsSpan(open + 1).Contains('<')) return null;
                var args = type[(open + 1)..^1].Split(',').Select(a => TypeIdentity(a, scope)).ToArray();
                if (args.Any(string.IsNullOrEmpty)) return null;
                arguments = "<" + string.Join(',', args) + ">";
                arity = args.Length;
            }
            var matches = owners[Terminal(name)].Where(t => t.Arity == arity).ToArray();
            if (matches.Length == 0) return null;
            string prefix = scope.Name;
            while (prefix.LastIndexOf('.') is int dot && dot >= 0)
            {
                prefix = prefix[..dot];
                var local = matches.Where(t => t.Name == prefix + "." + name).ToArray();
                if (local.Length > 0) return local.Length == 1 ? (local[0], arguments) : null;
            }
            var visible = matches.Where(t => scope.Imports.Resolve(name, t.Name, false) != null).Take(2).ToArray();
            return visible.Length == 1 ? (visible[0], arguments) : null;
        }
    }

    public void AddHandoffs(IEnumerable<Handoff> handoffs)
    {
        var parameters = methods.SelectMany(method => Parameters(method).Select(p => (Method: method, Name: tree.Field(p, "name"))))
            .Where(p => p.Name >= 0).ToLookup(p => tree[p.Name].Start);
        foreach (var h in handoffs)
        {
            var target = h.Target.Parameters[h.Index];
            var param = parameters[target.Location.Start.ByteOffset].FirstOrDefault(p => tree[p.Name].End == target.Location.End.ByteOffset);
            if (param.Name == 0) continue;
            var input = h.First.Caller.Parameters[h.First.From];
            var key = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{file.Relative}\0{Forwarded}\0{target.Location.Start.ByteOffset}\0{input.Location.Path}\0{h.First.Call.Start.ByteOffset}\0{input.Location.Start.ByteOffset}\0{h.Second?.Call.Start.ByteOffset ?? 0}");
            var captures = new Dictionary<string, SourceMatch> { ["parameter"] = target, ["controller_source"] = input,
                ["controller_call"] = new(h.First.Method, h.First.Call), ["controller_action"] = new(h.First.Caller.Name, input.Location) };
            if (h.Second is {} forwarded) captures.Add("service_call", new(forwarded.Method, forwarded.Call));
            var item = new DotnetEvidence(EvidenceId.Hash("ev-", key), Forwarded, "source", "http_request_data", target.Location, h.Target.Name,
                captures, ["CWE-20"], ["http", "request", "attacker-controlled", "aspnet-core", h.Second == null ? "controller-service-handoff" : "controller-service-repository-handoff",
                    h.Second == null ? "single-hop" : "two-hop", "unique-syntactic-target"], "medium", new("ast", "mehscan csharp-controller-service-summary 1", 1),
                new(false, Reach(param.Name), (regions ??= new(source.Bytes)).At(tree[param.Name].Start, tree[param.Name].End)),
                [EvidenceId.For(input.Location.Path, Controller, input.Location.Start.ByteOffset, input.Location.End.ByteOffset)]);
            if ((h.First.Uncertainty ?? h.Second?.Uncertainty) is {} uncertainty)
                item = item with { Tags = [.. item.Tags, uncertainty] };
            Evidence.Add(item);
            if (!inputParameters.TryGetValue(param.Method, out var list)) inputParameters.Add(param.Method, list = []);
            list.Add(item);
        }
    }
}
