namespace Mom.App.Core;

internal enum LineParity
{
    Odd,
    Even
}

internal readonly record struct NumberedLine(long Number, string Text);

internal static class LineReader
{
    public static IEnumerable<NumberedLine> Read(
        TextReader reader, LineParity parity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        long number = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = reader.ReadLine();
            if (text is null)
            {
                yield break;
            }

            number = checked(number + 1);
            if ((number % 2 == 1) == (parity == LineParity.Odd))
            {
                yield return new NumberedLine(number, text);
            }
        }
    }
}
