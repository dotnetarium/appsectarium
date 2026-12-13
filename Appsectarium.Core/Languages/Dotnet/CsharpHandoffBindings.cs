namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public static ILookup<int, Handoff> ResolveHandoffs(IEnumerable<HandoffFile> catalogs, int maxHops, ScanProfile? profile)
    {
        var files = catalogs.ToArray();
        var calls = files.SelectMany(f => f.Calls).ToArray();
        List<Handoff> found = [];
        if (!calls.Any(c => c.SourceRule != null)) return found.ToLookup(h => h.Target.File);
        // Index partial declarations together but resolve each signature with its own file's imports.
        var declarations = files.SelectMany(f => f.Owners.Values).ToArray();
        var partials = declarations.Where(t => t.PartialProject != null)
            .GroupBy(t => (t.Name, t.Arity, t.Interface, t.PartialProject)).ToDictionary(g => g.Key, g => g.First());
        HandoffOwner Key(HandoffOwner t) => t.PartialProject == null ? t : partials[(t.Name, t.Arity, t.Interface, t.PartialProject)];
        var owners = declarations.Where(t => ReferenceEquals(t, Key(t))).ToLookup(t => Terminal(t.Name), StringComparer.Ordinal);
        var members = files.SelectMany(f => f.Members).ToLookup(m => (Key(m.Owner), m.Name));
        var methods = files.SelectMany(f => f.Methods).ToLookup(m => (Key(m.Owner), m.Name));
        var implementations = files.SelectMany(f => f.Bases).Select(b => (Owner: Key(b.Owner), Contract: Bind(b.Base, b.Owner)))
            .Where(b => b.Contract != null).Distinct().ToLookup(b => b.Contract, b => b.Owner);
        var registrations = files.SelectMany(f => f.Registrations).ToLookup(r => r.Scope.Project);
        var builders = files.SelectMany(f => f.Builders).ToLookup(b => b.Project);
        var builtProviders = files.SelectMany(f => f.BuiltProviders).ToLookup(b => b.Project);
        var forwards = calls.ToLookup(c => (c.Caller, c.Value.From));
        var cache = new Dictionary<(HandoffMethod, int), HandoffStep[]>();
        foreach (var root in calls.Where(c => c.SourceRule != null).GroupBy(c => (c.Caller, c.Value.From)))
            Visit(Edges(root), []);

        // Collapse equivalent call sites before expanding the next layer.
        HandoffStep[] Edges(IEnumerable<HandoffCall> sites) => sites.Select(c => (Call: c, Destination: Resolve(c)))
            .Where(x => x.Destination.HasValue)
            .GroupBy(x => (Target: x.Destination!.Value, x.Call.Value.Member, x.Call.Value.Uncertainty))
            .Select(g => new HandoffStep(g.Key.Target.Method, g.Key.Target.Slot, g.Select(x => x.Call).ToArray(), g.Key.Target.Registration)).ToArray();

        void Visit(HandoffStep[] edges, HandoffStep[] prefix)
        {
            foreach (var edge in edges)
            {
                if (edge.Target == edge.Primary.Caller || prefix.Any(step => step.Primary.Caller == edge.Target))
                {
                    if (profile != null) foreach (var site in edge.Sites) profile.HandoffStop(site, "cycle");
                    continue;
                }
                HandoffStep[] path = [.. prefix, edge];
                found.Add(new(path));
                if (path.Length >= maxHops && profile == null) continue;
                var key = (edge.Target, edge.Index);
                if (!cache.TryGetValue(key, out var next)) cache.Add(key, next = Edges(forwards[key]));
                if (path.Length >= maxHops)
                {
                    foreach (var step in next)
                        foreach (var site in step.Sites) profile!.HandoffStop(site, "hop_limit");
                }
                else Visit(next, path);
            }
        }
        return found.OrderBy(h => h.Target.Parameters[h.Index].Location.Start.ByteOffset)
            .ThenBy(h => h.First.Call.Path, StringComparer.Ordinal).ThenBy(h => h.First.Call.Start.ByteOffset)
            .ToLookup(h => h.Target.File);

        (HandoffOwner Scope, string Type)? Member(HandoffOwner owner, string name, bool data)
        {
            var matches = members[(Key(owner), name)].Take(2).ToArray();
            if (matches.Length != 1 || data && !matches[0].Data) return null;
            return (matches[0].Owner, matches[0].Type);
        }

        (HandoffMethod Method, int Slot, SourceMatch? Registration)? Resolve(HandoffCall c)
        {
            (HandoffMethod, int, SourceMatch?)? Stop(string reason)
            {
                profile?.HandoffStop(c, reason);
                return null;
            }

            var scope = c.Caller.Owner;
            string? type = c.ReceiverType;
            if (type == null)
            {
                if (Member(scope, c.Receiver, false) is not {} member) return Stop("unresolved_member");
                (scope, type) = member;
            }
            if (Bind(type, scope) is not {} receiver) return Stop("unresolved_receiver");
            string input = c.Caller.Types[c.Value.From];
            scope = c.Caller.Owner;
            if (c.Value.Member is {} projection)
                foreach (string segment in projection.Split('.'))
                {
                    if (Bind(input, scope) is not {} model || Member(model.Owner, segment, true) is not {} property) return Stop("unresolved_projection");
                    (scope, input) = property;
                }
            if (TypeIdentity(input, scope) is not {} identity) return Stop("unresolved_argument");
            var overloads = methods[(receiver.Owner, c.Method)].Where(m => m.ExplicitInterface == null).ToArray();
            if (overloads.Length == 0) return Stop("missing_method");
            string[] arguments = receiver.Arguments.Length == 0 ? [] : receiver.Arguments[1..^1].Split(',');
            if (overloads.Length > 1 && c.Types.Where((_, i) => i != c.Argument).Any(t => t == null)) return Stop("unknown_overload_argument");
            var possible = overloads.Select(m => (Method: m, Slot: ArgumentSlot(m, c, identity, arguments)))
                .Where(s => s.Slot >= 0).Take(2).ToArray();
            if (possible.Length == 0) return Stop("signature_mismatch");
            if (possible.Any(p => p.Method.Generic)) return Stop("generic_method");
            if (possible.Length > 1) return Stop("ambiguous_overload");
            var (signature, slot) = possible[0];
            if (!receiver.Owner.Interface)
                return c.ImplicitService && !c.Injected && c.SourceRule == Minimal && !HasRegistration() ?
                    Stop("unresolved_service") : (signature, slot, null);

            bool HasRegistration() => c.Builder != null &&
                registrations[c.Caller.Owner.Project].Any(r => r.Builder == c.Builder && r.Implementation != null &&
                    Bind(r.Contract, r.Scope) == receiver);

            // Named arguments and defaults bind to the contract, even if the implementation renames a parameter.
            var targets = implementations[receiver].ToArray();
            if (targets.Length == 0) return Stop("missing_implementation");
            var target = targets[0];
            Registration? registration = null;
            bool implicitService = c.ImplicitService && !c.Injected && c.SourceRule == Minimal;
            if (targets.Length > 1 || implicitService)
            {
                if (!(c.Injected || implicitService) || c.SourceRule == null || c.Caller.Owner.Project is not {} project)
                    return Stop("multiple_implementations");
                var providers = (builtProviders.Contains(project) ? builtProviders[project] : builders[project]).Take(2).ToArray();
                var provider = c.SourceRule == Minimal ? c.Builder : providers.Length == 1 ? providers[0] : null;
                var choices = registrations[project].Where(r => (r.Builder == null || r.Builder == provider) &&
                    (r.Contract == "" || Bind(r.Contract, r.Scope) == receiver ||
                     r.Implementation == null && Terminal(r.Contract) == Terminal(type!))).Take(2).ToArray();
                if (choices.Length == 0) return Stop("multiple_implementations");
                if (provider == null || choices.Length != 1 || choices[0].Builder != provider ||
                    choices[0].Implementation is not {} implementation ||
                    Bind(implementation, choices[0].Scope) is not {} binding || binding.Arguments.Length != 0 ||
                    !targets.Contains(binding.Owner)) return Stop("ambiguous_registration");
                registration = choices[0];
                target = binding.Owner;
            }
            var candidates = methods[(target, c.Method)].Where(m => !m.Generic && m.Types.Length == signature.Types.Length &&
                m.Types.Select((t, i) => TypeIdentity(t, m.Owner) is {} actual &&
                    actual == Formal(signature, i, arguments)).All(match => match)).ToArray();
            var specific = candidates.Where(m => m.ExplicitInterface != null && Bind(m.ExplicitInterface, m.Owner) == receiver).ToArray();
            candidates = specific.Length > 0 ? specific : candidates.Where(m => m.ExplicitInterface == null).ToArray();
            return candidates.Length == 1 ? (candidates[0], slot, registration?.Site) : Stop("implementation_signature");
        }

        string? Formal(HandoffMethod method, int index, string[] arguments)
        {
            string type = method.Types[index];
            int slot = Array.IndexOf(method.Owner.TypeParameters, type);
            return slot < 0 ? TypeIdentity(type, method.Owner) : arguments[slot];
        }

        int ArgumentSlot(HandoffMethod method, HandoffCall call, string input, string[] arguments)
        {
            if (call.Names.Length > method.Parameters.Length) return -1;
            var used = new bool[method.Parameters.Length];
            int slot = -1;
            bool reordered = false;
            for (int i = 0; i < call.Names.Length; i++)
            {
                string name = call.Names[i];
                if (reordered && name.Length == 0) return -1;
                int index = name.Length == 0 ? i : Array.FindIndex(method.Parameters, p => p.Text == name);
                if (index < 0 || used[index]) return -1;
                // An applicable generic method can win by inference. Do not guess its substitutions.
                string? actual = i == call.Argument ? input :
                    call.Types[i] is {} type ? TypeIdentity(type, call.Caller.Owner) : null;
                bool incompatiblePrimitive = actual is "int" or "bool" or "string" && method.Types[index] is "int" or "bool" or "string";
                if ((!method.Generic || incompatiblePrimitive) && actual != null && actual != Formal(method, index, arguments)) return -1;
                used[index] = true;
                reordered |= index != i;
                if (i == call.Argument) slot = index;
            }
            for (int i = 0; i < used.Length; i++)
                if (!used[i] && !method.Optional[i]) return -1;
            return slot;
        }

        string? TypeIdentity(string type, HandoffOwner scope)
        {
            if (scope.TypeParameters.Contains(type)) return null;
            if (type is "string" or "System.String") return "string";
            if (type == "System.Int32") return "int";
            if (type == "System.Boolean") return "bool";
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
}
