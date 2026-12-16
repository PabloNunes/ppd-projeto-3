using Mom.App.Core;

namespace Mom.Tests;

public class WordCounterTests
{
    [Fact]
    public void CountsWholeWordsIgnoringCaseAndPunctuation()
    {
        var counter = new WordCounter(["casa", "sol"]);

        var counts = counter.Count("Casa, CASA! casamento; sol-sol SOL.");

        Assert.Equal(2, counts["casa"]);
        Assert.Equal(3, counts["sol"]);
    }

    [Fact]
    public void NormalizesAccentsWithoutTreatingThemAsUnaccented()
    {
        var counter = new WordCounter(["pão", "pao"]);

        var counts = counter.Count("PÃO, pa\u0303o e pao.");

        Assert.Equal(2, counts["pão"]);
        Assert.Equal(1, counts["pao"]);
    }

    [Fact]
    public void TreatsSpecialCharactersInKeywordsAsLiteralText()
    {
        var counter = new WordCounter(["C++", ".NET"]);

        var counts = counter.Count("C++ e .NET; C++17 não é C++.");

        Assert.Equal(2, counts["C++"]);
        Assert.Equal(1, counts[".NET"]);
    }

    [Fact]
    public void ReturnsZeroForKeywordsAbsentFromTheLine()
    {
        var counter = new WordCounter(["casa"]);

        Assert.Equal(0, counter.Count(string.Empty)["casa"]);
    }
}
