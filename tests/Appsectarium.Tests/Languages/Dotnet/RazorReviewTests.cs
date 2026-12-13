using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Dotnet.Tests;

public sealed class RazorReviewTests
{
    private const string Encoded = "@Html.Raw(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(Model.Title))";
    private const string Raw = "@Html.Raw(Model.Title)";

    private static JsonArray Jobs(TestRepository repo) => repo.Reviews()["observation_reviews"]!.AsArray();

    [Fact]
    public void InjectedCallsShareOnlyTheDeclaredContractAndLiteralOptions()
    {
        using var repo = new TestRepository();
        using var output = new TestRepository();
        repo.Write("Site.csproj", "<Project />");
        repo.Write("A.cshtml", """
            @inject Services.IText display
            @Html.Raw(display.Render(Model.Title, false, true))
            @Html.Raw(display.Render(Model.Body, true, false))
            @Html.Raw(display.Other(Model.Title, false, true))
            @Html.Raw(display.Render(Model.Title, false, useMarkup))
            @Html.Raw(display.Render(Model.Title, false, true) + tail)
            <a title="@Html.Raw(display.Render(Model.Title, false, true))">More</a>
            """);
        repo.Write("B.cshtml", "\uFEFF@inject Services.IText fmt\n@Html.Raw(fmt.Render(row.Text,false,true))");
        repo.Write("Other/Site.csproj", "<Project />");
        repo.Write("Other/C.cshtml", "@inject Services.IText fmt\n@Html.Raw(fmt.Render(row.Text,false,true))");
        string dir = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var report = ReviewBundles.InventoryList(dir, new(Grouping: "contract"));
        var groups = report["groups"]!.AsArray().Where(g => (string?)g!["kind"] == "razor_injected_call").ToArray();
        Assert.Equal(4, groups.Length);
        var shared = Assert.Single(groups, g => (int)g!["review_count"]! == 2)!;
        Assert.False((bool)shared["verified"]!);
        Assert.Equal(2, (int)shared["file_count"]!);
        string key = (string)shared["contract"]!;
        Assert.Contains("Services.IText.Render(*,false,true)", key);
        string run = Path.Combine(output.Root, "bundles");
        ReviewBundles.BuildRun(repo.Root, run, 6, false, 128_000, 20, null, new(), null);
        var cards = Directory.GetFiles(Path.Combine(run, "requests"), "*.json")
            .SelectMany(p => ReviewBundles.View(p, null)["reviews"]!.AsArray())
            .Where(r => r!["contract_keys"]!.AsArray().Any(k => (string?)k == key)).ToArray();
        Assert.Equal(2, cards.Length);
        Assert.All(cards, card =>
        {
            Assert.Contains(shared["review_ids"]!.AsArray(), id => (string?)id == (string?)card!["review_id"]);
            var fact = Assert.Single(card!["operand_facts"]!.AsArray(), f => (string?)f!["role"] == "razor_injected_call")!;
            Assert.Equal(1, (int)fact["location"]!["start"]!["line"]!);
        });
    }

    [Fact]
    public void ShortInjectionNamesStayLocalAndConflictingDeclarationsDoNotGroup()
    {
        using var repo = new TestRepository();
        using var output = new TestRepository();
        repo.Write("Site.csproj", "<Project />");
        const string call = "@Html.Raw(display.Render(Model.Title, true))";
        const string view = "@inject IText display\n" + call;
        repo.Write("A.cshtml", view + "\n" + call);
        repo.Write("B.cshtml", view);
        repo.Write("C.cshtml", "@inject Other.IText display\n" + view);
        repo.Write("D.cshtml", "@inject IText display\n@{ var display = other; }\n" + call);
        repo.Write("E.cshtml", "@*\n@inject IText display\n*@\n" + call);
        repo.Write("F/_ViewImports.cshtml", "@inject Other.IText display");
        repo.Write("F/Test.cshtml", view);
        string dir = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var groups = ReviewBundles.InventoryList(dir, new(Grouping: "contract"))["groups"]!.AsArray()
            .Where(g => (string?)g!["kind"] == "razor_injected_call").ToArray();
        Assert.Equal(2, groups.Length);
        Assert.All(groups, g => Assert.Equal(1, (int)g!["file_count"]!));
        Assert.Equal(3, groups.Sum(g => (int)g!["review_count"]!));
    }

    [Fact]
    public void BundleKeepsTheFinalFormatterOptionsAndInitializerAtTheirExactSourceRanges()
    {
        using var repo = new TestRepository();
        using var output = new TestRepository();
        string option = new string('x', 260);
        repo.Write("Card.cs", $$"""
            record Card { public string Title { get; set; } }
            class Builder {
                async Task Fill(Card card) {
                    card.Title = await display.FormatAsync(
                        value, "{{option}}", settings.UseMarkup);
                    var replacement = await display.FormatAsync(other, false);
                    if (flag) card.Title = replacement;
                }
            }
            """);
        repo.Write("Card.cshtml", "@model Card\n" + Raw);
        string run = Path.Combine(output.Root, "bundles");
        ReviewBundles.BuildRun(repo.Root, run, 6, false, 128_000, 5, null, new(), null);
        string request = Assert.Single(Directory.GetFiles(Path.Combine(run, "requests"), "*.json"));
        var facts = JsonNode.Parse(File.ReadAllText(request))!["reviews"]![0]!["facts"]!.AsArray();
        var source = File.ReadAllBytes(Path.Combine(repo.Root, "Card.cs"));
        var calls = facts.Where(f => (string?)f!["role"] is "property_assignment" or "local_value_initializer").ToArray();
        Assert.Equal(3, calls.Length);
        foreach (var call in calls)
        {
            var loc = call!["location"]!;
            int start = (int)loc["start"]!["byte_offset"]!, end = (int)loc["end"]!["byte_offset"]!;
            Assert.Equal(System.Text.Encoding.UTF8.GetString(source, start, end - start), (string?)call["excerpt"]);
        }
        Assert.Contains(calls, c => ((string)c!["excerpt"]!).EndsWith("settings.UseMarkup)", StringComparison.Ordinal));
    }

