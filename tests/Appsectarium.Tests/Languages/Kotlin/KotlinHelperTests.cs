using Appsectarium.Testing;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinHelperTests
{
    private const string Caller = "app/src/main/kotlin/Cards.kt";
    private const string Helpers = "app/src/main/kotlin/Labels.kt";

    private static KotlinEvidenceContext Caption(string helper, string expression, bool selected = false,
        string local = "", string helperPath = Helpers)
    {
        using var repo = new TestRepository();
        repo.Write(helperPath, "package labels\n" + helper);
        repo.Write(Caller, $$"""
            package cards
            import labels.label as caption
            import io.ktor.server.application.Application
            import io.ktor.server.response.respondText
            import io.ktor.server.routing.routing
            import io.ktor.server.routing.get
            import io.ktor.http.ContentType

            fun Application.cards(suffix: String) {
                routing {
                    get("/cards") {
                        {{local}}
                        call.respondText({{expression}}, ContentType.Text.Html)
                    }
                }
            }
            """);
        var scope = selected ? ChangeRequest.Read(repo.Repository, null,
            repo.Write("selected.txt", Caller + "\n"), null, false, "files", "full") : null;
        return Assert.Single(repo.Evidence(scope, workers: 2).Evidence.OfType<KotlinEvidence>(),
            item => item.RuleId == "kotlin-ktor-html-output").Context;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoCallsKeepSeparateArgumentsThroughACopy(bool selected)
    {
        var context = Caption("""
            fun label(title: String): String {
                val copy = title
                return "card-$copy"
            }
            """, """caption("A") + "/" + caption(title = "B")""", selected);
        var literal = context.Literals!["content"];
        Assert.Equal(new StringLiteral("card-A/card-B"), literal.Value);
        var definitions = context.OperandFacts!.Where(f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal([("copy", Helpers, 3), ("label", Helpers, 2)],
            definitions.Select(f => (f.Value, f.Location.Path, f.Location.Start.Line)));
    }

    [Fact]
    public void DirectReturnUsesTheCorrectCallerBinding()
    {
        var context = Caption("fun label(color: String, title: String): String = title",
            """caption(title = color, color = "unused")""", local: """val color = "A" """);
        Assert.Equal(new StringLiteral("A"), context.Literals!["content"].Value);
        Assert.Contains(context.OperandFacts!, f => f.Value == "color" && f.Location.Path == Caller && f.Location.Start.Line == 12);
    }

    [Fact]
    public void InferredTemplateUsesTheDefaultOnlyWhereOmitted()
    {
        var context = Caption("""
            private const val STYLE = "plain"
            fun label(title: String, color: String = STYLE) = "$color $title"
            """, """caption("A") + "/" + caption(color = "red", title = "B")""",
            local: """val STYLE = "caller" """);
        Assert.Equal(new StringLiteral("plain A/red B"), context.Literals!["content"].Value);
        Assert.Contains(context.OperandFacts!, f => f.Value == "STYLE" && f.Location.Path == Helpers && f.Location.Start.Line == 2);
    }

    [Fact]
    public void UnknownArgumentRetainsOnlyTheFixedPartsAndCallerReference()
    {
        var context = Caption("""fun label(title: String): String = "card-$title!" """, "caption(suffix)");
        var literal = context.Literals!["content"];
        Assert.Equal("partial", literal.State);
        Assert.Null(literal.Value);
        Assert.Equal(["card-", "!"], literal.ConstantFragments!);
        Assert.Contains("suffix", literal.References!);
    }

    [Theory]
    [InlineData("fun label(title: String): String = label(title)")]
    [InlineData("fun label(title: String): String { val unused = label(title); return \"fixed\" }")]
    [InlineData("fun label(title: String): String = title\nfun label(title: Int): String = \"other\"")]
    [InlineData("private fun label(title: String): String = title")]
    [InlineData("fun label(title: String): String { var copy = title; return copy }")]
    [InlineData("fun label(title: String): String = title.uppercase()")]
    public void UnsupportedHelperHasNoResult(string helper)
    {
        var context = Caption(helper, """caption("A")""");
        Assert.Equal("unknown", context.Literals!["content"].State);
    }

    [Fact]
    public void MemberDispatchCannotReuseATopLevelResult()
    {
        var context = Caption("""
            fun label(title: String): String = title
            open class Labels {
                open fun label(title: String): String = "member"
            }
            """, """labels.Labels().label("A")""");
        Assert.Null(context.Literals!["content"].Value);
    }

    [Fact]
    public void UnknownSecondCallDoesNotReuseTheFirstValue()
    {
        var context = Caption("fun label(title: String): String = title", """caption("A") + caption(suffix)""");
        var literal = context.Literals!["content"];
        Assert.Equal("partial", literal.State);
        Assert.Equal(["A"], literal.ConstantFragments!);
        Assert.Contains("suffix", literal.References!);
    }

    [Fact]
    public void AShadowedImportOrAnUnrelatedModuleCannotProvideAResult()
    {
        const string helper = "fun label(title: String): String = title";
        Assert.Null(Caption(helper, """caption("A")""",
            local: """val caption = { _: String -> "local" }""").Literals!["content"].Value);
        Assert.Null(Caption(helper, """caption("A")""",
            helperPath: "sibling/src/main/kotlin/Labels.kt").Literals!["content"].Value);
    }
}
