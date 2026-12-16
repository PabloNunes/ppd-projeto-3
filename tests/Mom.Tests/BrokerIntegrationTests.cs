using System.Text;
using Mom.App.Core;

namespace Mom.Tests;

public class BrokerIntegrationTests
{
    [BrokerFact]
    public async Task ProcessesLinesThroughARealBroker()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "Casa e sol\nCASA, casamento\nsol sol\n", Encoding.UTF8);
            var job = new CountingJob(BrokerUrl(), path, ["casa", "sol"], 3);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var result = await job.RunAsync(timeout.Token);

            Assert.True(result.IsComplete);
            Assert.Equal(2, result.OddLinesPublished);
            Assert.Equal(1, result.EvenLinesPublished);
            Assert.Equal(3, result.ProcessedLines);
            Assert.Equal(2, result.Counts["casa"]);
            Assert.Equal(3, result.Counts["sol"]);
            Assert.Equal(3, result.WorkerLines.Values.Sum());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [BrokerFact]
    public async Task CompletesAnEmptyFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, string.Empty);
            var job = new CountingJob(BrokerUrl(), path, ["casa"], 3);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var result = await job.RunAsync(timeout.Token);

            Assert.True(result.IsComplete);
            Assert.Equal(0, result.ProcessedLines);
            Assert.Equal(0, result.Counts["casa"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [BrokerFact]
    public async Task ProcessesALargeFileWithBoundedInFlightMessages()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-{Guid.NewGuid():N}.txt");
        try
        {
            const int lineCount = 5000;
            var filler = new string('x', 1100);
            await File.WriteAllLinesAsync(path, Enumerable.Range(1, lineCount).Select(index =>
                $"{(index % 2 == 0 ? "casa casa sol" : "casa sol sol")} {filler}"));
            Assert.True(new FileInfo(path).Length >= 5 * 1024 * 1024);
            var job = new CountingJob(BrokerUrl(), path, ["casa", "sol"], 3);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180));

            var running = job.RunAsync(timeout.Token);
            while (!running.IsCompleted)
            {
                var snapshot = job.GetSnapshot();
                Assert.True(snapshot.PublishedLines - snapshot.ProcessedLines <= CountingJob.MaxInFlightLines);
                await Task.Delay(20, timeout.Token);
            }

            var result = await running;
            Assert.True(result.IsComplete);
            Assert.Equal(lineCount / 2, result.OddLinesPublished);
            Assert.Equal(lineCount / 2, result.EvenLinesPublished);
            Assert.Equal(lineCount, result.ProcessedLines);
            Assert.Equal(lineCount * 3 / 2, result.Counts["casa"]);
            Assert.Equal(lineCount * 3 / 2, result.Counts["sol"]);
            Assert.True(result.WorkerLines.Values.Count(count => count > 0) >= 2);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [BrokerFact]
    public async Task KeepsConcurrentExecutionsIsolated()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(path, Enumerable.Repeat("casa sol sol", 150));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var first = new CountingJob(BrokerUrl(), path, ["casa"], 3);
            var second = new CountingJob(BrokerUrl(), path, ["sol"], 3);

            var results = await Task.WhenAll(first.RunAsync(timeout.Token), second.RunAsync(timeout.Token));

            Assert.Equal(150, results[0].Counts["casa"]);
            Assert.Equal(300, results[1].Counts["sol"]);
            Assert.Equal(150, results[0].ProcessedLines);
            Assert.Equal(150, results[1].ProcessedLines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [BrokerFact]
    public async Task CancelsAnActiveExecutionWithoutMarkingItComplete()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(path, Enumerable.Repeat("casa sol", 10000));
            var job = new CountingJob(BrokerUrl(), path, ["casa"], 3);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var running = job.RunAsync(cancellation.Token);

            while (!running.IsCompleted && job.GetSnapshot().PublishedLines < 10)
            {
                await Task.Delay(20, cancellation.Token);
            }

            Assert.False(running.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            Assert.False(job.GetSnapshot().IsComplete);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [BrokerFact]
    public async Task InvalidUtf8FailsInsteadOfReturningPartialCounts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllBytesAsync(path, [0xff, 0xff]);
            var job = new CountingJob(BrokerUrl(), path, ["casa"], 3);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunAsync(timeout.Token));

            Assert.Contains("Leitor", error.Message);
            Assert.False(job.GetSnapshot().IsComplete);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string BrokerUrl() =>
        Environment.GetEnvironmentVariable("MOM_TEST_BROKER_URL")
        ?? throw new InvalidOperationException("MOM_TEST_BROKER_URL não foi configurada.");
}

public sealed class BrokerFactAttribute : FactAttribute
{
    public BrokerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MOM_TEST_BROKER_URL")))
        {
            Skip = "Defina MOM_TEST_BROKER_URL para executar testes com o ActiveMQ.";
        }
    }
}
