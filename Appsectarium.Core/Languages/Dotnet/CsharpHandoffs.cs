namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public const string Forwarded = "csharp-controller-service-parameter-source";
    public sealed record HandoffOwner(string Name, string[] TypeParameters, bool Interface, ImportScope Imports, string? Project, bool Partial)
    {
        public int Arity => TypeParameters.Length;
        public string? PartialProject => Partial ? Project : null;
    }
    public sealed record HandoffMethod(HandoffOwner Owner, string Name, SourceMatch[] Parameters, string[] Types, bool[] Optional, int File, string? ExplicitInterface, bool Generic);
    public sealed record HandoffValue(int From, string? Member, SourceMatch[] Copies, string? Uncertainty);
    public sealed record HandoffCall(HandoffMethod Caller, HandoffValue Value, string? ReceiverType, string Receiver,
        string Method, string[] Names, string?[] Types, int Argument, SourceMatch Operand, Location Call, string? SourceRule, bool Injected);
    public sealed record HandoffStep(HandoffMethod Target, int Index, HandoffCall[] Sites, bool Registered)
    {
        public HandoffCall Primary => Sites[0];
    }
    public sealed record Handoff(HandoffStep[] Steps)
    {
        public HandoffMethod Target => Steps[^1].Target;
        public int Index => Steps[^1].Index;
        public HandoffCall First => Steps[0].Primary;
    }
    public sealed record Registration(string Project, HandoffOwner Scope, string Contract, string? Implementation);
    public sealed class HandoffFile
    {
        public readonly List<Registration> Registrations = [];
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
        var injected = new HashSet<(HandoffOwner, string)>();
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        for (int n = 0; n < tree.Count; n++)
        {
            if (Kind(n) is "class_declaration" or "record_declaration" or "interface_declaration")
            {
                var parents = tree.Ancestors(n).Where(i => Kind(i) is "namespace_declaration" or "class_declaration" or "record_declaration").Reverse().ToArray();
                string name = string.Join('.', parents.Select(i => Compact(Name(i))).Append(Name(n)));
                if (fileNamespace >= 0) name = Compact(Name(fileNamespace)) + "." + name;
                var scope = parents.Length == 0 ? imports : new ImportScope(parents.SelectMany(i => Children(tree.Field(i, "body"), "using_directive")).Select(Text), imports);
                var typeParameters = Children(n, "type_parameter_list").SelectMany(i => Children(i, "type_parameter")).Select(Name).ToArray();
                var declared = new HandoffOwner(name, typeParameters, Kind(n) == "interface_declaration", scope, projectKey, Modifier(n, "partial"));
                result.Owners.Add(n, declared);
                if (!declared.Interface)
                    foreach (int b in Bases(n))
                        if (HandoffType(b) is {} type) result.Bases.Add((declared, type));
                foreach (int p in Children(n, "parameter_list").SelectMany(list => Children(list, "parameter")))
                {
                    result.Members.Add((declared, Name(p), ParameterType(p), Kind(n) == "record_declaration"));
                    if (Kind(n) == "class_declaration" && !declared.Partial && !Attributes(p).Contains("FromKeyedServices"))
                        injected.Add((declared, Name(p)));
                }
            }
            else if (Kind(n) == "assignment_expression")
            {
                int left = tree.Field(n, "left");
                if (Kind(left) == "identifier") assigned.Add(Text(left));
                else if (Kind(left) == "member_access_expression") assigned.Add(Name(left));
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

        if (projectKey != null) ReadRegistrations(result, projectKey, imports, assigned);
        var memberNames = result.Members.Select(m => (m.Owner, m.Name)).ToHashSet();
        // Only route lambdas already recognized by CollectHttp may seed a handoff.
        foreach (int method in methods.Concat(inputParameters.Keys.Where(k => Kind(k) == "lambda_expression")))
        {
            bool minimal = Kind(method) == "lambda_expression";
            if (!result.Owners.TryGetValue(Owner(method), out var declared))
            {
                if (!minimal) continue;
                declared = new("<top-level>", [], false, imports, projectKey, false);
            }
            if (!minimal && (!Identifier(Name(method)) || Modifier(method, "static"))) continue;
            int[] parameters = [.. Parameters(method)];
            if (parameters.Length == 0 || parameters.Any(p => !Identifier(Name(p)) ||
                Children(p, "modifier").Any(m => Text(m) is "out" or "ref" or "in"))) continue;
            inputParameters.TryGetValue(method, out var sources);
            int specifier = Children(method, "explicit_interface_specifier").FirstOrDefault(-1);
            var record = new HandoffMethod(declared, minimal ? sources![0].EnclosingSymbol! : Name(method),
                parameters.Select(p => Capture(tree.Field(p, "name"))).ToArray(), parameters.Select(ParameterType).ToArray(),
                parameters.Select(p => tree.Children(p).Any(child => Kind(child) == "=")).ToArray(), fileIndex,
                specifier < 0 ? null : Compact(Text(specifier)).TrimEnd('.'), Children(method, "type_parameter_list").Any());
            if (!minimal) result.Methods.Add(record);
            if (declared.Interface || record.Generic || invocations.Count == 0) continue;

            Dictionary<string, List<(int Scope, int Node, string? Type)>> locals = new(StringComparer.Ordinal);
            foreach (int p in parameters)
            {
                bool boundInput = sources != null && (Binding(p) != null || !IsService(p, Terminal(ParameterType(p))));
                AddLocal(Name(p), method, p, boundInput ? null : HandoffType(tree.Field(p, "type")));
            }
            for (int n = method + 1; n < tree[method].Next; n++)
            {
                if (Skip(n)) { n = tree[n].Next - 1; continue; }
                if (Kind(n) == "foreach_statement")
                {
                    AddLocal(Text(tree.Field(n, "left")), tree.Field(n, "body"), n, null);
                    continue;
                }
                if (Kind(n) is not ("variable_declarator" or "declaration_pattern")) continue;
                int scope = tree.Ancestors(n).FirstOrDefault(a => Kind(a) is "block" or "for_statement" or "foreach_statement" or "using_statement" or "fixed_statement", method);
                string? type = Kind(n) == "declaration_pattern" ? null : HandoffType(tree.Field(tree[n].Parent, "type"));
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
                bool injection = !self && injected.Contains((declared, name));
                if (!self && Local(name, n) is { } local)
                {
                    if (local.Type == null || tree[local.Node].End > tree[n].Start) continue;
                    receiverType = local.Type;
                    injection = Kind(local.Node) == "parameter" && Attributes(local.Node).Contains("FromServices");
                }
                else if (declared.PartialProject == null && !memberNames.Contains((declared, name))) continue;
                var args = Children(tree.Field(n, "arguments"), "argument").ToArray();
                if (args.Length == 0 || args.Any(a => tree.Children(a).Any(child => Kind(child) is "ref" or "out" or "in"))) continue;
                string[]? names = null;
                string?[]? types = null;
                for (int i = 0; i < args.Length; i++)
                {
                    int value = Named(args[i]).LastOrDefault(k => Kind(k) != "comment", -1);
                    if (Origin(value, 0) is not {} origin) continue;
                    var sourceRule = sources?.FirstOrDefault(s => s.RuleId is Controller or Minimal && Usable(s) &&
                        s.Location == record.Parameters[origin.From].Location)?.RuleId;
                    result.Calls.Add(new(record, origin, receiverType, name, Name(fn), names ??= args.Select(Name).ToArray(),
                        types ??= args.Select(ArgumentType).ToArray(), i, Capture(value), source.Locate(tree[n].Start, tree[n].End), sourceRule, injection && !assigned.Contains(name)));
                }
            }

            string? ArgumentType(int argument)
            {
                int value = UnwrapCopy(Named(argument).LastOrDefault(k => Kind(k) != "comment", -1));
                return Kind(value) switch
                {
                    "integer_literal" when int.TryParse(Text(value), out _) => "int",
                    "boolean_literal" => "bool",
                    "string_literal" or "verbatim_string_literal" or "raw_string_literal" => "string",
                    "identifier" when Local(Text(value), value) is {} local =>
                        Kind(local.Node) == "parameter" ? ParameterType(local.Node) : local.Type,
                    _ => null
                };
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
                use = UnwrapCopy(use);
                if (Kind(use) == "member_access_expression")
                {
                    int root = tree.Field(use, "expression");
                    if (Kind(root) != "identifier" || Origin(root, depth) is not { Member: null } origin ||
                        !CarriesParameter(method, use, Compact(Text(use)), 0, out var write, out _)) return null;
                    if (origin.Copies.Length > 0)
                    {
                        string original = record.Parameters[origin.From].Text + "." + Name(use);
                        if (!CarriesParameter(method, use, original, 0, out var changed, out _)) return null;
                        write ??= changed;
                    }
                    return origin with { Member = Name(use), Uncertainty = origin.Uncertainty ?? write };
                }
                if (Kind(use) != "identifier") return null;
                string name = Text(use);
                if (Local(name, use) is not {} local || tree[local.Node].End > tree[use].Start) return null;
                if (CarriesParameter(method, use, name, tree[local.Node].End, out var uncertainty, out int assignment))
                {
                    int from = Array.IndexOf(parameters, local.Node);
                    if (from >= 0) return new(from, null, [], uncertainty);
                    if (Kind(local.Node) != "variable_declarator") return null;
                    assignment = local.Node;
                }
                if (depth >= 4 || assignment < 0) return null;
                int value = assignment == local.Node ? Initializer(assignment) : tree.Field(assignment, "right");
                if (Origin(value, depth + 1) is not {} prior) return null;
                return prior with { Copies = [.. prior.Copies, Capture(assignment)], Uncertainty = prior.Uncertainty ?? uncertainty };
            }
        }
        return result;

        bool Skip(int n) => Callable(Kind(n)) || Kind(n) == "anonymous_method_expression";
        int Owner(int n) => tree.Ancestors(n).FirstOrDefault(a => Kind(a) is "class_declaration" or "record_declaration" or "interface_declaration", -1);
    }

    private const string UncertainWrite = "handoff_parameter_may_have_changed";
    private const string UncertainCall = "handoff_call_condition_unresolved";
    private readonly Dictionary<int, List<(int Node, string Name, int Right)>> parameterWrites = [];

    private int UnwrapCopy(int value)
    {
        while (Kind(value) == "parenthesized_expression") value = Named(value).FirstOrDefault(k => Kind(k) != "comment", -1);
        return value;
    }

    // Search backwards to the last definite definition. Writes after a copy cannot change its saved value.
    private bool CarriesParameter(int method, int use, string name, int since, out string? uncertainty, out int assignment)
    {
        assignment = -1;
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
                {
                    int left = tree.Field(n, "left"), right = tree.Field(n, "right");
                    if (Kind(left) != "tuple_expression") writes.Add((n, Compact(Text(left)), right));
                    else
                    {
                        var values = Kind(right) == "tuple_expression" ? Children(right, "argument").ToArray() : [];
                        int i = 0;
                        foreach (int part in Children(left, "argument"))
                            writes.Add((n, Compact(Text(part)), i < values.Length ? values[i++] : -1));
                    }
                }
                else if (Kind(n) == "argument" && tree.Children(n).Any(child => Kind(child) is "ref" or "out"))
                    writes.Add((n, Compact(Text(Named(n).LastOrDefault(-1))), -1));
            }
        }
        for (int i = writes.Count - 1; i >= 0; i--)
        {
            var (node, written, right) = writes[i];
            if (written != name || tree[node].Start < since || tree[node].End > tree[use].Start ||
                regions.At(tree[node].Start, tree[node].End).State == "excluded" || !regions.CanCoexist(tree[node], tree[use])) continue;
            var writeReach = Reach(node).State;
            if (writeReach == "unreachable") continue;
            if (right < 0 || writeReach == "unknown" || !regions.Covers(tree[node], tree[use]) ||
                Text(tree.Field(node, "operator")) != "=")
            {
                uncertainty = UncertainWrite;
                continue;
            }
            if (Text(right) == name) continue;
            if (InControlFlow(node, method) && !BranchContains(node, use) && !DefiniteBranch(node, use, method, name))
            {
                uncertainty = UncertainWrite;
                continue;
            }
            if (!IdentifierNodes(right).Any(id => Text(id) == name))
            {
                if (right == tree.Field(node, "right")) assignment = node;
                return false;
            }
            uncertainty = UncertainWrite;
        }
        return true;
    }

    // Only a directly executed assignment or matching constant replacements on both arms qualify.
    private bool DefiniteBranch(int node, int use, int method, string name)
    {
        int statement = tree[node].Parent;
        if (Kind(statement) != "expression_statement") return false;
        int arm = Kind(tree[statement].Parent) == "block" ? tree[statement].Parent : statement;
        int branch = tree[arm].Parent;
        if (Kind(branch) != "if_statement" || tree[branch].End > tree[use].Start ||
            InControlFlow(branch, method) && !BranchContains(branch, use)) return false;
        if (Literal(tree.Field(branch, "condition")).Value is BooleanLiteral) return true;
        int other = tree.Field(branch, arm == tree.Field(branch, "alternative") ? "consequence" : "alternative");
        if (Kind(other) == "block") other = Named(other).LastOrDefault(-1);
        if (Kind(other) != "expression_statement") return false;
        int sibling = Children(other, "assignment_expression").FirstOrDefault(-1);
        return sibling >= 0 && Text(tree.Field(sibling, "operator")) == "=" &&
            Compact(Text(tree.Field(sibling, "left"))) == name && Kind(tree.Field(sibling, "right")).EndsWith("_literal", StringComparison.Ordinal) &&
            Kind(tree.Field(node, "right")).EndsWith("_literal", StringComparison.Ordinal) && regions!.Covers(tree[sibling], tree[use]);
    }

    private string? HandoffType(int n)
    {
        string type = TypeName(Text(n));
        return Identifier(Terminal(type.Split('<', 2)[0])) ? type : null;
    }

    internal static string HandoffRole(int index) => index switch { 0 => "controller", 1 => "service", _ => $"service{index}" };
    private static readonly string[] HopNames = ["single", "two", "three", "four", "five", "six", "seven"];

    private static string HandoffReason(Dictionary<string, SourceMatch> captures)
    {
        int depth = 1;
        while (captures.ContainsKey(HandoffRole(depth) + "_call")) depth++;
        return depth == 1 ? "single_formal_parameter_hop" : HopNames[depth - 1] + "_formal_parameter_hops";
    }

    private static PathStep[] ExpandHandoffSteps(Dictionary<string, SourceMatch> captures, PathStep[] steps)
    {
        List<PathStep> expanded = [steps[0]];
        int hop = 0;
        foreach (var step in steps.Skip(1))
        {
            string role = HandoffRole(hop);
            if (step.Location != captures.GetValueOrDefault(role + "_call")?.Location)
            {
                expanded.Add(step);
                continue;
            }
            if (hop++ != 0)
            {
                var parameter = captures[role + "_parameter"];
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
        return [.. expanded];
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
            var input = h.First.Caller.Parameters[h.First.Value.From];
            int depth = h.Steps.Length;
            var key = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{file.Relative}\0{Forwarded}\0{target.Location.Start.ByteOffset}\0{input.Location.Path}\0{h.First.Call.Start.ByteOffset}\0{input.Location.Start.ByteOffset}\0{(depth > 1 ? h.Steps[1].Primary.Call.Start.ByteOffset : 0)}");
            var captures = new Dictionary<string, SourceMatch> { ["parameter"] = target, ["controller_source"] = input,
                ["controller_action"] = new(h.First.Caller.Name, input.Location) };
            string? uncertainty = null;
            for (int index = 0; index < depth; index++)
            {
                var step = h.Steps[index];
                var call = step.Primary;
                string role = HandoffRole(index);
                if (index > 1) key += FormattableString.Invariant($"\0{call.Call.Path}\0{call.Call.Start.ByteOffset}\0{call.Value.From}");
                if (index > 0) captures.Add(role + "_parameter", call.Caller.Parameters[call.Value.From]);
                captures.Add(role + "_call", new(call.Method, call.Call));
                captures.Add(role + "_argument", call.Operand);
                if (call.Value.Member is {} member) captures.Add(role + "_member", new(member, call.Operand.Location));
                for (int i = 0; i < call.Value.Copies.Length; i++) captures.Add($"{role}_copy_{i}", call.Value.Copies[i]);
                uncertainty ??= call.Value.Uncertainty;
                foreach (var other in step.Sites.Skip(1))
                {
                    string prefix = "additional_" + role + "_";
                    captures.TryAdd(prefix + "call_" + other.Call.Start.ByteOffset, new(other.Method, other.Call));
                    captures.TryAdd(prefix + "argument_" + other.Operand.Location.Start.ByteOffset, other.Operand);
                    foreach (var copy in other.Value.Copies) captures.TryAdd(prefix + "copy_" + copy.Location.Start.ByteOffset, copy);
                }
            }
            var item = new DotnetEvidence(EvidenceId.Hash("ev-", key), Forwarded, "source", "http_request_data", target.Location, h.Target.Name,
                captures, ["CWE-20"], ["http", "request", "attacker-controlled", "aspnet-core", depth switch
                {
                    1 => "controller-service-handoff",
                    2 => "controller-service-repository-handoff",
                    _ => "controller-multi-service-handoff"
                },
                    HopNames[depth - 1] + "-hop", h.Steps[0].Registered ? "explicit-service-registration" : "unique-syntactic-target"], "medium", new("ast", "mehscan csharp-controller-service-summary 1", 1),
                new(false, Reach(param.Name), (regions ??= new(source.Bytes)).At(tree[param.Name].Start, tree[param.Name].End)),
                [EvidenceId.For(input.Location.Path, h.First.SourceRule!, input.Location.Start.ByteOffset, input.Location.End.ByteOffset)]);
            if (uncertainty != null)
                item = item with { Tags = [.. item.Tags, uncertainty] };
            if (h.First.SourceRule == Minimal) item = item with { Tags = [.. item.Tags, "minimal-api-handoff"] };
            Evidence.Add(item);
            if (!inputParameters.TryGetValue(param.Method, out var list)) inputParameters.Add(param.Method, list = []);
            list.Add(item);
        }
    }
}
