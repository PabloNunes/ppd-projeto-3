using Mom.App.Core;

namespace Mom.Tests;

public class LineReaderTests
{
    [Theory]
    [InlineData(true, new long[] { 1, 3, 5 })]
    [InlineData(false, new long[] { 2, 4 })]
    public void SelectsLinesUsingOneBasedParity(bool odd, long[] expected)
    {
        using var reader = new StringReader("primeira\n\nterceira\nquarta\nquinta");
        var parity = odd ? LineParity.Odd : LineParity.Even;

        var lines = LineReader.Read(reader, parity, CancellationToken.None).ToArray();

        Assert.Equal(expected, lines.Select(line => line.Number));
        if (parity == LineParity.Even)
        {
            Assert.Equal(string.Empty, lines[0].Text);
        }
    }

    [Fact]
    public void StopsWhenCancelled()
    {
        using var reader = new StringReader("uma\nduas");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => LineReader.Read(reader, LineParity.Odd, cancellation.Token).ToArray());
    }
}
