namespace Mom.App.Core;

internal sealed record LineMessage(Guid JobId, long LineNumber, string Text, string[] Keywords);

internal sealed record LineResult(
    Guid JobId, long LineNumber, int WorkerId, Dictionary<string, long> Counts);

internal sealed record JobSnapshot(
    long OddLinesPublished,
    long EvenLinesPublished,
    long ProcessedLines,
    bool ReadersCompleted,
    bool IsComplete,
    IReadOnlyDictionary<string, long> Counts,
    IReadOnlyDictionary<int, long> WorkerLines)
{
    public long PublishedLines => checked(OddLinesPublished + EvenLinesPublished);
}
