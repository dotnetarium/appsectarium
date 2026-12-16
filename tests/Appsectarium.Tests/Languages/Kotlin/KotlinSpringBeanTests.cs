using System.Text;
using AstGrep;
using Appsectarium.Testing;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinSpringBeanTests
{
    private const string Labels = """
        package names
        private const val STYLE = "plain"
        const val CARD = "card-$STYLE"
        """;

    private const string Formats = """
        package cards
        import names.CARD
        import org.springframework.context.annotation.Bean
        import org.springframework.context.annotation.Configuration
        import org.springframework.context.annotation.Primary
        import org.springframework.context.annotation.Profile

        interface Formatter
        @Configuration(proxyBeanMethods = false)
        class Formats {
            @Bean(name = [CARD, "simple"])
            fun plain(): Formatter = object : Formatter {}
            @Primary @Bean
            fun bold(): Formatter = object : Formatter {}
        }
        """;

    private static KotlinDocument.SpringInjection? Resolve(string qualifier, string formats = Formats,
        string type = "cards.Formatter", string extra = "", string module = "app", bool nested = false)
    {
        static (KotlinDocument Document, SyntaxTree Tree) Parse(string path, string code)
        {
            var source = new SourceText(path, Encoding.UTF8.GetBytes(code));
            var tree = new SyntaxTree(Language.Kotlin, source.Bytes);
            return (new KotlinDocument(source, tree), tree);
        }

        string declaration = $"class Card({qualifier} val formatter: {type})";
        if (nested) declaration = "object Nested {\nconst val TITLE = \"member\"\n" + declaration + "\n}";
        var (card, tree) = Parse("app/src/main/kotlin/Card.kt", $$"""
            package display
            import names.CARD as TITLE
            import org.springframework.beans.factory.annotation.Qualifier
            {{extra}}
            {{declaration}}
            """);
        KotlinDocument.BindDeclarations([card, Parse("app/src/main/kotlin/Labels.kt", Labels).Document,
            Parse(module + "/src/main/kotlin/Formats.kt", formats).Document]);
        int parameter = Assert.Single(Enumerable.Range(0, tree.Count), n => tree.KindName(n) == "class_parameter");
        return card.ResolveSpringBean(parameter);
    }

    [Fact]
    public void ConstantNameAndAliasSelectTheSameFactory()
    {
        var named = Assert.IsType<KotlinDocument.SpringInjection>(Resolve("@param:Qualifier(TITLE)"));
        Assert.Equal(new StringLiteral("card-plain"), named.Qualifier.Value);
        Assert.Equal([("STYLE", 2), ("CARD", 3)], named.Definitions.Select(f => (f.Value, f.Location.Start.Line)));
        Assert.All(named.Definitions, f => Assert.Equal("app/src/main/kotlin/Labels.kt", f.Location.Path));
        var factory = Assert.IsType<KotlinDocument.SpringBean>(named.Candidate);
        Assert.Equal("app/src/main/kotlin/Formats.kt", factory.Location.Path);
        Assert.Equal(11, factory.Location.Start.Line);
        Assert.Equal(factory.Location, Resolve("@Qualifier(value = \"simple\")")?.Candidate?.Location);
    }

    [Theory]
    [InlineData("@Bean(\"card-plain\", \"simple\")")]
    [InlineData("@Bean(value = [\"card-plain\", \"simple\"])")]
    [InlineData("@Bean(name = [\"simple\", \"simple\"])")]
    public void OtherSupportedNameFormsSelectOneDeclaration(string annotation)
    {
        string formats = Formats.Replace("@Bean(name = [CARD, \"simple\"])", annotation);
        Assert.NotNull(Resolve("@Qualifier(\"simple\")", formats)?.Candidate);
    }

    [Fact]
    public void ExplicitNamesReplaceTheFactoryNameAndPrimaryDoesNotSupplyAQualifier()
    {
        Assert.Null(Resolve("@Qualifier(\"plain\")")?.Candidate);
        Assert.NotNull(Resolve("@Qualifier(\"bold\")")?.Candidate);
        Assert.Null(Resolve(""));
        Assert.Null(Resolve("@field:Qualifier(\"simple\")"));
    }

    [Theory]
    [InlineData("@Configuration", "@Profile(\"prod\") @Configuration")]
    [InlineData("@Bean(name", "@Profile(\"prod\") @Bean(name")]
    [InlineData("@Primary @Bean", "@Bean(\"simple\")")]
    [InlineData("@Primary @Bean", "@Profile(\"prod\") @Bean(\"simple\")")]
    public void DuplicateOrConditionalNamesKeepOnlyTheQualifier(string from, string to)
    {
        var injection = Assert.IsType<KotlinDocument.SpringInjection>(
            Resolve("@Qualifier(\"simple\")", Formats.Replace(from, to)));
        Assert.Equal(new StringLiteral("simple"), injection.Qualifier.Value);
        Assert.Null(injection.Candidate);
    }

    [Fact]
    public void TypeAndModuleMustMatch()
    {
        Assert.Null(Resolve("@Qualifier(\"simple\")", type: "other.Formatter")?.Candidate);
        Assert.Null(Resolve("@Qualifier(\"simple\")", module: "sibling")?.Candidate);
        Assert.NotNull(Resolve("@Qualifier(\"simple\")", type: "Local",
            extra: "import cards.Formatter as Local")?.Candidate);
    }

    [Fact]
    public void SelectedFileAndFullProjectReportTheSameQualifierAndBean()
    {
        using var source = new TestRepository();
        source.Write("Labels.kt", Labels);
        source.Write("Clients.kt", """
            import names.CARD
            import org.springframework.context.annotation.Bean
            import org.springframework.context.annotation.Configuration
            import org.springframework.web.reactive.function.client.WebClient
            @Configuration
            class Clients {
                @Bean(name = [CARD, "simple"])
                fun plain(): WebClient = WebClient.builder().build()
            }
            """);
        source.Write("Display.kt", """
            import names.CARD as TITLE
            import org.springframework.beans.factory.annotation.Qualifier
            import org.springframework.web.reactive.function.client.WebClient
            class Display(@param:Qualifier(TITLE) val client: WebClient) {
                fun cards() = client.get().uri("/cards").retrieve().bodyToMono(String::class.java)
            }
            """);
        var scope = ChangeRequest.Read(source.Repository, null,
            source.Write("selected.txt", "Display.kt\n"), null, false, "files", "full");
        foreach (var report in new[] { source.Evidence(), source.Evidence(scope, workers: 2) })
        {
            var item = Assert.Single(report.Evidence.OfType<KotlinEvidence>(), e => e.RuleId == "kotlin-webclient-uri");
            var facts = item.Context.OperandFacts!;
            Assert.Contains(facts, f => f.Role == "kotlin_spring_qualifier" && f.Value == "card-plain" &&
                f.Location.Path == "Display.kt" && f.Location.Start.Line == 4);
            Assert.Contains(facts, f => f.Value == "CARD" && f.Location.Path == "Labels.kt" && f.Location.Start.Line == 3);
            Assert.Contains(facts, f => f.Location.Path == "Clients.kt" && f.Location.Start.Line == 7);
        }
    }

    [Fact]
    public void ExplicitImportWinsOverTopLevelNameButNotAnEnclosingMember()
    {
        var imported = Assert.IsType<KotlinDocument.SpringInjection>(
            Resolve("@Qualifier(TITLE)", extra: "private const val TITLE = \"local\""));
        Assert.Equal(new StringLiteral("card-plain"), imported.Qualifier.Value);
        Assert.NotNull(imported.Candidate);
        var injection = Assert.IsType<KotlinDocument.SpringInjection>(
            Resolve("@Qualifier(TITLE)", nested: true));
        Assert.Equal(new StringLiteral("member"), injection.Qualifier.Value);
        Assert.Equal("app/src/main/kotlin/Card.kt", Assert.Single(injection.Definitions).Location.Path);
        Assert.Null(injection.Candidate);
    }
}