    [Fact]
    public void LoopReadsShareWriterCitationsOnlyInsideOneCollectionAndOutputContext()
    {
        using var repo = new TestRepository();
        using var output = new TestRepository();
        repo.Write("Page.cs", """
            record Page {
                public IList<Row> Rows { get; set; }
                public IList<Entry> Extras { get; set; }
                public record Entry { public string Amount { get; set; } }
            }
            record Row { public string Amount { get; set; } }
            class Other {
                public record Row { public string Amount { get; set; } }
                void Fill(Row row) { row.Amount = Unrelated(value); }
            }
            class Builder {
                void Build(Page page) {
                    var row = new Row();
                    row.Amount = printer.Render(value, true);
                    page.Rows.Add(row);
                    page.Extras.Add(new Page.Entry { Amount = printer.Other(value) });
                }
            }
            """);
        repo.Write("View.cshtml", """
            @model Page
            @foreach (var item in Model.Rows)
            {
                @if (show)
                {
                    @Html.Raw(item.Amount)
                }
                <span>@Html.Raw(item.Amount)</span>
                <a title="@Html.Raw(item.Amount)">More</a>
            }
            @foreach (var item in Model.Extras) {
                @Html.Raw(item.Amount)
            }
            @foreach (var item in Model.Rows) {
                @Html.Raw(item.Amount)
            }
            @Html.Raw(item.Amount)
            """);
        var jobs = Jobs(repo);
        Assert.Equal(6, jobs.Count);
        var citations = new HashSet<string>();
        foreach (var job in jobs)
        {
            var facts = job!["facts"]!.AsArray();
            int line = (int)(ulong)job["evidence"]![0]!["location"]!["start"]!["line"]!;
            if (line is 9 or 17)
            {
                Assert.DoesNotContain(facts, f => (string?)f!["role"] == "collection_read");
                continue;
            }
            var write = Assert.Single(facts, f => (string?)f!["role"] == "property_assignment")!;
            Assert.Contains(line == 12 ? "printer.Other" : "printer.Render", (string)write["excerpt"]!);
            var sink = Assert.Single(facts, f => (string?)f!["role"] == "raw_output_sink")!;
            Assert.Equal((string?)job["anchor_evidence_ids"]![0], (string?)sink["evidence_id"]);
            if (line is 6 or 8) citations.Add((string)write["evidence_id"]!);
        }
        Assert.Single(citations);
        string dir = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var groups = ReviewBundles.InventoryList(dir, new(Grouping: "implementation"))["groups"]!.AsArray();
        Assert.Equal(5, groups.Count);
        var ids = groups.SelectMany(g => g!["review_ids"]!.AsArray()).Select(id => (string)id!).ToArray();
        Assert.Equal(6, ids.Length);
        Assert.Equal(6, ids.Distinct().Count());
        Assert.Single(groups, g => (int)g!["review_count"]! == 2);
    }

    [Fact]
    public void CopiedMembersAreNavigationOnlyAndKeepTheDestinationType()
    {
        using var repo = new TestRepository();
        repo.Write("Card.cs", """
            record Card { public string Title { get; set; } }
            class Builder {
                record Card { public string Title { get; set; } }
                void Other(Card card) { card.Title = unrelated.Text; }
                class Nested { void Other(Card card) { card.Title = hidden.Text; } }
            }
            class Factory {
                void Build(Card card) {
                    card.Title = order.Description;
                    var next = new Card { Title = row.Label };
                    next.Title = alternate.Value;
                    next.Title += suffix.Text;
                    next.Title = other?.Name ?? fallback.Text;
                    next.Title = GetOther().Text;
                }
            }
            """);
        repo.Write("Card.cshtml", "@model Card\n" + Raw);
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        var writes = facts.Where(f => (string?)f!["role"] == "property_assignment").ToArray();
        Assert.Equal(3, writes.Length);
        Assert.Contains(writes, w => (string?)w!["excerpt"] == "card.Title = order.Description");
        Assert.Contains(writes, w => (string?)w!["excerpt"] == "Title = row.Label");
        Assert.Contains(writes, w => (string?)w!["excerpt"] == "next.Title = alternate.Value");
        Assert.DoesNotContain(facts, f => (string?)f!["role"] is "bound_remote_input" or "persistence_call_observed");
    }

    [Fact]
    public void CollectionUsesItsOwnNestedElementBeforeAnUnrelatedTopLevelType()
    {
        using var repo = new TestRepository();
        repo.Write("Rows.cs", """
            record Page {
                public IList<Row> Rows { get; set; }
                public record Row { public string Name { get; set; } }
            }
            record Row { public string Name { get; set; } }
            namespace Other { record Page { public int Count { get; set; } } }
            class Builder {
                void Build() {
                    var entry = new Page.Row { Name = formatter.Display(value) };
                    var other = new Row { Name = unrelated.Name };
                }
            }
            """);
        repo.Write("List.cshtml", "@model Page\n@foreach (var item in Model.Rows) {\n@Html.Raw(item.Name)\n}");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        var write = Assert.Single(facts, f => (string?)f!["role"] == "property_assignment")!;
        Assert.Equal("Name = formatter.Display(value)", (string?)write["excerpt"]);
    }

    [Fact]
    public void RelatedModelsResolveImportsOnBothTheViewModelAndTheWriter()
    {
        using var repo = new TestRepository();
        repo.Write("Public.cs", "namespace Public.Models; record Entry { public string Label { get; set; } }");
        repo.Write("Internal.cs", "namespace Internal.Models; record Entry { public string Label { get; set; } }");
        repo.Write("Models.cs", """
            using Public.Models;
            namespace Display;
            record Page {
                public record Details { public Entry Current { get; set; } }
                public IList<Entry> Items { get; set; }
            }
            """);
        repo.Write("PublicFactory.cs", "using Public.Models; namespace Display; class Factory { void Fill(Entry e) { e.Label = PublicTitle(value); } }");
        repo.Write("OtherFactory.cs", "using Internal.Models; namespace Admin; class Factory { void Fill(Entry e) { e.Label = PrivateTitle(value); } }");
        repo.Write("Conflict.cs", "using Public.Models; using Internal.Models; namespace Other; class Factory { void Fill(Entry e) { e.Label = Ambiguous(value); } }");
        repo.Write("Detail.cshtml", "@model Page.Details\n@Html.Raw(Model.Current.Label)\n@Html.Raw(Model.Current.Label)");
        repo.Write("List.cshtml", "@model Page\n@foreach (var item in Model.Items) {\n@Html.Raw(item.Label)\n}");
        var jobs = Jobs(repo);
        Assert.Equal(3, jobs.Count);
        foreach (var job in jobs)
        {
            var facts = job!["facts"]!.AsArray();
            var write = Assert.Single(facts, f => (string?)f!["role"] == "property_assignment")!;
            Assert.Equal("e.Label = PublicTitle(value)", (string?)write["excerpt"]);
            var property = Assert.Single(facts, f => (string?)f!["role"] == "model_property")!;
            Assert.Equal("Public.cs", (string?)property["location"]!["path"]);
            var sink = Assert.Single(facts, f => (string?)f!["role"] == "raw_output_sink")!;
            if ((string?)sink["location"]!["path"] == "Detail.cshtml")
            {
                Assert.Equal("Page.Details.Current.Label", (string?)sink["symbol"]);
                Assert.Single(facts, f => (string?)f!["role"] == "model_relation");
            }
        }
    }

