using System.Text;
using AstGrep;

namespace Appsectarium.Kotlin.Tests;

public sealed class KotlinSyntaxTests
{
    [Theory]
    [InlineData("")]
    [InlineData("val title = \"été\"\nfun label() { print(title) }\n")]
    [InlineData("fun unfinished(name: String) { print(name")]
    public void ByteRangeLookupReturnsTheLastNamedMatchBelowTheRoot(string code)
    {
        var source = new SourceText("Labels.kt", Encoding.UTF8.GetBytes(code));
        var tree = new SyntaxTree(Language.Kotlin, source.Bytes);
        var document = new KotlinDocument(source, tree);

        // A declaration and its identifier can have the same start and end.
        var expected = new Dictionary<(int, int), int>();
        for (int i = 1; i < tree.Count; i++)
        {
            Assert.True(tree[i].Start >= tree[i - 1].Start);
            if (tree[i].Named) expected[(tree[i].Start, tree[i].End)] = i;
        }

        for (int start = 0; start <= source.Bytes.Length; start++)
            for (int end = start; end <= source.Bytes.Length; end++)
                Assert.Equal(expected.GetValueOrDefault((start, end), -1), document.NamedNodeAt(start, end));
    }
}
