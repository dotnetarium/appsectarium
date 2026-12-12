namespace Appsectarium;

internal sealed partial class CsharpDocument
{
    public static ILookup<int, Handoff> ResolveHandoffs(IEnumerable<HandoffFile> catalogs)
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
        var forwards = calls.ToLookup(c => (c.Caller, c.Value.From));
        foreach (var controller in calls.Where(c => c.SourceRule != null))
        {
            if (Resolve(controller) is not {} first) continue;
            found.Add(new(first.Method, first.Slot, controller, null));
            foreach (var next in forwards[(first.Method, first.Slot)])
            {
                if (Resolve(next) is not {} second || first.Method == second.Method) continue;
                found.Add(new(second.Method, second.Slot, controller, next));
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

        (HandoffMethod Method, int Slot)? Resolve(HandoffCall c)
        {
            var scope = c.Caller.Owner;
            string? type = c.ReceiverType;
            if (type == null)
            {
                if (Member(scope, c.Receiver, false) is not {} member) return null;
                (scope, type) = member;
            }
            if (Bind(type, scope) is not {} receiver) return null;
            string input = c.Caller.Types[c.Value.From];
            scope = c.Caller.Owner;
            if (c.Value.Member is {} projection)
            {
                if (Bind(input, scope) is not {} model || Member(model.Owner, projection, true) is not {} property) return null;
                (scope, input) = property;
            }
            if (TypeIdentity(input, scope) is not {} identity) return null;
            var signatures = methods[(receiver.Owner, c.Method)].Select(m => (Method: m, Slot: ArgumentSlot(m, c)))
                .Where(s => s.Slot >= 0 && TypeIdentity(s.Method.Types[s.Slot], s.Method.Owner) == identity).Take(2).ToArray();
            if (signatures.Length != 1) return null;
            var (signature, slot) = signatures[0];
            if (!receiver.Owner.Interface) return (signature, slot);

            // Named arguments and defaults bind to the contract, even if the implementation renames a parameter.
            var targets = implementations[receiver].Take(2).ToArray();
            if (targets.Length != 1) return null;
            var candidates = methods[(targets[0], c.Method)].Where(m => m.Types.Length == signature.Types.Length &&
                m.Types.Select((t, i) => TypeIdentity(t, m.Owner) is {} actual &&
                    actual == TypeIdentity(signature.Types[i], signature.Owner)).All(match => match)).Take(2).ToArray();
            return candidates.Length == 1 ? (candidates[0], slot) : null;
        }

        static int ArgumentSlot(HandoffMethod method, HandoffCall call)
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
}
