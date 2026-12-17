using System.Text;
using Appsectarium.Testing;
using AstGrep;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinArgumentTests
{
    private const string Label = """
        private const val STYLE = "plain"
        fun label(color: String = STYLE,
                  title: String,
                  suffix: String = "!"): String = "$color $title$suffix"
        """;

    private static (KotlinDocument Document, SyntaxTree Tree) Parse(string path, string code)
    {
        var source = new SourceText(path, Encoding.UTF8.GetBytes(code));
        var tree = new SyntaxTree(Language.Kotlin, source.Bytes);
        return (new KotlinDocument(source, tree), tree);
    }

    private static int SingleNode(SyntaxTree tree, string kind) =>
        Assert.Single(Enumerable.Range(0, tree.Count), n => tree.KindName(n) == kind);

    private static KotlinDocument.BoundFunction? Resolve(string arguments, string declaration = Label)
    {
        var (owner, _) = Parse("Names.kt", "package names\n" + declaration);
        var (caller, tree) = Parse("Cards.kt", $$"""
            package cards
            import names.label as caption
            private const val STYLE = "local"
            fun render() = caption({{arguments}})
            """);
        KotlinDocument.BindDeclarations([owner, caller]);
        var functions = owner.TopLevelFunctions().GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.Select(f => f.Function).ToArray());
        caller.SetProject(functions, JavaProject.Empty, Array.Empty<KotlinDocument.KotlinParent>().ToLookup(p => p.Type));
        int site = SingleNode(tree, "call_expression");
        return caller.ResolveFunction(site, caller.ReadCall(site)!.Value);
    }

    [Fact]
    public void OmittedArgumentsUseTheDeclarationFileAndExplicitOnesUseTheCaller()
    {
        var bound = Resolve("title = STYLE")!.Value;
        Assert.Equal("Names.kt", bound.Location.Path);
        Assert.Equal(["color", "title", "suffix"], bound.Arguments.Select(a => a.Name));
        Assert.Equal(["plain", "local", "!"], bound.Arguments.Select(a => Assert.IsType<StringLiteral>(a.Value.Value).Value));
        Assert.Equal([("Names.kt", 3), ("Cards.kt", 4), ("Names.kt", 5)],
            bound.Arguments.Select(a => (a.Location.Path, a.Location.Start.Line)));
        Assert.Equal([true, false, true], bound.Arguments.Select(a => a.IsDefault));
        Assert.Equal([0], bound.ArgumentSlots!);
    }

    [Theory]
    [InlineData("suffix = \"?\", title = \"B\", color = \"red\"", 1)]
    [InlineData("title = \"B\", color = \"red\"", 0)]
    [InlineData("color = \"red\", \"B\"", 1)]
    [InlineData("\"red\", title = \"B\"", 1)]
    [InlineData("\"red\", \"B\"", 1)]
    public void ReturnParameterMapsToTheActualCallerIndex(string arguments, int titleIndex)
    {
        var bound = Resolve(arguments, Label.Replace("\"$color $title$suffix\"", "title"))!.Value;
        Assert.Equal([titleIndex], bound.ArgumentSlots!);
        Assert.Equal(new StringLiteral("B"), bound.Arguments[1].Value.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("color = \"red\"")]
    [InlineData("Title = \"A\"")]
    [InlineData("title = \"A\", title = \"B\"")]
    [InlineData("\"blue\", color = \"red\", title = \"A\"")]
    [InlineData("title = \"A\", \"red\"")]
    [InlineData("\"red\", \"A\", \"!\", \"extra\"")]
    [InlineData("*values")]
    public void InvalidArgumentListsRemainUnresolved(string arguments) => Assert.Null(Resolve(arguments));

    [Fact]
    public void NoGuessForOverloadsOrVarargs()
    {
        Assert.Null(Resolve("title = \"A\"", Label + "\nfun label(title: Int): String = \"number\""));
        Assert.Null(Resolve("\"A\"", "fun label(vararg title: String): String = \"many\""));
    }

    [Fact]
    public void ParallelCallersShareTheDataClassButKeepTheirOwnCopyArguments()
    {
        var (model, _) = Parse("Card.kt", """
            data class Card(val title: String, val color: String) {
                val caption get() = "$color $title"
            }
            """);
        var (display, declaration) = Parse("Display.kt", "fun display(text: String) = text");
        int function = SingleNode(declaration, "function_declaration");
        var callers = Enumerable.Range(0, 16).Select(i => Parse($"Caller{i}.kt", $$"""
            fun render{{i}}() = display(Card("original", "color{{i}}").copy(title = "card{{i}}").caption)
            """)).ToArray();
        KotlinDocument.BindDeclarations([model, display, .. callers.Select(c => c.Document)]);

        Parallel.For(0, callers.Length, i =>
        {
            var (caller, tree) = callers[i];
            int site = Assert.Single(Enumerable.Range(0, tree.Count), n => caller.ReadCall(n)?.Method == "display");
            var arguments = caller.BindArguments(site, caller.ReadCall(site)!.Value, display, function);
            Assert.Equal(new StringLiteral($"color{i} card{i}"), Assert.Single(arguments!).Value.Value);
        });
    }

    [Fact]
    public void DynamicDefaultNeverBecomesAnotherArgument()
    {
        var bound = Resolve("title = \"B\"", Label.Replace("= STYLE,", "= nextColor(),"))!.Value;
        Assert.True(bound.Arguments[0].IsDefault);
        Assert.Equal("unknown", bound.Arguments[0].Value.State);
        Assert.Null(bound.ArgumentSlots);
        Assert.Equal(new StringLiteral("B"), bound.Arguments[1].Value.Value);
    }

    [Fact]
    public void MemberCallsAcceptOnlyMatchingNamesAndCompleteArguments()
    {
        using var repo = new TestRepository();
        var formatter = new SourceFile(repo.Write("Formatter.kt", """
            package names
            class Formatter {
                fun label(color: String = "blue", title: String): String = "$color $title"
            }
            """), "Formatter.kt", Language.Kotlin);
        var caller = new SourceFile(repo.Write("Cards.kt", """
            package cards
            import names.Formatter
            fun reordered(f: Formatter) = f.label(title = "A", color = "red")
            fun omitted(f: Formatter) = f.label(title = "B")
            fun missing(f: Formatter) = f.label(color = "red")
            fun misspelled(f: Formatter) = f.label(text = "C")
            """), "Cards.kt", Language.Kotlin);
        var project = new KotlinDocument.ReviewProject([formatter, caller]);
        var source = project.Find("Formatter.kt")!.ReviewSource;
        var tree = new SyntaxTree(Language.Kotlin, source.Bytes);
        var method = tree[SingleNode(tree, "function_declaration")];
        var calls = project.Facts(source.Locate(method.Start, method.End)).Where(f => f.Role == "exact_caller_context");
        Assert.Equal([("reordered", 3), ("omitted", 4)], calls.Select(f => (f.Symbol, f.Location.Start.Line)));
    }

    [Theory]
    [InlineData("title = \"A\"", "blue", true)]
    [InlineData("color = \"red\", title = \"A\"", "red", false)]
    public void PrimaryConstructorHasTheSameBindingRules(string arguments, string color, bool omitted)
    {
        var (owner, declaration) = Parse("Card.kt", "data class Card(val title: String, val color: String = \"blue\")");
        var (caller, tree) = Parse("Cards.kt", "fun render() = Card(" + arguments + ")");
        int site = SingleNode(tree, "call_expression");
        var bound = caller.BindArguments(site, caller.ReadCall(site)!.Value, owner, SingleNode(declaration, "class_declaration"));
        Assert.NotNull(bound);
        Assert.Equal(new StringLiteral("A"), bound[0].Value.Value);
        Assert.Equal(new StringLiteral(color), bound[1].Value.Value);
        Assert.Equal(omitted, bound[1].IsDefault);
        Assert.Equal(omitted ? "Card.kt" : "Cards.kt", bound[1].Location.Path);
    }
}
