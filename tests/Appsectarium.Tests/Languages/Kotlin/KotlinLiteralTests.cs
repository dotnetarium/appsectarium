using Appsectarium.Testing;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinLiteralTests
{
    private static KotlinEvidenceContext Caption(string expression, string declaration = "", bool companion = false)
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
            fun Application.cards(suffix: String) {
                routing {
                    get("/cards") {
                        {{declaration}}
                        call.respondText({{expression}}, ContentType.Text.Html)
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
    public void RepeatedExpansionStopsAtTheWorkLimit()
    {
        var expression = "\"" + string.Concat(Enumerable.Repeat("$STYLE", 300)) + "\"";
        var literal = Caption(expression).Literals!["content"];
        Assert.Equal("unknown", literal.State);
        Assert.Null(literal.Value);
    }
}
