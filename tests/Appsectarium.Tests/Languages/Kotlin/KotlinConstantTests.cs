using Appsectarium.Testing;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinConstantTests
{
    private const string Root = "app/src/main/kotlin/";
    private const string Caller = Root + "cards/Display.kt";
    private const string DefaultLabels = Root + "cards/Labels.kt";
    private const string AlternateLabels = Root + "alternate/Labels.kt";

    private static void WriteCards(TestRepository repo, string expression, string imports = "", string local = "",
        string caller = Caller)
    {
        repo.Write(caller, $$"""
            package cards
            import io.ktor.server.application.Application
            import io.ktor.server.response.respondText
            import io.ktor.server.routing.routing
            import io.ktor.server.routing.get
            import io.ktor.http.ContentType
            {{imports}}

            fun Application.cards(suffix: String) {
                routing {
                    get("/cards") {
                        {{local}}
                        call.respondText({{expression}}, ContentType.Text.Html)
                    }
                }
            }
            """);
    }

    private static KotlinEvidenceContext Caption(TestRepository repo, bool selected = false, string caller = Caller)
    {
        var scope = selected ? ChangeRequest.Read(repo.Repository, null,
            repo.Write("selected.txt", caller + "\n"), null, false, "files", "full") : null;
        var report = repo.Evidence(scope, workers: 2);
        return Assert.Single(report.Evidence.OfType<KotlinEvidence>(),
            e => e.RuleId == "kotlin-ktor-html-output").Context;
    }

    private static void AssertText(KotlinEvidenceContext context, string expected,
        params (string Name, string Path, int Line)[] locations)
    {
        var literal = context.Literals!["content"];
        Assert.Equal(new StringLiteral(expected), literal.Value);
        var definitions = context.OperandFacts!.Where(f => f.Role == "content" && f.Kind == "semantic_definition");
        Assert.Equal(locations, definitions.Select(f => (f.Value, f.Location.Path, f.Location.Start.Line)));
    }

    [Theory]
    [InlineData("Labels.CARD", "plain", DefaultLabels)]
    [InlineData("alternate.Labels.CARD", "bold", AlternateLabels)]
    [InlineData("Other.CARD", "bold", AlternateLabels)]
    [InlineData("AltCard", "bold", AlternateLabels)]
    [InlineData("\"$AltCard\"", "bold", AlternateLabels)]
    public void AliasOrQualifierSelectsOneOwnerInFullAndSelectedRuns(string expression, string text, string path)
    {
        using var repo = new TestRepository();
        repo.Write(DefaultLabels, "package cards\nobject Labels {\nconst val CARD = \"plain\"\n}");
        repo.Write(AlternateLabels, "package alternate\ninternal object Labels {\nconst val CARD = \"bold\"\n}");
        WriteCards(repo, expression, "import alternate.Labels as Other\nimport alternate.Labels.CARD as AltCard");
        AssertText(Caption(repo), text, ("CARD", path, 3));
        AssertText(Caption(repo, selected: true), text, ("CARD", path, 3));
    }

    [Fact]
    public void EvaluationUsesTheDeclaringFilesImportsAndPrivateConstants()
    {
        using var repo = new TestRepository();
        const string style = Root + "themes/Styles.kt";
        repo.Write(style, "package themes\ninternal const val STYLE = \"bold\"");
        repo.Write(AlternateLabels, """
            package alternate
            import themes.STYLE as COLOR
            private const val PREFIX = "card-"
            class Labels {
                companion object {
                    const val CARD = "$PREFIX$COLOR"
                }
            }
            """);
        WriteCards(repo, "Other.CARD", "import alternate.Labels as Other", "val COLOR = \"local\"");
        AssertText(Caption(repo, selected: true), "card-bold",
            ("PREFIX", AlternateLabels, 3), ("STYLE", style, 2), ("CARD", AlternateLabels, 6));
    }

    [Fact]
    public void LocalValueShadowsAnImportedConstant()
    {
        using var repo = new TestRepository();
        repo.Write(AlternateLabels, "package alternate\nconst val TITLE = \"bold\"");
        WriteCards(repo, "caption", "import alternate.TITLE as caption", "val caption = \"local\"");
        AssertText(Caption(repo), "local", ("caption", Caller, 12));
    }

    [Theory]
    [InlineData("private object Labels {\nconst val CARD = \"hidden\"\n}", "")]
    [InlineData("object Labels {\nprivate const val CARD = \"hidden\"\n}", "")]
    [InlineData("object Labels {\nval CARD = \"dynamic\"\n}", "")]
    [InlineData("object Labels {\nconst val CARD = \"bold\"\n}", "val Other = suffix")]
    public void InaccessibleOrShadowedNamesRemainUnresolved(string declaration, string local)
    {
        using var repo = new TestRepository();
        repo.Write(AlternateLabels, "package alternate\n" + declaration);
        WriteCards(repo, "Other.CARD", "import alternate.Labels as Other", local);
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }

    [Fact]
    public void ConflictingAliasesDoNotSelectTheFirstImport()
    {
        using var repo = new TestRepository();
        repo.Write(DefaultLabels, "package cards\nobject Labels {\nconst val CARD = \"plain\"\n}");
        repo.Write(AlternateLabels, "package alternate\nobject Labels {\nconst val CARD = \"bold\"\n}");
        WriteCards(repo, "Other.CARD", "import cards.Labels as Other\nimport alternate.Labels as Other");
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }

    [Fact]
    public void AParameterShadowsAnImportedValueEvenWhenTheParameterIsUnknown()
    {
        using var repo = new TestRepository();
        repo.Write(AlternateLabels, "package alternate\nconst val TITLE = \"bold\"");
        WriteCards(repo, "suffix", "import alternate.TITLE as suffix");
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }

    [Fact]
    public void DuplicatedTopLevelConstantIsAmbiguousEvenWhenValuesAgree()
    {
        using var repo = new TestRepository();
        const string declaration = "package alternate\nconst val TITLE = \"bold\"";
        repo.Write(AlternateLabels, declaration);
        repo.Write(Root + "Other.kt", declaration);
        WriteCards(repo, "TITLE", "import alternate.TITLE");
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }

    [Theory]
    [InlineData(Caller, "app/src/jvmMain/kotlin/cards/Title.kt")]
    [InlineData(Caller, "app/src/main/java/cards/Title.kt")]
    [InlineData("app/src/main/java/cards/Display.kt", DefaultLabels)]
    [InlineData("app/src/main/java/cards/Display.kt", "app/src/main/java/cards/Title.kt")]
    [InlineData("src/main/java/cards/Display.kt", "src/jvmMain/java/cards/Title.kt")]
    public void KotlinSourceRootsShareConstantsWithinOneModule(string caller, string labels)
    {
        using var repo = new TestRepository();
        repo.Write(labels, "package cards\nconst val TITLE = \"plain\"");
        repo.Write("other/src/main/java/cards/Title.kt", "package cards\nconst val TITLE = \"other\"");
        WriteCards(repo, "TITLE", caller: caller);
        AssertText(Caption(repo), "plain", ("TITLE", labels, 2));
        AssertText(Caption(repo, selected: true, caller: caller), "plain", ("TITLE", labels, 2));
    }

    [Fact]
    public void DuplicateConstantsAcrossSourceRootsStayAmbiguous()
    {
        using var repo = new TestRepository();
        repo.Write(DefaultLabels, "package cards\nconst val TITLE = \"plain\"");
        repo.Write("app/src/main/java/cards/Title.kt", "package cards\nconst val TITLE = \"bold\"");
        WriteCards(repo, "TITLE");
        Assert.Null(Caption(repo, selected: true).Literals!["content"].Value);
    }

    [Fact]
    public void DuplicateOwnerInSameModuleBlocksEvenAUniqueMember()
    {
        using var repo = new TestRepository();
        repo.Write(DefaultLabels, "package cards\nobject Labels {\nconst val CARD = \"plain\"\n}");
        repo.Write(Root + "Other.kt", "package cards\nobject Labels");
        WriteCards(repo, "Labels.CARD");
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }

    [Fact]
    public void SiblingModulesCannotSubstituteForAMissingLocalDeclaration()
    {
        using var repo = new TestRepository();
        WriteCards(repo, "\"card-\" + Other.STYLE", "import alternate.Labels as Other");
        const string declaration = "package alternate\nobject Labels {\nconst val STYLE = \"plain\"\n}";
        string sibling = repo.Write("a/src/main/kotlin/Labels.kt", declaration);
        repo.Write("b/src/main/kotlin/Labels.kt", declaration);
        string path = repo.Write(AlternateLabels, declaration);
        AssertText(Caption(repo, selected: true), "card-plain", ("STYLE", AlternateLabels, 3));
        File.Delete(path);
        var partial = Caption(repo, selected: true).Literals!["content"];
        Assert.Null(partial.Value);
        Assert.Equal(["card-"], partial.ConstantFragments!);
        Assert.Equal(["Other.STYLE"], partial.References!);
        File.Delete(sibling);
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }

    [Fact]
    public void CyclicImportsTerminateWithoutAValue()
    {
        using var repo = new TestRepository();
        repo.Write(DefaultLabels, "package cards\nimport alternate.SECOND\nconst val FIRST = SECOND");
        repo.Write(AlternateLabels, "package alternate\nimport cards.FIRST\nconst val SECOND = FIRST");
        WriteCards(repo, "FIRST");
        Assert.Null(Caption(repo).Literals!["content"].Value);
    }
}
