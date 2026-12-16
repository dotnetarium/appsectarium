using Appsectarium.Testing;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinLiteralTests
{
    private static KotlinEvidenceContext Caption(string expression, string declaration = "", bool companion = false,
        string after = "")
    {
        using var source = new TestRepository();
        string constant = companion ? "class Cards {\n    companion object {\n        const val STYLE = \"plain\"\n    }" :
            "const val STYLE = \"plain\"";
        source.Write("Cards.kt", $$"""
            import io.ktor.server.application.Application
            import io.ktor.server.response.respondText
            import io.ktor.server.routing.routing
            import io.ktor.server.routing.get
            import io.ktor.http.ContentType

            {{constant}}
            fun Application.cards(suffix: String, flag: Boolean) {
                routing {
                    get("/cards") {
                        {{declaration}}
                        call.respondText({{expression}}, ContentType.Text.Html)
                        {{after}}
                    }
                }
            }
            """ + (companion ? "\n}" : ""));
        return Assert.Single(source.Evidence().Evidence.OfType<KotlinEvidence>(),
            e => e.RuleId == "kotlin-ktor-html-output").Context;
    }

    [Theory]
    [InlineData("\"card-\" + STYLE")]
    [InlineData("\"card-$STYLE\"")]
    [InlineData("\"card-${STYLE}\"")]
    [InlineData("\"\"\"card-$STYLE\"\"\"")]
    public void EquivalentExpressionsReferToTheSameConstant(string expression)
    {
        var context = Caption(expression);
        var literal = context.Literals!["content"];
        Assert.Equal("known", literal.State);
        Assert.Equal(new StringLiteral("card-plain"), literal.Value);
        Assert.Equal(["STYLE"], literal.References!);
        Assert.Null(literal.ConstantFragments);
        AssertDefinition(context, 7);
    }

    [Fact]
    public void CompanionConstantRemainsVisibleInTemplates()
    {
        var context = Caption("\"card-$STYLE\"", companion: true);
        Assert.Equal(new StringLiteral("card-plain"), context.Literals!["content"].Value);
        AssertDefinition(context, 9);
    }

    [Fact]
    public void LocalDeclarationShadowsConstant()
    {
        var context = Caption("\"card-${STYLE}!\"", "val STYLE = \"local\"");
        var literal = context.Literals!["content"];
        Assert.Equal(new StringLiteral("card-local!"), literal.Value);
        Assert.Equal(["STYLE"], literal.References!);
        AssertDefinition(context, 11);
    }

    private static void AssertDefinition(KotlinEvidenceContext context, int line)
    {
        var fact = Assert.Single(context.OperandFacts!, f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal("STYLE", fact.Value);
        Assert.Equal("Cards.kt", fact.Location.Path);
        Assert.Equal(line, fact.Location.Start.Line);
    }

    [Fact]
    public void EscapedDollarIsText()
    {
        var literal = Caption("\"card-\\$STYLE\"").Literals!["content"];
        Assert.Equal(new StringLiteral("card-$STYLE"), literal.Value);
        Assert.Null(literal.References);
    }

    [Theory]
    [InlineData("\"card-\" + suffix")]
    [InlineData("\"card-$suffix\"")]
    [InlineData("\"card-${suffix}\"")]
    public void UnresolvedParameterLeavesOnlyThePrefix(string expression)
    {
        var literal = Caption(expression).Literals!["content"];
        Assert.Equal("partial", literal.State);
        Assert.Null(literal.Value);
        Assert.Equal(["card-"], literal.ConstantFragments!);
        Assert.Equal(["suffix"], literal.References!);
    }

    [Fact]
    public void MutableLocalDoesNotFallBackToConstant()
    {
        var literal = Caption("\"card-$STYLE!\"", "var STYLE = \"local\"; STYLE = suffix").Literals!["content"];
        Assert.Null(literal.Value);
        Assert.Equal(["card-", "!"], literal.ConstantFragments!);
        Assert.Equal(["STYLE"], literal.References!);
    }

    [Fact]
    public void NestedRepeatedNamesKeepOneDefinitionPerBinding()
    {
        var context = Caption("\"$label/$label\"", "val label = (\"card-\" + STYLE)");
        var literal = context.Literals!["content"];
        Assert.Equal(new StringLiteral("card-plain/card-plain"), literal.Value);
        Assert.Equal(["label", "STYLE"], literal.References!);
        var definitions = context.OperandFacts!.Where(f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal([("STYLE", 7), ("label", 11)], definitions.Select(f => (f.Value, f.Location.Start.Line)));
    }

    [Theory]
    [InlineData("\"\\u2605\\n\\\\n-$STYLE\"", "★\n\\n-plain")]
    [InlineData("\"\"\"\\n-$STYLE\"\"\"", "\\n-plain")]
    [InlineData("\"\"", "")]
    public void EscapesAreDecodedOnceAndOnlyInOrdinaryStrings(string expression, string expected)
    {
        Assert.Equal(new StringLiteral(expected), Caption(expression).Literals!["content"].Value);
    }

    [Theory]
    [InlineData("\"\"\"\\$STYLE\"\"\"")]
    [InlineData("\"${1 + 2}\"")]
    [InlineData("\"$suffix\"")]
    public void UnsupportedOrUnresolvedSubstitutionsDoNotInventText(string expression)
    {
        var literal = Caption(expression).Literals!["content"];
        Assert.Equal("unknown", literal.State);
        Assert.Null(literal.Value);
    }

    [Fact]
    public void EqualBranchesAgreeEvenWhenOneUsesALocal()
    {
        var context = Caption("if (flag) { color } else \"bl\" + \"ue\"", "val color = \"blue\"");
        var literal = context.Literals!["content"];
        Assert.Equal(new StringLiteral("blue"), literal.Value);
        Assert.Equal(["color"], literal.References!);
        var definition = Assert.Single(context.OperandFacts!, f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal(11, definition.Location.Start.Line);
    }

    [Theory]
    [InlineData("true", "red")]
    [InlineData("false", "blue")]
    public void KnownConditionSelectsOnlyOneValue(string condition, string expected)
    {
        var context = Caption("if (choose) \"red\" else \"blue\"", "val choose = " + condition);
        Assert.Equal(new StringLiteral(expected), context.Literals!["content"].Value);
        Assert.DoesNotContain(context.OperandFacts!, f => f.Role == "content_alternative");
    }

    [Fact]
    public void KnownConditionSkipsAnUnsupportedBlock()
    {
        var context = Caption("if (true) \"blue\" else { println(suffix); suffix }");
        Assert.Equal(new StringLiteral("blue"), context.Literals!["content"].Value);
    }

    [Fact]
    public void DifferentBranchesStaySeparateWithTheirLocations()
    {
        var context = Caption("choice", "val choice = if (flag) \"red\"\nelse \"blue\"");
        var literal = context.Literals!["content"];
        Assert.Equal("unknown", literal.State);
        Assert.Null(literal.Value);
        Assert.Null(literal.ConstantFragments);
        Assert.Equal(["choice", "flag"], literal.References!);
        var alternatives = context.OperandFacts!.Where(f => f.Role == "content_alternative");
        Assert.Equal([("red", 11), ("blue", 12)], alternatives.Select(f => (f.Value, f.Location.Start.Line)));
    }

    [Fact]
    public void UnresolvedBranchCannotSupplyACommonFragment()
    {
        var context = Caption("\"card-$choice\"", "val choice = if (flag) \"blue\" else suffix");
        var literal = context.Literals!["content"];
        Assert.Null(literal.Value);
        Assert.Equal(["card-"], literal.ConstantFragments!);
        Assert.Equal(["choice", "flag", "suffix"], literal.References!);
        Assert.DoesNotContain(context.OperandFacts!, f => f.Role == "content_alternative");
    }

    [Fact]
    public void SnapshotUsesTheValueAtTheCopy()
    {
        const string declarations = """
            var title = "A"
            val copy = title
            title = "B"
            """;
        var context = Caption("copy", declarations);
        var literal = context.Literals!["content"];
        Assert.Equal(new StringLiteral("A"), literal.Value);
        Assert.Equal(["copy", "title"], literal.References!);
        var definitions = context.OperandFacts!.Where(f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal([("title", 11), ("copy", 12)], definitions.Select(f => (f.Value, f.Location.Start.Line)));
        Assert.Null(Caption("title", declarations).Literals!["content"].Value);
    }

    [Theory]
    [InlineData("title = suffix")]
    [InlineData("title += suffix")]
    [InlineData("if (flag) title = suffix")]
    [InlineData("run { title = suffix }")]
    public void PossibleWritePreventsUsingTheInitializer(string write)
    {
        var context = Caption("copy", "var title = \"A\"\n" + write + "\nval copy = title");
        Assert.Null(context.Literals!["content"].Value);
    }

    [Fact]
    public void LaterWriteCanReachTheNextIterationUnlessTheDeclarationRunsAgain()
    {
        const string after = "title = suffix\n}";
        var outer = Caption("title", "var title = \"A\"\nfor (index in 1..2) {", after: after);
        Assert.Null(outer.Literals!["content"].Value);
        var inner = Caption("title", "for (index in 1..2) {\nvar title = \"A\"", after: after);
        Assert.Equal(new StringLiteral("A"), inner.Literals!["content"].Value);
    }

    [Fact]
    public void WriteToShadowedNameLeavesOuterValueIntact()
    {
        var context = Caption("title", """
            var title = "outer"
            if (flag) {
                var title = "inner"
                title = suffix
            }
            """);
        Assert.Equal(new StringLiteral("outer"), context.Literals!["content"].Value);
        Assert.Equal(11, Assert.Single(context.OperandFacts!, f => f.Role == "content").Location.Start.Line);
    }

    [Fact]
    public void LabeledReturnEndsOnlyTheCurrentCallback()
    {
        var caller = Caption("\"blue\"", "listOf(1).forEach { return@forEach }");
        Assert.Equal(new Reachability("reachable"), caller.Reachability);
        var callback = Caption("\"blue\"", "return@get");
        Assert.Equal(new Reachability("unreachable", "after_return"), callback.Reachability);
    }

    [Fact]
    public void RepeatedExpansionStopsAtTheWorkLimit()
    {
        var expression = "\"" + string.Concat(Enumerable.Repeat("$STYLE", 300)) + "\"";
        var literal = Caption(expression).Literals!["content"];
        Assert.Equal("unknown", literal.State);
        Assert.Null(literal.Value);
    }
}
