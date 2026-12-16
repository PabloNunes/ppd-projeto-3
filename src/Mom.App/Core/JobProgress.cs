namespace Mom.App.Core;

internal sealed class JobProgress
{
    private readonly object _sync = new();
    private readonly Guid _jobId;
    private readonly Dictionary<string, long> _counts;
    private readonly Dictionary<int, long> _workerLines;
    private readonly HashSet<long> _processedLines = [];
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _oddLinesPublished;
    private long _evenLinesPublished;
    private bool _readersCompleted;

    public JobProgress(Guid jobId, IEnumerable<string> keywords, int workerCount)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);

        _jobId = jobId;
        _counts = keywords.ToDictionary(keyword => keyword, _ => 0L, StringComparer.OrdinalIgnoreCase);
        _workerLines = Enumerable.Range(1, workerCount).ToDictionary(worker => worker, _ => 0L);
    }

    public Task Completion => _completion.Task;

    public void RecordPublished(long lineNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lineNumber);

        lock (_sync)
        {
            if (lineNumber % 2 == 0)
            {
                _evenLinesPublished = checked(_evenLinesPublished + 1);
            }
            else
            {
                _oddLinesPublished = checked(_oddLinesPublished + 1);
            }

            CheckCompletion();
        }
    }

    public bool AddResult(LineResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        lock (_sync)
        {
            if (result.JobId != _jobId || result.LineNumber <= 0 ||
                !_workerLines.ContainsKey(result.WorkerId) ||
                result.Counts is null || result.Counts.Count != _counts.Count)
            {
                throw new InvalidDataException("O broker enviou um resultado inválido para esta execução.");
            }

            if (_processedLines.Contains(result.LineNumber))
            {
                return false;
            }

            var updatedCounts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var (keyword, currentCount) in _counts)
            {
                if (!result.Counts.TryGetValue(keyword, out var lineCount) || lineCount < 0)
                {
                    throw new InvalidDataException("O resultado recebido não contém contagens válidas.");
                }

                updatedCounts.Add(keyword, checked(currentCount + lineCount));
            }

            _processedLines.Add(result.LineNumber);
            foreach (var (keyword, count) in updatedCounts)
            {
                _counts[keyword] = count;
            }

            _workerLines[result.WorkerId] = checked(_workerLines[result.WorkerId] + 1);
            CheckCompletion();
            return true;
        }
    }

    public void MarkReadersCompleted()
    {
        lock (_sync)
        {
            _readersCompleted = true;
            CheckCompletion();
        }
    }

    public JobSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new JobSnapshot(
                _oddLinesPublished,
                _evenLinesPublished,
                _processedLines.Count,
                _readersCompleted,
                _completion.Task.IsCompletedSuccessfully,
                new Dictionary<string, long>(_counts, StringComparer.OrdinalIgnoreCase),
                new Dictionary<int, long>(_workerLines));
        }
    }

    private void CheckCompletion()
    {
        if (!_readersCompleted)
        {
            return;
        }

        var publishedLines = checked(_oddLinesPublished + _evenLinesPublished);
        if (_processedLines.Count > publishedLines)
        {
            throw new InvalidDataException("Foram recebidos mais resultados do que linhas enviadas.");
        }

        if (_processedLines.Count == publishedLines)
        {
            _completion.TrySetResult();
        }
    }
}
