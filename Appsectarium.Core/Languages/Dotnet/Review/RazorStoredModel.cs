using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AstGrep;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    // An observed property write plus a repository call is a navigation lead.
    // The job still requires the reviewer to establish runtime storage and retrieval.
    private sealed partial class RazorStoredModel
    {
        private const string Engine = "mehscan csharp-review-neighborhood 1";
        private sealed record Site(Location Location, string Excerpt);
        private sealed class ModelType(string name, ModelType? parent, string? ns, CsharpDocument.ImportScope imports)
        {
            internal string Name { get; } = name;
            internal ModelType? Parent { get; } = parent;
            internal string QualifiedName { get; } = parent == null ? name : parent.QualifiedName + "." + name;
            internal string? Namespace { get; } = ns;
            internal CsharpDocument.ImportScope Imports { get; } = imports;
        }
        private sealed record Property(ModelType Container, string Name, string Type, Site Site)
        {
            internal string Owner => Container.Name;
            internal string QualifiedOwner => Container.QualifiedName;
        }
        private sealed record Parameter(string Name, string Type);
        private sealed record Call(string Name, string[] Arguments, string Caller, Site Site);
        private sealed record Method(string Name, Parameter[] Parameters, List<Call> Calls)
        {
            internal Call? Persist(string carrier) => Calls.FirstOrDefault(c => c.Name is "Add" or "AddAsync" or "Update" or "UpdateRange" && c.Arguments.Contains(carrier));
        }
        private sealed record Assignment(string Owner, string Property, string Value, string? Carrier, Method Method, Site Site);
        private sealed record ProducerWrite(string Owner, ModelType? Container, string Property, string Expression, Site Write, Site? Initializer);

        private readonly Dictionary<(string Path, string ModelProperty, string Context), (JsonObject[] Facts, bool Limited)> producerFacts = [];
        private readonly List<Property> properties = [];
        private readonly Dictionary<string, List<ModelType>> types = new(StringComparer.Ordinal);
        private readonly Lazy<RazorViewScope> viewScope;
        private readonly List<Assignment> assignments = [];
        private readonly List<ProducerWrite> producerWrites = [];
        private readonly List<Method> methods = [];
        private readonly List<Call> calls = [];
        private readonly ILookup<(string Path, string Method, string Parameter), JsonObject> remoteInputs;

        internal RazorStoredModel(ReviewJobInputs input)
        {
            this.input = input;
            viewScope = new(() => new(input.Files.Values, _ => false));
            remoteInputs = input.Evidence.Values.Where(e => Str(e["kind"]) == "source" && Str(e["rule_id"]) != "csharp-controller-service-parameter-source"
                && Str(e["capability"]) is "http_request_data" or "rpc_request_data" && e["captures"]?["parameter"] != null)
                .ToLookup(e => (EvidencePath(e), Str(e["enclosing_symbol"]) ?? "", CaptureText(e, "parameter")!.Trim()));
            foreach (var file in input.Files.Values.Where(f => f.Language == Language.Csharp).OrderBy(f => f.Relative, ChangedSnapshot.PathOrder))
            {
                SourceText source;
                try { source = new(file); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { continue; }
                Index(source);
            }
        }

        private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        private static string Excerpt(string text)
        {
            string collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (collapsed.Length <= 240) return collapsed;
            int chars = 0, count = 0;
            foreach (var rune in collapsed.EnumerateRunes()) { if (count++ == 240) break; chars += rune.Utf16SequenceLength; }
            return collapsed[..chars];
        }
        private static string? Identifier(string text)
        {
            string name = text.Trim().TrimStart('@');
            bool first = true;
            foreach (Rune rune in name.EnumerateRunes())
            {
                if (!(rune.Value == '_' || Rune.IsLetter(rune) || !first && rune.IsAscii && char.IsAsciiDigit((char)rune.Value))) return null;
                first = false;
            }
            return first ? null : name;
        }
        private static string? Terminal(string text) => Identifier(text[(text.LastIndexOf('.') + 1)..]);
        private static string? ProducerType(string type)
        {
            string name = Compact(type).TrimEnd('?');
            return name.Split('.').All(part => Identifier(part) != null) ? name : null;
        }
        private static string? Element(string text)
        {
            string value = Compact(text).TrimEnd('?');
            int bracket = value.LastIndexOf('<');
            if (bracket >= 0) value = value[(bracket + 1)..].TrimEnd('>').Split(',')[0];
            while (value.EndsWith("[]", StringComparison.Ordinal)) value = value[..^2];
            return Terminal(value);
        }
        private void Index(SourceText source)
        {
            var tree = new SyntaxTree(Language.Csharp, source.Bytes);
            if (tree[0].HasError) return;
            string Text(int n) => n < 0 ? "" : Encoding.UTF8.GetString(tree.Text(n));
            string Field(int n, string field) => Text(tree.Field(n, field));
            Site SiteAt(int n) => new(source.Locate(tree[n].Start, tree[n].End), Excerpt(Text(n)));
            // Preserve the complete argument list. BoundEnrichment handles
            // oversized and redacted review excerpts before bundle projection.
            Site CallSite(int n) => new(source.Locate(tree[n].Start, tree[n].End), Text(n));
            int Ancestor(int n, string kind) => tree.Ancestors(n).FirstOrDefault(i => tree.KindName(i) == kind, -1);
            int Value(int n) => tree.Children(n).LastOrDefault(c => tree[c].Named && !tree[c].Extra, -1);
            // Only follow a local initialized in an enclosing block. Drop the
            // candidate on reassignment or a by-reference use, even in a branch.
            var locals = new Dictionary<(int Method, string Name), (int Block, int Value)>();
            int Initializer(int method, string name, int use) =>
                locals.TryGetValue((method, name), out var local) && local.Block >= 0 &&
                tree[local.Value].Next <= use && use < tree[local.Block].Next ? local.Value : -1;
            void Forget(int target, int method)
            {
                if (target < 0) return;
                if (tree.KindName(target) == "identifier") locals.Remove((method, Text(target)));
                else if (tree.KindName(target) is "tuple_expression" or "argument" or "parenthesized_expression")
                    foreach (int child in tree.Children(target).Where(n => tree[n].Named)) Forget(child, method);
            }
            var containers = new Dictionary<int, ModelType>();
            int fileNamespace = tree.Children(0).FirstOrDefault(n => tree.KindName(n) == "file_scoped_namespace_declaration", -1);
            string? ns = fileNamespace < 0 ? null : Compact(Field(fileNamespace, "name"));
            var imports = new CsharpDocument.ImportScope(tree.Children(0).Where(n => tree.KindName(n) == "using_directive").Select(Text));
            void Producer(int site, int method, string type, string property)
            {
                int right = tree.Field(site, "right");
                Site? initializer = null;
                if (Identifier(Text(right)) is {} variable)
                {
                    right = Initializer(method, variable, site);
                    if (right < 0) return;
                    initializer = CallSite(right);
                }
                string expression;
                if (tree.KindName(right) == "member_access_expression" &&
                    Identifier(Field(right, "expression")) is {} receiver && Identifier(Field(right, "name")) is {} member)
                {
                    // Cite the copy itself. The source member may have other
                    // writers and does not imply a storage or encoding path.
                    expression = $"{receiver}.{member}";
                }
                else
                {
                    if (tree.KindName(right) == "await_expression") right = Value(right);
                    if (right < 0 || tree.KindName(right) != "invocation_expression") return;
                    string function = Compact(Field(right, "function"));
                    if (function.Split('.').All(part => Identifier(part) != null)) expression = function + "(...)";
                    else
                    {
                        int target = tree.Field(right, "function");
                        if (Field(target, "name") != "ToString") return;
                        int receiverNode = tree.Field(target, "expression");
                        if (receiverNode < 0 || tree.KindName(receiverNode) != "parenthesized_expression") return;
                        int inner = Value(receiverNode);
                        if (inner < 0 || tree.KindName(inner) != "await_expression") return;
                        int awaited = Value(inner);
                        if (awaited < 0 || tree.KindName(awaited) != "invocation_expression" ||
                            ProducerType(Field(awaited, "function")) is not {} methodName) return;
                        expression = $"(await {methodName}(...)).ToString(...)";
                    }
                }
                int parent = tree.Ancestors(method).FirstOrDefault(containers.ContainsKey, -1);
                producerWrites.Add(new(type, containers.GetValueOrDefault(parent), property, expression, CallSite(site), initializer));
            }
            var byMethod = new Dictionary<int, Method>();
            for (int i = 0; i < tree.Count; i++)
            {
                switch (tree.KindName(i))
                {
                    case "class_declaration" or "struct_declaration" or "interface_declaration" or "record_declaration":
                        string typeName = Field(i, "name");
                        AddDefinition(source, tree, i, typeName, true);
                        int outer = tree.Ancestors(i).FirstOrDefault(containers.ContainsKey, -1);
                        containers[i] = new(typeName, containers.GetValueOrDefault(outer), ns, imports);
                        string qualified = containers[i].QualifiedName;
                        if (!types.TryGetValue(qualified, out var declarations)) types[qualified] = declarations = [];
                        declarations.Add(containers[i]);
                        break;
                    case "property_declaration":
                        int container = tree.Ancestors(i).FirstOrDefault(containers.ContainsKey, -1);
                        if (container >= 0 && tree.KindName(container) is "class_declaration" or "record_declaration" &&
                            Identifier(containers[container].Name) != null && Identifier(Field(i, "name")) is {} prop)
                            properties.Add(new(containers[container], prop, Compact(Field(i, "type")), SiteAt(i)));
                        break;
                    case "method_declaration":
                        if (Identifier(Field(i, "name")) is not {} methodName) break;
                        AddDefinition(source, tree, i, methodName, false);
                        int list = tree.Field(i, "parameters");
                        var parameters = new List<Parameter>();
                        if (list >= 0)
                            for (int j = list + 1; j < tree[list].Next; j++)
                                if (tree.KindName(j) == "parameter" && Identifier(Field(j, "name")) is {} name && tree.Field(j, "type") >= 0)
                                    parameters.Add(new(name, Compact(Field(j, "type"))));
                        var method = new Method(methodName, parameters.ToArray(), []);
                        byMethod.Add(i, method); methods.Add(method);
                        break;
                    case "variable_declarator" when tree.KindName(tree[tree[i].Parent].Parent) == "local_declaration_statement":
                        if (Identifier(Field(i, "name")) is {} localName && Value(i) is int init && init >= 0 &&
                            tree.KindName(init) is "object_creation_expression" or "invocation_expression" or "await_expression")
                            locals[(Ancestor(i, "method_declaration"), localName)] = (Ancestor(i, "block"), init);
                        break;
                    case "ref_expression" or "postfix_unary_expression" or "prefix_unary_expression":
                    case "argument" when tree.Children(i).Any(n => tree.KindName(n) is "ref" or "out"):
                        Forget(Value(i), Ancestor(i, "method_declaration"));
                        break;
                    case "assignment_expression":
                    {
                        int enclosing = Ancestor(i, "method_declaration");
                        if (!byMethod.TryGetValue(enclosing, out var parent)) break;
                        string left = Field(i, "left");
                        Forget(tree.Field(i, "left"), enclosing);
                        if (Terminal(left) is not {} property) break;
                        string? type, carrier, producerType;
                        int creation = Ancestor(i, "object_creation_expression");
                        if (creation > enclosing)
                        {
                            type = Element(Field(creation, "type"));
                            producerType = left == property ? ProducerType(Field(creation, "type")) : null;
                            carrier = Identifier(Field(Ancestor(creation, "variable_declarator"), "name"));
                        }
                        else
                        {
                            int dot = left.LastIndexOf('.');
                            carrier = dot < 0 ? null : Identifier(left[..dot]);
                            var parameter = parent.Parameters.FirstOrDefault(p => p.Name == carrier);
                            type = parameter == null ? null : Element(parameter.Type);
                            int initNode = carrier == null ? -1 : Initializer(enclosing, carrier, i);
                            producerType = parameter != null ? ProducerType(parameter.Type) :
                                initNode >= 0 && tree.KindName(initNode) == "object_creation_expression" ? ProducerType(Field(initNode, "type")) : null;
                        }
                        if (type != null && Identifier(Field(i, "right")) is {} value)
                            assignments.Add(new(type, property, value, carrier, parent, SiteAt(i)));
                        if (producerType != null && Field(i, "operator") == "=" &&
                            !tree.Ancestors(i).TakeWhile(n => n != enclosing).Any(n => tree.KindName(n) is "lambda_expression" or "local_function_statement" or "anonymous_method_expression"))
                            Producer(i, enclosing, producerType, property);
                        break;
                    }
                    case "invocation_expression":
                    {
                        if (Terminal(Field(i, "function")) is not {} name || !byMethod.TryGetValue(Ancestor(i, "method_declaration"), out var parent)) break;
                        var args = tree.Children(tree.Field(i, "arguments")).Where(n => tree[n].Named).Select(n => Compact(Text(n))).ToArray();
                        var call = new Call(name, args, parent.Name, SiteAt(i));
                        calls.Add(call); parent.Calls.Add(call);
                        break;
                    }
                }
            }
        }

        private IEnumerable<string> Owners(string expression, string property, string view)
        {
            var declared = properties.Where(p => p.Name == property).Select(p => p.Owner).Distinct().ToArray();
            string[] lines = view.Split('\n');
            string? model = lines.Select(l => l.Trim().TrimStart('\uFEFF')).FirstOrDefault(l => l.StartsWith("@model ", StringComparison.Ordinal));
            string? type = model == null ? null : Element(model[7..]);
            int dot = expression.LastIndexOf('.');
            string receiver = dot < 0 ? "" : expression[..dot].Trim();
            var owners = new HashSet<string>(StringComparer.Ordinal);
            if (type != null && receiver == "Model") owners.Add(type);
            else if (type != null)
                foreach (string line in lines.Select(l => l.Trim()))
                {
                    if (!line.StartsWith("@foreach (", StringComparison.Ordinal) || !line.EndsWith(')')) continue;
                    string[] tokens = line[10..^1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length != 4 || tokens[0] != "var" || tokens[1] != receiver || tokens[2] != "in") continue;
                    string? relation = Terminal(tokens[3]);
                    foreach (var p in properties.Where(p => p.Owner == type && p.Name == relation))
                        if (Element(p.Type) is {} related) owners.Add(related);
                    break;
                }
            bool explicitModel = type != null && receiver == "Model";
            owners.IntersectWith(declared);
            return owners.Count > 0 ? owners.Order(StringComparer.Ordinal) : !explicitModel && declared.Length == 1 ? declared : [];
        }

        internal static bool HasProperty(string expression) => Terminal(expression) != null;

        // When two top-level types have the same name, require a unique
        // namespace match independently in the model and in every writer.
        private ModelType? ResolveType(string name, ModelType? from)
        {
            if (!types.TryGetValue(name, out var candidates) || from?.Imports.HasAlias(name.Split('.')[0]) == true) return null;
            if (candidates is [var only]) return only;
            if (name.Contains('.') || from?.Namespace == null || candidates.Any(c => c.Namespace == null)) return null;
            return candidates.Where(c => c.Namespace == from.Namespace ||
                from.Imports.Resolve(name, c.Namespace + "." + name, false) != null).Take(2).ToArray() is [var match] ? match : null;
        }

        private bool ImportedModel(ModelType model, string path, string view)
        {
            var candidates = types[model.QualifiedName];
            if (candidates.Count == 1) return true;
            if (model.Parent != null || candidates.Any(t => t.Namespace == null)) return false;
            var namespaces = new HashSet<string>(StringComparer.Ordinal);
            foreach (var text in viewScope.Value.Imports(path).Select(i => i.Source).Prepend(view))
            {
                if (text == null) return false;
                foreach (var raw in text.AsSpan().TrimStart('\uFEFF').EnumerateLines())
                {
                    var line = raw.Trim();
                    if (line.IsEmpty || line.StartsWith("@*") && line.EndsWith("*@")) continue;
                    if (!line.StartsWith("@") || line.Contains("@*", StringComparison.Ordinal) || line.Contains('{')) break;
                    if (!line.StartsWith("@using ")) continue;
                    var name = line[7..].TrimEnd(';').Trim();
                    if (name.Contains('=')) return false;
                    namespaces.Add(name.ToString());
                }
            }
            return candidates.Where(t => namespaces.Contains(t.Namespace!)).ToArray() is [var match] && match == model;
        }

        private (Property Parent, Property Item)? RelatedProperties(string model, string relation, string property, CollectionRead? read,
            string path, string view)
        {
            if (properties.Where(p => p.QualifiedOwner == model && p.Name == relation).ToArray() is not [var parent]) return null;
            string type = parent.Type.TrimEnd('?');
            string? element = Identifier(type);
            if (read != null)
            {
                int open = type.IndexOf('<');
                if (read.Indexed && (open <= 0 || type[..open] is not ("List" or "IList" or "IReadOnlyList"))) return null;
                element = type.EndsWith("[]", StringComparison.Ordinal) ? Identifier(type[..^2]) :
                    open > 0 && type.EndsWith('>') && type[..open] is "List" or "IList" or "IReadOnlyList" or "ICollection" or "IEnumerable"
                        ? Identifier(type[(open + 1)..^1]) : null;
            }
            if (element == null) return null;
            string nested = model + "." + element;
            // A nested type in the declaring model takes precedence over an
            // unrelated top-level type of the same name.
            string owner = types.ContainsKey(nested) ? nested : element;
            if (ResolveType(owner, parent.Container) is not {} target ||
                properties.Where(p => p.Container == target && p.Name == property).ToArray() is not [var item]) return null;
            // Never stitch together a collection and a nested type from two
            // declarations with the same model name.
            if (owner == nested ? target.Parent != parent.Container : !ImportedModel(parent.Container, path, view))
                return null;
            return (parent, item);
        }

        private void AddProducerWrites(Property target, bool includeAssignments, List<JsonObject> facts)
        {
            string owner = target.QualifiedOwner, property = target.Name;
            bool Hidden(ModelType? container)
            {
                for (; container != null; container = container.Parent)
                    if (types.ContainsKey(container.QualifiedName + "." + owner)) return true;
                return false;
            }
            foreach (var producer in producerWrites.Where(c => c.Owner == owner && c.Property == property))
            {
                // A nested type visible at the assignment can hide an unrelated
                // top-level type with the same short name.
                if (Hidden(producer.Container) || ResolveType(owner, producer.Container) != target.Container) continue;
                string symbol = $"{owner}.{property} <- {producer.Expression}";
                if (producer.Initializer == null || !includeAssignments || !assignments.Any(a => a.Site.Location == producer.Write.Location))
                    facts.Add(SyntaxFact("property_assignment", symbol, producer.Write));
                if (producer.Initializer != null)
                    facts.Add(SyntaxFact("local_value_initializer", symbol, producer.Initializer));
            }
        }

        internal bool AddFacts(JsonObject anchor, SourceText source, List<JsonObject> result)
        {
            string expression = CaptureText(anchor, "html")!;
            string path = EvidencePath(anchor);
            if (Terminal(expression) is not {} property) return false;
            string? declared = RazorFact(anchor, "local_operand_origin");
            string view = Encoding.UTF8.GetString(source.Bytes);
            input.CollectionReads.TryGetValue(Str(anchor["id"])!, out var read);
            (Property Parent, Property Item)? pair = null;
            if (read != null)
            {
                declared = read.Member;
                pair = RelatedProperties(read.Model, read.Collection, property, read, path, view);
                if (pair == null) return false;
            }
            else if (expression.StartsWith("Model.", StringComparison.Ordinal) && declared == null &&
                new RazorBindings(view.TrimStart('\uFEFF')).ModelDirective is {} directive && ProducerType(directive) is {} model)
            {
                if (expression == "Model." + property) declared = model + "." + property;
                else if (expression.Split('.') is [_, var relation, _] && Identifier(relation) != null)
                {
                    pair = RelatedProperties(model, relation, property, null, path, view);
                    if (pair == null) return false;
                    declared = $"{model}.{relation}.{property}";
                }
            }
            var key = (path, read == null ? declared ?? "" : $"{read.Member}@{read.Header}", RazorFact(anchor, "output_context") ?? "");
            if (declared != null && producerFacts.TryGetValue(key, out var cached))
            {
                // Only the source excerpts are shared. Keep the render location and decision per site.
                result.Add(EvidenceFact("raw_output_sink", declared, anchor));
                result.AddRange(cached.Facts.Select(f => (JsonObject)f.DeepClone()));
                return cached.Limited;
            }

            bool truncated = false;
            IEnumerable<string> owners = pair is {} bound ? [bound.Item.QualifiedOwner] :
                declared != null && expression == "Model." + property && declared.EndsWith("." + property, StringComparison.Ordinal)
                    ? [declared[..^(property.Length + 1)]] : Owners(expression, property, view);
            foreach (string owner in owners)
            {
                string member = $"{owner}.{property}";
                bool modelRead = declared == member && expression == "Model." + property;
                Property[] declarations = pair is {} matched ? [matched.Item] :
                    properties.Where(p => (modelRead ? p.QualifiedOwner : p.Owner) == owner && p.Name == property).ToArray();
                bool direct = pair != null || modelRead && declarations.Length == 1 && types[owner].Count == 1;
                if (declared != null && !direct) continue;
                var facts = declarations.Select(p => SyntaxFact("model_property", $"{member}: {p.Type}", p.Site)).ToList();
                if (read != null && pair is {} loop)
                {
                    var header = source.Slice(read.Header, read.Header, out _);
                    facts.Add(NeighborhoodFact("collection_read", read.Member,
                        JsonSerializer.SerializeToNode(header.Location, OutputContext.Default.Location)!, header.Text.Trim(), "textual", Engine));
                    facts.Add(SyntaxFact("collection_property", $"{read.Model}.{read.Collection}: {loop.Parent.Type}", loop.Parent.Site));
                }
                else if (pair is {} link)
                    facts.Add(SyntaxFact("model_relation", $"{link.Parent.QualifiedOwner}.{link.Parent.Name}: {link.Parent.Type}", link.Parent.Site));
                bool uniqueWriterType = !direct || definitions.Count(d => d.IsType && d.Name == owner) == 1;
                if (direct) AddProducerWrites(declarations[0], uniqueWriterType, facts);
                bool stored = false;
                foreach (var a in assignments.Where(a => uniqueWriterType && a.Owner == owner && a.Property == property))
                {
                    var writer = new List<JsonObject> { SyntaxFact("property_assignment", $"{member} <- {a.Value}", a.Site) };
                    if (Source(a.Site.Location.Path, a.Method.Name, a.Value) is {} inputFact)
                        writer.Add(EvidenceFact("bound_remote_input", a.Value, inputFact));
                    else AddCallerSource(a, writer);
                    if (a.Carrier != null)
                    {
                        if (a.Method.Persist(a.Carrier) is {} local)
                            writer.Add(SyntaxFact("persistence_call_observed", $"{owner} persisted in {a.Method.Name}", local.Site));
                        else AddHandoff(a, writer);
                    }
                    // Do not combine an input on one assignment with persistence on another.
                    stored |= writer.Any(f => Str(f["role"]) == "bound_remote_input") &&
                        writer.Any(f => Str(f["role"]) == "persistence_call_observed");
                    facts.AddRange(writer);
                }
                if (!direct && !stored) continue;
                bool limited = stored && Retrieval(path, view, facts);
                truncated |= limited;
                if (direct) producerFacts[key] = ([.. facts], limited);
                result.Add(EvidenceFact("raw_output_sink", declared ?? member, anchor));
                result.AddRange(facts);
            }
            return truncated;
        }

        private JsonObject? Source(string path, string method, string value)
        {
            var matches = remoteInputs[(path, method, value)].Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        private void AddCallerSource(Assignment assignment, List<JsonObject> facts)
        {
            var method = assignment.Method;
            int arg = System.Array.FindIndex(method.Parameters, p => p.Name == assignment.Value);
            if (arg < 0 || methods.Count(m => m.Name == method.Name && m.Parameters.Length == method.Parameters.Length) != 1) return;
            var matches = calls.Where(c => c.Name == method.Name && c.Arguments.Length == method.Parameters.Length)
                .Select(c => (Call: c, Source: Source(c.Site.Location.Path, c.Caller, c.Arguments[arg]))).Where(p => p.Source != null).Take(2).ToArray();
            if (matches.Length != 1) return;
            var (call, source) = matches[0];
            facts.Add(EvidenceFact("bound_remote_input", call.Arguments[arg], source!));
            facts.Add(SyntaxFact("controller_repository_call", $"{call.Name} argument {arg + 1}", call.Site));
        }
        private void AddHandoff(Assignment assignment, List<JsonObject> facts)
        {
            var matches = new List<(Call Call, int Arg, Method Target)>();
            foreach (var call in assignment.Method.Calls)
                for (int i = 0; i < call.Arguments.Length; i++)
                {
                    if (call.Arguments[i] != assignment.Carrier) continue;
                    var targets = methods.Where(m => m.Name == call.Name && m.Parameters.Length == call.Arguments.Length &&
                        Element(m.Parameters[i].Type) == assignment.Owner && m.Persist(m.Parameters[i].Name) != null).Take(2).ToArray();
                    if (targets.Length == 1) matches.Add((call, i, targets[0]));
                }
            if (matches.Count != 1) return;
            var (edge, arg, target) = matches[0];
            string name = target.Parameters[arg].Name;
            facts.Add(SyntaxFact("controller_repository_call", $"{edge.Name} argument {arg + 1}", edge.Site));
            facts.Add(SyntaxFact("persistence_call_observed", $"{target.Name} persists {name}", target.Persist(name)!.Site,
                Engine + "; unique method signature and exact parameter identity"));
        }
        private static JsonObject SyntaxFact(string role, string symbol, Site site, string engine = Engine)
        {
            var loc = JsonSerializer.SerializeToNode(site.Location, OutputContext.Default.Location)!;
            return NeighborhoodFact(role, symbol, loc, site.Excerpt, "ast", engine);
        }
        private static JsonObject EvidenceFact(string role, string symbol, JsonObject evidence)
        {
            var first = evidence["captures"]?.AsObject().FirstOrDefault().Value;
            return new() { ["role"] = role, ["symbol"] = symbol, ["location"] = Copy(evidence["location"]), ["excerpt"] = Excerpt(Str(first?["text"]) ?? ""),
                ["evidence_id"] = Copy(evidence["id"]), ["provenance"] = Pick(evidence["provenance"], "resolution", "engine") };
        }
    }
}
