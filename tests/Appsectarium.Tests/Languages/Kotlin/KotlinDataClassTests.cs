using Appsectarium.Testing;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinDataClassTests
{
    private const string Model = "app/src/main/kotlin/Card.kt";
    private const string Caller = "app/src/main/kotlin/Display.kt";
    private const string Card = """
        package model
        data class Card(
            val title: String,
            val color: String = "blue"
        ) {
            val caption get() = "$color $title"
            val heading get() = this.title
        }
        """;

    private const string Copies = """
        val first = Label(color = "red", title = "A")
        val second = first.copy(title = "B")
        val third = second.copy(color = "green")
        """;

    private static KotlinEvidenceContext Read(string expression, string locals = Copies, string model = Card,
        bool selected = false, string path = Model, bool duplicate = false)
    {
        using var repo = new TestRepository();
        repo.Write(path, model);
        if (duplicate) repo.Write("app/src/main/kotlin/Other.kt", model);
        repo.Write(Caller, $$"""
            package cards
            import model.Card as Label
            import io.ktor.server.application.Application
            import io.ktor.server.response.respondText
            import io.ktor.server.routing.routing
            import io.ktor.server.routing.get
            import io.ktor.http.ContentType

            fun Application.display(input: String) {
                routing {
                    get("/cards") {
                        {{locals}}
                        call.respondText({{expression}}, ContentType.Text.Html)
                    }
                }
            }
            """);
        var changes = selected ? ChangeRequest.Read(repo.Repository, null,
            repo.Write("selected.txt", Caller + "\n"), null, false, "files", "full") : null;
        return Assert.Single(repo.Evidence(changes, workers: 2).Evidence.OfType<KotlinEvidence>(),
            e => e.RuleId == "kotlin-ktor-html-output").Context;
    }

    [Theory]
    [InlineData("first.title", "A")]
    [InlineData("second.title", "B")]
    [InlineData("second.color", "red")]
    [InlineData("third.title", "B")]
    [InlineData("third.heading", "B")]
    [InlineData("first.caption", "red A")]
    [InlineData("second.caption", "red B")]
    [InlineData("third.caption", "green B")]
    [InlineData("second.copy().caption", "red B")]
    [InlineData("second.copy(\"C\").caption", "red C")]
    [InlineData("Label(\"D\").copy(title = \"E\").caption", "blue E")]
    public void EachCopyKeepsItsOwnProperties(string expression, string expected)
    {
        Assert.Equal(new StringLiteral(expected), Read(expression).Literals!["content"].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetterUsesTheModelDeclarationsAndTheRightReceiver(bool selected)
    {
        var context = Read("""first.caption + "/" + alias.caption""", """
            val color = "unrelated"
            val first = Label("A")
            val other = Label("B", "red")
            val alias = other
            """, selected: selected);
        Assert.Equal(new StringLiteral("blue A/red B"), context.Literals!["content"].Value);
        var definitions = context.OperandFacts!.Where(f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal([("title", Model, 3), ("color", Model, 4), ("caption", Model, 6)],
            definitions.OrderBy(f => f.Location.Start.Line).Select(f => (f.Value, f.Location.Path, f.Location.Start.Line)));
    }

    [Fact]
    public void CopyReadsItsArgumentsInTheCaller()
    {
        var context = Read("first.copy(title = first.title + title).caption", """
            val title = "B"
            val first = Label("A", "red")
            """);
        Assert.Equal(new StringLiteral("red AB"), context.Literals!["content"].Value);
    }

    [Fact]
    public void ExtensionPropertyCannotReplaceAGetterOnTheCard()
    {
        var model = Card.Replace("this.title", "this.title\n    val String.heading get() = \"other\"");
        Assert.Equal(new StringLiteral("A"), Read("first.heading", model: model).Literals!["content"].Value);
    }

    [Fact]
    public void UnknownReplacementDoesNotDiscardTheKnownColor()
    {
        var literal = Read("first.copy(title = input).caption").Literals!["content"];
        Assert.Equal("partial", literal.State);
        Assert.Null(literal.Value);
        Assert.Equal(["red", " "], literal.ConstantFragments!);
        Assert.Contains("input", literal.References!);
    }

    [Fact]
    public void ReceiverAndTypeMustBeKnown()
    {
        Assert.Null(Read("first.title", duplicate: true).Literals!["content"].Value);
        Assert.Null(Read("first.title", path: "other/src/main/kotlin/Card.kt").Literals!["content"].Value);
        Assert.Null(Read("first.title", model: Card.Replace("data class", "class")).Literals!["content"].Value);
        Assert.Null(Read("first.title", model: Card.Replace("data class", "private data class")).Literals!["content"].Value);
        Assert.Null(Read("first.title", "val Label = other(); val first = Label(\"A\")").Literals!["content"].Value);
        Assert.Null(Read("first.title", model: Card.Replace("val title", "var title")).Literals!["content"].Value);
        Assert.Null(Read("first.title", "val first = other()").Literals!["content"].Value);
        Assert.Null(Read("first.title", "var first = Label(\"A\"); first = Label(\"B\")").Literals!["content"].Value);
    }

    [Fact]
    public void UnsupportedGetterAndCustomCopyDoNotBorrowStoredValues()
    {
        Assert.Null(Read("first.heading", model: Card.Replace("this.title", "title.uppercase()")).Literals!["content"].Value);
        Assert.Null(Read("first.copy().title", model: Card.Replace("val heading", "fun copy() = Card(\"other\")\n    val heading"))
            .Literals!["content"].Value);
        Assert.Null(Read("first.copy(unknown = \"X\").title").Literals!["content"].Value);
    }
}