    [Theory]
    [InlineData("@using Shop", true)]
    [InlineData("@using Admin", false)]
    [InlineData("@using Shop\n@using Admin", false)]
    [InlineData("@* @using Shop *@", false)]
    public void DuplicateParentModelsRequireTheMatchingViewImport(string directive, bool expected)
    {
        using var repo = new TestRepository();
        repo.Write("Views/_ViewImports.cshtml", directive);
        repo.Write("Shop.cs", """
            namespace Shop;
            record Page { public List<Entry> Items { get; set; } }
            record Entry { public string Name { get; set; } }
            class Builder { void Build(Entry e) { e.Name = Print(value); } }
            """);
        repo.Write("Admin.cs", "namespace Admin; record Page { public int Count { get; set; } }");
        repo.Write("Views/Page.cshtml", "@model Page\n@foreach (var item in Model.Items) {\n@Html.Raw(item.Name)\n}");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        Assert.Equal(expected, facts.Any(f => (string?)f!["role"] == "property_assignment"));
    }

    [Theory]
    [InlineData("using A; using B;")]
    [InlineData("using A; using Entry = B.Entry;")]
    [InlineData("")]
    public void UnresolvedRelatedTypesDoNotSupplyWriters(string imports)
    {
        using var repo = new TestRepository();
        repo.Write("A.cs", "namespace A; record Entry { public string Label { get; set; } }");
        repo.Write("B.cs", "namespace B; record Entry { public string Label { get; set; } }");
        repo.Write("Models.cs", imports + " namespace Display; record Page { public Entry Detail { get; set; } }");
        repo.Write("Factory.cs", "using A; namespace Display; class Factory { void Fill(Entry e) { e.Label = Title(value); } }");
        repo.Write("Detail.cshtml", "@model Page\n@Html.Raw(Model.Detail.Label)");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        Assert.DoesNotContain(facts, f => (string?)f!["role"] is "model_property" or "property_assignment");
    }

    [Fact]
    public void NestedModelRetainsTheConversionAndDisplayOptions()
    {
        using var repo = new TestRepository();
        repo.Write("Models.cs", """
            record Page { public record Details { public string Title { get; set; } } }
            class Factory {
                async Task Build() {
                    var entry = new Page.Details();
                    entry.Title = (await clock.ConvertAsync(value)).ToString("D");
                }
            }
            """);
        repo.Write("Detail.cshtml", "@model Page.Details\n@Html.Raw(Model.Title)");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        var write = Assert.Single(facts, f => (string?)f!["role"] == "property_assignment")!;
        Assert.Equal("entry.Title = (await clock.ConvertAsync(value)).ToString(\"D\")", (string?)write["excerpt"]);
    }

    [Fact]
    public void QualifiedCollectionWritersKeepTheOuterTypeAndStopAtAReassignedLocal()
    {
        using var repo = new TestRepository();
        repo.Write("Models.cs", """
            record Page {
                public List<Row> Rows { get; set; }
                public record Row { public string Label { get; set; } }
            }
            record Other { public record Row { public string Label { get; set; } } }
            class Builder {
                void Add(Page.Row entry, Other.Row unrelated) {
                    entry.Label = Title(value);
                    unrelated.Label = Wrong(value);
                    var row = new Page.Row();
                    row.Label = string.Format(template, start, end);
                    if (flag) row = replacement;
                    row.Label = Changed(value);
                    var other = new Other.Row();
                    other.Label = Unrelated(value);
                }
            }
            """);
        repo.Write("Page.cshtml", "@model Page\n@foreach (var item in Model.Rows) {\n@Html.Raw(item.Label)\n}");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        var writes = facts.Where(f => (string?)f!["role"] == "property_assignment").ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Contains(writes, f => (string?)f!["excerpt"] == "entry.Label = Title(value)");
        Assert.Contains(writes, f => (string?)f!["excerpt"] == "row.Label = string.Format(template, start, end)");
    }

    [Fact]
    public void CollectionCannotBorrowANestedElementFromAnotherDeclaration()
    {
        using var repo = new TestRepository();
        repo.Write("Rows.cs", """
            namespace A {
                record Page { public IList<Row> Rows { get; set; } }
                record Row { public string Name { get; set; } }
            }
            namespace B {
                record Page { public record Row { public string Name { get; set; } } }
                class Factory { void Build() { var row = new Page.Row { Name = other.Title }; } }
            }
            """);
        repo.Write("List.cshtml", "@model Page\n@foreach (var item in Model.Rows) {\n@Html.Raw(item.Name)\n}");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        Assert.DoesNotContain(facts, f => (string?)f!["role"] is "model_property" or "property_assignment");
    }

    [Fact]
    public void IndexedLoopCitesTheLocalBindingAndStopsAtReassignment()
    {
        using var repo = new TestRepository();
        repo.Write("Rows.cs", """
            record Page { public IList<Row> Rows { get; set; } }
            record Row { public string Name { get; set; } }
            class Factory { void Build(Row row) { row.Name = data.Label; } }
            """);
        repo.Write("List.cshtml", """
            @model Page
            @for (var i = 0; i < Model.Rows.Count; i++)
            {
                var item = Model.Rows[i];
                <div class="section item-row">@Html.Raw(item.Name)</div>
                if (other) { item = replacement; }
                @Html.Raw(item.Name)
            }
            @Html.Raw(item.Name)
            """);
        var jobs = Jobs(repo);
        Assert.Equal(3, jobs.Count);
        foreach (var job in jobs)
        {
            var facts = job!["facts"]!.AsArray();
            if ((ulong)job["evidence"]![0]!["location"]!["start"]!["line"]! == 5)
            {
                var read = Assert.Single(facts, f => (string?)f!["role"] == "collection_read")!;
                Assert.Equal(4UL, (ulong)read["location"]!["start"]!["line"]!);
                Assert.Single(facts, f => (string?)f!["excerpt"] == "row.Name = data.Label");
            }
            else Assert.DoesNotContain(facts, f => (string?)f!["role"] is "collection_read" or "property_assignment");
        }
    }

