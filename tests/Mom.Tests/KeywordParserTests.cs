using Mom.App.Core;

namespace Mom.Tests;

public class KeywordParserTests
{
    [Fact]
    public void TrimsKeywordsAndPreservesTheirOrder()
    {
        Assert.Equal(["casa", "SOL"], KeywordParser.Parse(" casa, SOL "));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("casa,")]
    [InlineData(",casa")]
    [InlineData("casa,,sol")]
    public void RejectsEmptyKeywords(string input)
    {
        Assert.Throws<ArgumentException>(() => KeywordParser.Parse(input));
    }

    [Theory]
    [InlineData("casa, CASA")]
    [InlineData("pão, pa\u0303o")]
    public void RejectsDuplicateKeywordsIgnoringCaseAndUnicodeComposition(string input)
    {
        Assert.Throws<ArgumentException>(() => KeywordParser.Parse(input));
    }
}
