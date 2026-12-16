using Mom.App.Core;

namespace Mom.Tests;

public class JobProgressTests
{
    [Fact]
    public void CompletesOnlyAfterBothReadersAndEveryResult()
    {
        var jobId = Guid.NewGuid();
        var progress = new JobProgress(jobId, ["casa", "sol"], 3);
        progress.RecordPublished(1);
        progress.RecordPublished(2);
        progress.AddResult(Result(jobId, 1, 1, 2, 0));
        progress.MarkReadersCompleted();

        Assert.False(progress.GetSnapshot().IsComplete);

        progress.AddResult(Result(jobId, 2, 2, 0, 3));
        var snapshot = progress.GetSnapshot();
        Assert.True(snapshot.IsComplete);
        Assert.Equal(2, snapshot.ProcessedLines);
        Assert.Equal(1, snapshot.OddLinesPublished);
        Assert.Equal(1, snapshot.EvenLinesPublished);
        Assert.Equal(2, snapshot.Counts["casa"]);
        Assert.Equal(3, snapshot.Counts["sol"]);
    }

    [Fact]
    public void IgnoresRedeliveryOfTheSameLine()
    {
        var jobId = Guid.NewGuid();
        var progress = new JobProgress(jobId, ["casa", "sol"], 3);
        var result = Result(jobId, 1, 1, 2, 1);
        progress.RecordPublished(1);

        Assert.True(progress.AddResult(result));
        Assert.False(progress.AddResult(result));
        progress.MarkReadersCompleted();

        var snapshot = progress.GetSnapshot();
        Assert.True(snapshot.IsComplete);
        Assert.Equal(1, snapshot.ProcessedLines);
        Assert.Equal(2, snapshot.Counts["casa"]);
        Assert.Equal(1, snapshot.WorkerLines[1]);
    }

    [Fact]
    public void AnEmptyFileCompletesAfterReadingFinishes()
    {
        var progress = new JobProgress(Guid.NewGuid(), ["casa"], 3);

        progress.MarkReadersCompleted();

        Assert.True(progress.GetSnapshot().IsComplete);
        Assert.Equal(0, progress.GetSnapshot().ProcessedLines);
    }

    [Fact]
    public void RejectsResultsFromAnotherExecution()
    {
        var progress = new JobProgress(Guid.NewGuid(), ["casa", "sol"], 3);

        Assert.Throws<InvalidDataException>(
            () => progress.AddResult(Result(Guid.NewGuid(), 1, 1, 1, 1)));
    }

    private static LineResult Result(Guid jobId, long line, int worker, long casa, long sol) =>
        new(jobId, line, worker, new Dictionary<string, long>
        {
            ["casa"] = casa,
            ["sol"] = sol
        });
}