    [Theory]
    [InlineData("var item = Model.Rows[j];")]
    [InlineData("var item = Model.Other[i];")]
    [InlineData("var item = Model.Rows[i];\nReplace(ref item);")]
    [InlineData("var item = Model.Rows[i];\nReplace(out item);")]
    [InlineData("var item = Model.Rows[i];\n(item, x) = Next();")]
    public void IndexedLoopRequiresTheSameCollectionAndUnchangedLocal(string binding)
    {
        using var repo = new TestRepository();
        repo.Write("Rows.cs", """
            record Page { public List<Row> Rows { get; set; } }
            record Row { public string Name { get; set; } }
            class Factory { void Build(Row row) { row.Name = data.Label; } }
            """);
        repo.Write("List.cshtml", "@model Page\n@for(var i=0;i<Model.Rows.Count;i++) {\n" + binding + "\n@Html.Raw(item.Name)\n}");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        Assert.DoesNotContain(facts, f => (string?)f!["role"] is "collection_read" or "property_assignment");
    }

    [Fact]
    public void AmbiguousCollectionElementTypesDoNotSupplyWriters()
    {
        using var repo = new TestRepository();
        repo.Write("Rows.cs", """
            record Page { public IList<Row> Rows { get; set; } }
            namespace A { record Row { public string Name { get; set; } } }
            namespace B { record Row { public string Name { get; set; } } }
            class Builder { void Fill(Row row) { row.Name = Print(value); } }
            """);
        repo.Write("List.cshtml", "@model Page\n@foreach (var item in Model.Rows) {\n@Html.Raw(item.Name)\n}");
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        Assert.DoesNotContain(facts, f => (string?)f!["role"] is "model_property" or "property_assignment");
    }

    [Fact]
    public void RecordWritersIncludeExactCallsAndKeepEachRenderSeparate()
    {
        using var repo = new TestRepository();
        repo.Write("Card.cs", """
            public record Card { public string Total { get; set; } }
            class Builder {
                async Task Fill(Card card) {
                    card.Total = await printer.DisplayAsync(amount, true);
                    var local = await printer.DisplayAsync(amount, false);
                    if (enabled) card.Total = local;
                }
                void Other() {
                    var card = new Card();
                    card.Total = Render(value);
                }
            }
            """);
        repo.Write("Show.cshtml", "\uFEFF@model Card\n@Html.Raw(Model.Total)\n@Html.Raw(Model.Total)");
        var jobs = Jobs(repo);
        Assert.Equal(2, jobs.Count);
        foreach (var job in jobs)
        {
            var facts = job!["facts"]!.AsArray();
            var sink = Assert.Single(facts, f => (string?)f!["role"] == "raw_output_sink")!;
            Assert.Equal((string?)job["anchor_evidence_ids"]![0], (string?)sink["evidence_id"]);
            Assert.Single(facts, f => (string?)f!["role"] == "model_property");
            var writes = facts.Where(f => (string?)f!["role"] == "property_assignment").ToArray();
            Assert.Equal(3, writes.Length);
            Assert.Contains(writes, f => (string?)f!["excerpt"] == "card.Total = await printer.DisplayAsync(amount, true)");
            Assert.Contains(writes, f => (string?)f!["excerpt"] == "card.Total = Render(value)");
            var init = Assert.Single(facts, f => (string?)f!["role"] == "local_value_initializer")!;
            Assert.Equal("await printer.DisplayAsync(amount, false)", (string?)init["excerpt"]);
            Assert.Equal(5UL, (ulong)init["location"]!["start"]!["line"]!);
            Assert.DoesNotContain(facts, f => (string?)f!["role"] is "bound_remote_input" or "persistence_call_observed");
        }
    }

    [Theory]
    [InlineData("if (flag) text = other;")]
    [InlineData("Change(ref text);")]
    [InlineData("Change(out text);")]
    [InlineData("(text, other) = Pair();")]
    public void ReassignedLocalsDoNotSupplyAFormatter(string change)
    {
        using var repo = new TestRepository();
        repo.Write("Card.cs", $$"""
            record Card { public string Title { get; set; } }
            class Builder {
                void Fill(Card card) {
                    var text = Format(value);
                    {{change}}
                    card.Title = text;
                }
            }
            """);
        repo.Write("Show.cshtml", "@model Card\n" + Raw);
        var facts = Assert.Single(Jobs(repo))!["facts"]!.AsArray();
        Assert.DoesNotContain(facts, f => (string?)f!["role"] == "local_value_initializer");
    }

    [Fact]
    public void OnlyCompleteQuotedRoutesWithFixedArgumentsMoveToComprehensive()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Views/List.cshtml", """
            <script>/* Résumé */
            let a = '@Html.Raw(Url.Action("List", "Books", null))';
            let b = "@Html.Raw(Url.RouteUrl("books.detail"))";
            let c = '@Html.Raw(Url.Action("Next", "Books"))';
            let d = '@Html.Raw(Url.RouteUrl("book", null))';
            let e = '@Html.Raw(Url.Action("List", "Books", new { key = Model.Id }))';
            let f = '@Html.Raw(Url.Action("List", "Books", null, "https", Model.Host))';
            let g = '@Html.Raw(Url.RouteUrl(Model.Route))';
            let h = '@Html.Raw(Url.RouteUrl("books"))?page=1';
            let i = '@Html.Raw(Url.RouteUrl("books") + Model.Suffix)';
            let j = `@Html.Raw(Url.RouteUrl("books"))`;
            let k = @Html.Raw(Url.RouteUrl("books"));
            let l = '@Html.Raw(Url.Action("List"))';
            let m = '@Html.Raw(Url.RouteUrl($"books{Model.Name}"))';
            let n = '@Html.Raw(Url.RouteUrl("a" + "b"))';
            </script>
            <a href="@Html.Raw(Url.RouteUrl("books"))">link</a>
            """);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, inventory, false, null, null, null, out _);
        JsonNode?[] Entries(string selection) =>
            ReviewBundles.InventoryList(inventory, new(Selection: selection))["entries"]!.AsArray().ToArray();
        var all = Entries("comprehensive");
        var deferred = Entries("deferred");
        var cache = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "scan-cache.json")))!;
        var raw = cache["scan"]!["evidence"]!.AsArray();
        Assert.Equal(15, raw.Count);
        Assert.All(raw, e => Assert.Equal("output_context", (string?)Assert.Single(e!["context"]!["operand_facts"]!.AsArray())!["kind"]));
        Assert.Equal(15, all.Length);
        Assert.Equal([2, 3, 4, 5], deferred.Select(e => (int)e!["line"]!).Order());
        Assert.All(deferred, e => Assert.Equal("razor_fixed_route_research", (string?)e!["value_hint"]!["reason"]));
        Assert.Equal(11, Entries("value").Length);
        var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--policy"] = "value", ["--selection"] = "policy",
            ["--source-root"] = repo.Root, ["--inventory"] = inventory });
        Assert.Equal(deferred.Select(e => (string)e!["review_id"]!).Order(),
            plan["deferred_review_ids"]!.AsObject().Select(p => p.Key).Order());
        Assert.Equal(11, plan["selected_review_ids"]!.AsArray().Count);
    }

    [Fact]
    public void CompleteRoutesWithDeclaredScalarValuesKeepTheirComprehensiveIds()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Views/_ViewImports.cshtml", "@using Shop.Models");
        repo.Write("Book.cs", """
            namespace Shop.Models;
            public partial record Book {
                public int Number { get; set; }
                public bool Available { get; set; }
                public string Title { get; set; }
                public int? Optional { get; set; }
            }
            """);
        repo.Write("Admin.cs", "namespace Admin.Models; public class Book { public string Number { get; set; } }");
        repo.Write("Views/List.cshtml", """
            @model Book
            <script>
            let a = '@Html.Raw(Url.Action("Show", "Books", new {id = Model.Number, tab = "preview"}))';
            let b = "@Html.Raw(Url.RouteUrl("books.detail", new { available = Model.Available }))";
            let c = '@Html.Raw(Url.Action("Show", "Books", new { id = Model.Title }))';
            let d = '@Html.Raw(Url.Action("Show", "Books", new { id = Model.Id }))';
            let e = '@Html.Raw(Url.Action("Show", "Books", new { id = Model.Optional }))';
            let f = '@Html.Raw(Url.RouteUrl("books", new { id = Model.Number, tab = Model.Title }))';
            let g = '@Html.Raw(Url.RouteUrl("books", new { id = Model.Number }))?more';
            let h = '@Html.Raw(Url.RouteUrl("books", new { id = Model.Number.ToString() }))';
            let i = '@Html.Raw(Url.RouteUrl("books", new { id = Model.Number }, "https", Model.Host))';
            let j = '@Html.Raw(Url.RouteUrl("books", new { area = Model.Number }))';
            let k = '@Html.Raw(Url.RouteUrl("books", new { id = Model.Number, flag = local }))';
            </script>
            """);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, inventory, false, null, null, null, out _);
        JsonNode?[] Entries(string selection) =>
            ReviewBundles.InventoryList(inventory, new(Selection: selection))["entries"]!.AsArray().ToArray();
        var all = Entries("comprehensive");
        var value = Entries("value");
        var deferred = Entries("deferred");
        Assert.Equal(11, all.Length);
        Assert.Equal([3, 4], deferred.Select(e => (int)e!["line"]!).Order());
        Assert.All(deferred, e => Assert.Equal("razor_scalar_route_research", (string?)e!["value_hint"]!["reason"]));
        Assert.Equal(9, value.Length);
        Assert.Equal(all.Select(e => (string)e!["review_id"]!).Order(),
            value.Concat(deferred).Select(e => (string)e!["review_id"]!).Order());
    }

    [Fact]
    public void UnresolvedOrShadowedRouteModelsStayInValue()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Site.csproj", "<Project />");
        repo.Write("Book.cs", "namespace Shop; public class Book { public int Number { get; set; } }");
        repo.Write("Other.cs", "namespace Admin; public class Book { public string Number { get; set; } }");
        const string view = """
            @model Book
            <script>let url = '@Html.Raw(Url.RouteUrl("books", new { id = Model.Number }))';</script>
            """;
        repo.Write("Missing.cshtml", view);
        repo.Write("Ambiguous.cshtml", "@using Shop\n@using Admin\n" + view);
        repo.Write("String.cshtml", "@using Admin\n" + view);
        repo.Write("Local.cshtml", "@using Shop\n@{ var Model = local; }\n" + view);
        repo.Write("Alias.cshtml", "@using Shop\n@using Book = Admin.Book\n" + view);
        repo.Write("Nested/App.csproj", "<Project />");
        repo.Write("Nested/Index.cshtml", "@using Shop\n" + view);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, inventory, false, null, null, null, out _);
        Assert.Empty(ReviewBundles.InventoryList(inventory, new(Selection: "deferred"))["entries"]!.AsArray());
        Assert.Equal(6, ReviewBundles.InventoryList(inventory, new(Selection: "value"))["entries"]!.AsArray().Count);
    }

    [Fact]
    public void LocalAndInheritedUrlReplacementsStayInValueWithinTheirOwnProject()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        const string view = """<script>let path = '@Html.Raw(Url.RouteUrl("Books"))';</script>""";
        repo.Write("Local.cshtml", "@{ var Url = Model.Custom; }\n" + view);
        repo.Write("Views/_ViewImports.cshtml", "@inject CustomHelper Url");
        repo.Write("Views/Books/Index.cshtml", view);
        repo.Write("Views/Nested/App.csproj", "<Project/>");
        repo.Write("Views/Nested/Index.cshtml", view);
        repo.Write("Other/App.csproj", "<Project/>");
        repo.Write("Other/Custom.cs", "class Custom : IUrlHelper { }");
        repo.Write("Other/Index.cshtml", view);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, inventory, false, null, null, null, out _);
        var deferred = ReviewBundles.InventoryList(inventory, new(Selection: "deferred"))["entries"]!.AsArray();
        Assert.Equal("Views/Nested/Index.cshtml", (string?)Assert.Single(deferred)!["path"]);
        Assert.Equal(3, ReviewBundles.InventoryList(inventory, new(Selection: "value"))["entries"]!.AsArray().Count);
    }

    [Fact]
    public void QuotedScriptProofRequiresAnUnambiguousDefaultEncoderAndACompleteOperand()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        const string encoder = "JavaScriptEncoder.Default.Encode(Model.Title)";
        const string view = "<script>let title = '@Html.Raw(" + encoder + ")';</script>";
        repo.Write("Views/_ViewImports.cshtml", "@using System.Text.Encodings.Web;");
        repo.Write("Views/Books/List.cshtml", view + Raw);
        repo.Write("Views/Books/Double.cshtml", view.Replace("'", "\""));
        repo.Write("Views/Books/Template.cshtml", view.Replace("'", "`"));
        repo.Write("Views/Books/Partial.cshtml", view.Replace("'@", "'prefix @"));
        repo.Write("Views/Books/Changed.cshtml", view.Replace(encoder, encoder + " + Model.Title"));
        repo.Write("Views/Books/Alias.cshtml", "@using JavaScriptEncoder = My.CustomEncoder\n" + view);
        repo.Write("Views/Books/Suffix.cshtml", view.Replace(")';", ")suffix';"));
        repo.Write("Views/Books/Unquoted.cshtml", view.Replace("'", ""));
        repo.Write("Views/Books/Shadow.cshtml", "@{ var JavaScriptEncoder = Model.Custom; }\n" + view);
        repo.Write("Views/Custom/_ViewImports.cshtml", "@inject CustomEncoder JavaScriptEncoder");
        repo.Write("Views/Custom/Page.cshtml", view);
        repo.Write("Views/Nested/App.csproj", "<Project/>");
        repo.Write("Views/Nested/Page.cshtml", view);
        repo.Write("Sibling/Page.cshtml", view);
        repo.Write("Sibling/Comment.cshtml", "@*\n@using System.Text.Encodings.Web\n*@\n" + view);
        var dir = Path.Combine(artifacts.Root, "inv");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var inventory = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "inventory.json")))!;
        var proofs = inventory["admission_audit"]!["closed_operands"]!.AsArray();
        Assert.Equal(2, proofs.Count);
        Assert.All(proofs, row =>
        {
            var proof = row!["operand_fact"]!;
            Assert.Equal(encoder, (string?)proof["value"]);
            Assert.Equal(Razor.ScriptStringProof, (string?)proof["remaining_checks"]![0]);
            Assert.Equal("Views/_ViewImports.cshtml", (string?)proof["remaining_checks"]![1]);
        });
        var paths = inventory["entries"]!.AsArray().Select(entry => (string)entry!["path"]!).Order().ToArray();
        Assert.Equal(["Sibling/Comment.cshtml", "Sibling/Page.cshtml", "Views/Books/Alias.cshtml", "Views/Books/Changed.cshtml",
            "Views/Books/List.cshtml", "Views/Books/Partial.cshtml", "Views/Books/Shadow.cshtml",
            "Views/Books/Suffix.cshtml", "Views/Books/Template.cshtml", "Views/Books/Unquoted.cshtml",
            "Views/Custom/Page.cshtml", "Views/Nested/Page.cshtml"], paths);
    }

    [Fact]
    public void EncodedListProofPreservesTheWholeProjectionAndInheritedBinding()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Views/_ViewImports.cshtml", "@using System.Text.Encodings.Web");
        repo.Write("Views/Home.cshtml", """
            @model Page
            @{
                var messages = new List<string>();
                var other = new List<string>();
                messages.Add(Model.Title);
            }
            <script asp-location="Footer">
                const heading = 'Résumé';
                const labels = { 'main': [
                    @Html.Raw(string.Join(", ", messages.Select(value => $" '{JavaScriptEncoder.Default.Encode(value)}' ")))
                ] };
                let more = [@Html.Raw(string.Join(",",other.Select(y=>$"'{JavaScriptEncoder.Default.Encode(y)}'")))];
            </script>
            """);
        string dir = Path.Combine(artifacts.Root, "inv");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var inventory = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "inventory.json")))!;
        Assert.Empty(inventory["entries"]!.AsArray());
        var proofs = inventory["admission_audit"]!["closed_operands"]!.AsArray();
        Assert.Equal(2, proofs.Count);
        byte[] bytes = File.ReadAllBytes(Path.Combine(repo.Root, "Views/Home.cshtml"));
        foreach (var row in proofs)
        {
            var fact = row!["operand_fact"]!;
            Assert.Equal(Razor.ScriptListProof, (string?)fact["remaining_checks"]![0]);
            Assert.Equal("Views/_ViewImports.cshtml", (string?)fact["remaining_checks"]![1]);
            int start = (int)fact["location"]!["start"]!["byte_offset"]!, end = (int)fact["location"]!["end"]!["byte_offset"]!;
            Assert.Equal(System.Text.Encoding.UTF8.GetString(bytes, start, end - start), (string?)fact["value"]);
            Assert.StartsWith("string.Join(", (string)fact["value"]!);
        }
    }

    private const string ListView = """
        @using System.Text.Encodings.Web
        @{ var labels = new List<string>(); }
        <script>const items = [@Html.Raw(string.Join(", ", labels.Select(x => $"'{JavaScriptEncoder.Default.Encode(x)}'")))];</script>
        """;

    [Theory]
    [InlineData("Encode(x)", "Encode(y)")]
    [InlineData("Encode(x)", "Encode(x) + x")]
    [InlineData("Default.Encode(x)", "Custom.Encode(x)")]
    [InlineData("'{JavaScriptEncoder.Default.Encode(x)}'", "{JavaScriptEncoder.Default.Encode(x)}")]
    [InlineData("Encode(x)}", "Encode(x)}{x}")]
    [InlineData("Join(\", \"", "Join(Model.Separator")]
    [InlineData("Join(\", \"", "Join(\"; \"")]
    [InlineData("labels.Select", "Model.Labels.Select")]
    [InlineData("labels.Select", "labels.AsEnumerable().Select")]
    [InlineData("Encode(x)}", "Encode(x).Trim()}")]
    [InlineData(")))]", ")) + labels.First())]")]
    [InlineData("];</script>", "]; @Model.Script</script>")]
    [InlineData("];</script>", "]; const broken = ;</script>")]
    [InlineData("labels.Select", "labels.Project")]
    [InlineData("new List<string>()", "LoadValues()")]
    [InlineData("new List<string>()", "new List<object>()")]
    [InlineData("new List<string>();", "new List<string>(); labels = other;")]
    [InlineData("= [@", "= [other, @")]
    [InlineData("];", ", other];")]
    [InlineData("= [@", "= other[@")]
    [InlineData("= [@", "= // [@")]
    [InlineData("= [@", "= /* [@")]
    [InlineData("= [@", "= '@")]
    [InlineData("<script>", "<script type=\"application/json\">")]
    [InlineData("@using System.Text.Encodings.Web", "@using A")]
    [InlineData("@using System.Text.Encodings.Web", "@using System.Text.Encodings.Web\n@using List = Other")]
    [InlineData("@{ var labels = new List<string>(); }", "@* @{ var labels = new List<string>(); } *@")]
    public void IncompleteListProofKeepsTheReview(string original, string replacement)
    {
        using var repo = new TestRepository();
        Assert.Contains(original, ListView);
        repo.Write("Page.cshtml", ListView.Replace(original, replacement, StringComparison.Ordinal));
        Assert.Single(Jobs(repo));
    }

    [Theory]
    [InlineData("class JavaScriptEncoder { }")]
    [InlineData("class List<T> { }")]
    [InlineData("static class Extensions { public static string[] Select(this List<string> values, Func<string,string> f) => values.ToArray(); }")]
    public void CustomListOrEncoderShadowsOnlyItsOwnProject(string alternate)
    {
        using var repo = new TestRepository();
        repo.Write("App.csproj", "<Project />");
        repo.Write("Page.cshtml", ListView);
        repo.Write("Other/App.csproj", "<Project />");
        repo.Write("Other/Page.cshtml", ListView);
        repo.Write("Other/Alternate.cs", alternate);
        var job = Assert.Single(Jobs(repo))!;
        Assert.Equal("Other/Page.cshtml", (string?)job["evidence"]![0]!["location"]!["path"]);
    }

    [Fact]
    public void AProjectTypeCanShadowTheImportedEncoder()
    {
        using var repo = new TestRepository();
        repo.Write("Encoder.cs", "class JavaScriptEncoder { }");
        repo.Write("Page.cshtml", """
            @using System.Text.Encodings.Web
            <script>const x = '@Html.Raw(JavaScriptEncoder.Default.Encode(Model.Name))';</script>
            """);
        Assert.Single(Jobs(repo));
    }

    [Fact]
    public void NearbyControlsDoNotBecomeEvidenceForAnotherOutput()
    {
        using var repo = new TestRepository();
        foreach (int distance in new[] { 0, 1, 8, 9, 20 })
        {
            string gap = " " + new string('\n', distance);
            repo.Write($"Encoder{distance}.cshtml", "📚" + Encoded + gap + Raw);
            repo.Write($"Literal{distance}.cshtml", "@Html.Raw(\"Books\")" + gap + Raw);
            repo.Write($"Json{distance}.cshtml", "<script>let book = @Html.Raw(Json.Serialize(Model.Title));</script>" + gap + Raw);
        }
        var jobs = Jobs(repo);
        Assert.Equal(25, jobs.Count);
        int plain = 0;
        foreach (var job in jobs)
        {
            var evidence = job!["evidence"]!.AsArray();
            var anchor = evidence[0]!;
            if ((string?)anchor["captures"]!["html"]!["text"] == "Model.Title")
            {
                plain++;
                Assert.Single(evidence);
                Assert.DoesNotContain("control-present", job["review_basis"]!.ToJsonString());
                Assert.DoesNotContain("Observed Validation", job["decision_facts"]!.ToJsonString());
                Assert.Contains("What produces", job["open_questions"]![0]!.GetValue<string>());
            }
            else
            {
                Assert.Equal(2, evidence.Count);
                Assert.Equal((string?)anchor["id"], (string?)evidence[1]!["related_evidence"]![0]);
                Assert.Contains("exact expression", job["decision_facts"]!["established"]!.ToJsonString());
            }
            Assert.Null(job["decision_facts"]!["effective_controls"]);
        }
        Assert.Equal(15, plain);
    }

    [Fact]
    public void ExactLinkRequiresTheSameOperandSiteAndContext()
    {
        using var repo = new TestRepository();
        repo.Write("View.cshtml", "Résumé 🌱 " + Encoded + Encoded);
        var evidence = repo.Scan()["evidence"]!.AsArray();
        var anchor = evidence.First(e => (string?)e!["kind"] == "sink")!.AsObject();
        var control = evidence.Single(e => (string?)e!["related_evidence"]?[0] == (string?)anchor["id"])!.AsObject();
        Assert.True(ReviewBundles.RazorControlFor(anchor, control, RazorPosition.Text));
        Assert.False(ReviewBundles.RazorControlFor(anchor, control, RazorPosition.Url));
        var next = evidence.Last(e => (string?)e!["kind"] == "sink")!.AsObject();
        Assert.False(ReviewBundles.RazorControlFor(next, control, RazorPosition.Text));
        control["related_evidence"]![0] = next["id"]!.DeepClone();
        Assert.False(ReviewBundles.RazorControlFor(next, control, RazorPosition.Text));
        control["location"] = next["location"]!.DeepClone();
        Assert.False(ReviewBundles.RazorControlFor(next, control, RazorPosition.Text));
    }

    [Theory]
    [InlineData("<p>{0}</p>", "entire value")]
    [InlineData("<h2 title=\"{0}\">", "quoted attribute")]
    [InlineData("<h2 title={0}>", "unquoted")]
    [InlineData("<a href=\"{0}\">", "scheme and destination")]
    [InlineData("<div style=\"{0}\">", "both contexts")]
    [InlineData("<script>let title = '{0}';</script>", "string delimiters")]
    [InlineData("<script>let title = `{0}`;</script>", "interpolation boundaries")]
    [InlineData("<script>let title = {0};</script>", "value shape")]
    public void RenderContextDrivesTheQuestion(string pattern, string fragment)
    {
        using var repo = new TestRepository();
        repo.Write("View.cshtml", pattern.Replace("{0}", Encoded));
        var job = Assert.Single(Jobs(repo))!;
        var question = (string?)job["review_basis"]!["security_question"];
        Assert.Contains(fragment, question);
        Assert.Equal(question, (string?)job["open_questions"]![0]);
        Assert.Equal(question, (string?)job["decision_facts"]!["unresolved"]![0]);
        if (pattern.Contains("<script>"))
            Assert.Contains("different output context", job["decision_facts"]!["established"]!.ToJsonString());
    }

    [Theory]
    [InlineData("<p title={0}>", "HtmlEncoder", "unquoted")]
    [InlineData("<script>let name = `{0}`;</script>", "JavaScriptEncoder", "template literal")]
    public void AmbiguousDelimitersDoNotEarnAMatchedControl(string format, string type, string expected)
    {
        using var repo = new TestRepository();
        repo.Write("Card.cshtml", format.Replace("{0}", Encoded.Replace("HtmlEncoder", type)));
        var job = Assert.Single(Jobs(repo))!;
        Assert.Contains(expected, (string?)job["title"]);
        var tags = job["evidence"]![1]!["tags"]!.AsArray().Select(t => (string?)t).ToArray();
        Assert.Contains("encoding-context-unresolved", tags);
        Assert.DoesNotContain("context-matched-encoder", tags);
    }

    [Fact]
    public void SerializationNeedsItsOwnContractAndShadowedHelpersRemainUnknown()
    {
        using var repo = new TestRepository();
        const string view = "<script>let item = @Html.Raw(Json.Serialize(Model.Title));</script>";
        repo.Write("Direct.cshtml", view);
        repo.Write("Custom.cshtml", "@inject CustomFormatter Json\n" + view);
        var jobs = Jobs(repo);
        Assert.Equal(2, jobs.Count);
        Assert.Contains(jobs, j => ((string?)j!["open_questions"]![0])!.Contains("serializer settings"));
        Assert.Contains(jobs, j => ((string?)j!["open_questions"]![0])!.Contains("value shape"));
    }

    [Theory]
    [InlineData("\"Art\"", true, true)]
    [InlineData("@\"This \"\"book\"\"\"", true, true)]
    [InlineData("(\"A\" + (\"B\" + \"C\"))", true, false)]
    [InlineData("\"A\" + Model.Title + \"C\"", false, false)]
    [InlineData("($\"{Model.Title}\")", false, false)]
    [InlineData("(\"A\"", false, false)]
    [InlineData("\"A\" +", false, false)]
    public void FixedStringProofConsumesEveryTerm(string text, bool fixedValue, bool literal)
    {
        Assert.Equal(fixedValue, RazorBindings.FixedStrings(text, out var single));
        Assert.Equal(literal, fixedValue && single);
    }

    [Fact]
    public void OnlyCompleteLiteralExpressionsCloseWithAnExactProof()
    {
        using var repo = new TestRepository();
        using var output = new TestRepository();
        repo.Write("Fixed.cshtml", """@Html.Raw(("Books" + " and " + @"Art"))""");
        repo.Write("Dynamic.cshtml", """@Html.Raw("Books " + Model.Title + " today")""");
        repo.Write("Variable.cshtml", """@Html.Raw(("Books " + Model.Title))""");
        repo.Write("Encoded.cshtml", Encoded);
        repo.Write("Script.cshtml", """<script>let name = @Html.Raw(("Books"));</script>""");
        repo.Write("Literal.cshtml", """@Html.Raw("Books")""");
        var dir = Path.Combine(output.Root, "inv");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "inventory.json")))!["admission_audit"]!;
        var fact = Assert.Single(audit["closed_operands"]!.AsArray())!["operand_fact"]!;
        Assert.Equal(Razor.FixedTextProof, (string?)fact["remaining_checks"]![0]);
        Assert.Equal("Fixed.cshtml", (string?)fact["location"]!["path"]);
        Assert.Equal("(\"Books\" + \" and \" + @\"Art\")", (string?)fact["value"]);
        foreach (string selection in new[] { "value", "comprehensive" })
        {
            var rows = ReviewBundles.InventoryList(dir, new(Selection: selection))["entries"]!.AsArray();
            Assert.Equal(["Dynamic.cshtml", "Encoded.cshtml", "Script.cshtml", "Variable.cshtml"],
                rows.Select(r => (string?)r!["path"]).Order().ToArray());
        }
    }

    [Fact]
    public void RepeatedModelReadsRetainSiteIdentityAndOnlyShareCompatibleSourceFacts()
    {
        using var repo = new TestRepository();
        using var output = new TestRepository();
        repo.Write("Book.cs", "class Book { public string Title { get; set; } public string Other { get; set; } }");
        repo.Write("View.cshtml", $"@model Book\n{Raw} {Raw}\n<h2 title=\"{Raw}\">\n@Html.Raw(Model.Other)\n{Encoded}");
        var jobs = Jobs(repo);
        Assert.Equal(5, jobs.Count);
        var titleReads = jobs.Where(j => (string?)j!["evidence"]![0]!["captures"]!["html"]!["text"] == "Model.Title").ToArray();
        Assert.Equal(3, titleReads.Length);
        foreach (var j in titleReads)
        {
            var facts = j!["facts"]!.AsArray();
            var sink = facts.Single(f => (string?)f!["role"] == "raw_output_sink")!;
            Assert.Equal((string?)j["anchor_evidence_ids"]![0], (string?)sink["evidence_id"]);
            Assert.Contains(facts, f => (string?)f!["role"] == "model_property" && ((string?)f["symbol"])!.StartsWith("Book.Title"));
        }
        string dir = Path.Combine(output.Root, "inv");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var groups = ReviewBundles.InventoryList(dir, new(Grouping: "implementation"))["groups"]!.AsArray();
        Assert.Equal(4, groups.Count);
        var pair = Assert.Single(groups, g => (int)g!["review_count"]! == 2)!;
        Assert.False((bool)pair["verified"]!);
        Assert.Equal(2, pair["review_ids"]!.AsArray().DistinctBy(v => (string?)v).Count());
    }

    [Fact]
    public void AmbiguousOrUnrelatedDeclarationsCannotSupplySharedModelFacts()
    {
        using var repo = new TestRepository();
        repo.Write("Book.cs", "namespace Books { class Book { public string Title { get; set; } } }");
        repo.Write("Other.cs", "namespace Other { class Book { public string Title { get; set; } } }");
        repo.Write("One.cshtml", "@model Book\n" + Raw);
        repo.Write("Two.cshtml", "@model Movie\n" + Raw);
        Assert.All(Jobs(repo), j => Assert.DoesNotContain(j!["facts"]!.AsArray(), f => (string?)f!["role"] == "model_property"));
    }
}
