using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Apache.NMS;
using ActiveMqConnectionFactory = Apache.NMS.ActiveMQ.ConnectionFactory;

namespace Mom.App.Core;

internal sealed class CountingJob
{
    internal const int MaxInFlightLines = 128;
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly string _brokerAddress;
    private readonly string _filePath;
    private readonly string[] _keywords;
    private readonly int _workerCount;
    private readonly Guid _jobId = Guid.NewGuid();
    private readonly string _queueName;
    private readonly string _topicName;
    private readonly JobProgress _progress;
    private int _started;

    public CountingJob(string brokerAddress, string filePath, IEnumerable<string> keywords, int workerCount)
    {
        if (!Uri.TryCreate(brokerAddress, UriKind.Absolute, out var address) ||
            (address.Scheme != "tcp" && address.Scheme != "ssl"))
        {
            throw new ArgumentException("Informe um endereço do broker como tcp://localhost:61616.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(keywords);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);

        _keywords = keywords.Select(keyword => keyword.Normalize(NormalizationForm.FormC)).ToArray();
        if (_keywords.Length == 0 || _keywords.Any(string.IsNullOrWhiteSpace) ||
            _keywords.Distinct(StringComparer.OrdinalIgnoreCase).Count() != _keywords.Length)
        {
            throw new ArgumentException("Informe palavras-chave válidas e sem repetição.");
        }

        _brokerAddress = brokerAddress;
        _filePath = filePath;
        _workerCount = workerCount;
        _queueName = $"mom.linhas.{_jobId:N}";
        _topicName = $"mom.resultados.{_jobId:N}";
        _progress = new JobProgress(_jobId, _keywords, workerCount);
    }

    public JobSnapshot GetSnapshot() => _progress.GetSnapshot();

    public async Task<JobSnapshot> RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("Uma execução não pode ser iniciada novamente.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var file = new FileInfo(_filePath);
        if (!file.Exists)
        {
            throw new FileNotFoundException("O arquivo selecionado não foi encontrado.", _filePath);
        }

        var initialLength = file.Length;
        var initialWriteTime = file.LastWriteTimeUtc;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var inFlight = new SemaphoreSlim(MaxInFlightLines, MaxInFlightLines);
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = new List<Task>();
        var subscriberReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? caught = null;
        Exception? cleanupError = null;

        void Fail(Exception exception)
        {
            if (failure.TrySetResult(exception))
            {
                stop.Cancel();
            }
        }

        Task StartActor(string name, TaskCompletionSource? ready, Action<CancellationToken, Action<Exception>> action)
        {
            var task = Task.Factory.StartNew(() =>
            {
                try
                {
                    action(stop.Token, Fail);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                }
                catch (Exception exception)
                {
                    var error = new InvalidOperationException($"{name}: {exception.Message}", exception);
                    ready?.TrySetException(error);
                    Fail(error);
                }
                finally
                {
                    ready?.TrySetCanceled(stop.Token);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            tasks.Add(task);
            return task;
        }

        try
        {
            _ = StartActor("Dashboard", subscriberReady,
                (token, fail) => Subscribe(subscriberReady, inFlight, token, fail));
            await subscriberReady.Task.WaitAsync(stop.Token).ConfigureAwait(false);

            var workersReady = new List<Task>();
            for (var workerId = 1; workerId <= _workerCount; workerId++)
            {
                var currentWorker = workerId;
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                workersReady.Add(ready.Task);
                _ = StartActor($"Worker {currentWorker}", ready,
                    (token, fail) => ProcessLines(currentWorker, ready, token, fail));
            }

            await Task.WhenAll(workersReady).WaitAsync(stop.Token).ConfigureAwait(false);

            var oddReader = StartActor("Leitor ímpar", null,
                (token, fail) => PublishLines(LineParity.Odd, inFlight, token, fail));
            var evenReader = StartActor("Leitor par", null,
                (token, fail) => PublishLines(LineParity.Even, inFlight, token, fail));
            await Task.WhenAll(oddReader, evenReader).WaitAsync(stop.Token).ConfigureAwait(false);

            file.Refresh();
            if (!file.Exists || file.Length != initialLength || file.LastWriteTimeUtc != initialWriteTime)
            {
                throw new IOException("O arquivo foi alterado durante a leitura. Inicie novamente.");
            }

            _progress.MarkReadersCompleted();
            await _progress.Completion.WaitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            caught = exception;
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(tasks).ConfigureAwait(false);

            if (subscriberReady.Task.IsCompletedSuccessfully)
            {
                try
                {
                    DeleteDestinations();
                }
                catch (Exception exception)
                {
                    cleanupError = new InvalidOperationException(
                        "Não foi possível remover os destinos desta execução no broker.", exception);
                }
            }
        }

        var primaryError = failure.Task.IsCompletedSuccessfully ? failure.Task.Result : caught;
        if (cleanupError is not null && primaryError is not null)
        {
            throw new AggregateException("A execução falhou e a limpeza do broker também falhou.",
                primaryError, cleanupError);
        }

        if (cleanupError is not null)
        {
            ExceptionDispatchInfo.Capture(cleanupError).Throw();
        }

        if (primaryError is not null)
        {
            ExceptionDispatchInfo.Capture(primaryError).Throw();
        }

        return _progress.GetSnapshot();
    }

    private void PublishLines(
        LineParity parity, SemaphoreSlim inFlight, CancellationToken cancellationToken, Action<Exception> fail)
    {
        using var connection = Connect(cancellationToken, fail);
        using var session = connection.CreateSession();
        using var producer = session.CreateProducer(session.GetQueue(_queueName));
        producer.DeliveryMode = MsgDeliveryMode.Persistent;
        producer.RequestTimeout = RequestTimeout;
        connection.Start();

        using var stream = new FileStream(
            _filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);

        foreach (var line in LineReader.Read(reader, parity, cancellationToken))
        {
            inFlight.Wait(cancellationToken);
            var work = new LineMessage(_jobId, line.Number, line.Text, _keywords);
            producer.Send(session.CreateTextMessage(JsonSerializer.Serialize(work)));
            _progress.RecordPublished(line.Number);
        }
    }

    private void ProcessLines(
        int workerId, TaskCompletionSource ready, CancellationToken cancellationToken, Action<Exception> fail)
    {
        using var connection = Connect(cancellationToken, fail);
        using var session = connection.CreateSession(AcknowledgementMode.Transactional);
        using var consumer = session.CreateConsumer(session.GetQueue(_queueName));
        using var producer = session.CreateProducer(session.GetTopic(_topicName));
        producer.DeliveryMode = MsgDeliveryMode.Persistent;
        producer.RequestTimeout = RequestTimeout;
        connection.Start();
        ready.TrySetResult();

        WordCounter? counter = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            var message = consumer.Receive(ReceiveTimeout);
            if (message is null)
            {
                continue;
            }

            try
            {
                var line = Deserialize<LineMessage>(message);
                if (line.JobId != _jobId || line.LineNumber <= 0 || line.Text is null ||
                    line.Keywords is null || !line.Keywords.SequenceEqual(_keywords, StringComparer.Ordinal))
                {
                    throw new InvalidDataException("A linha recebida do broker é inválida.");
                }

                counter ??= new WordCounter(line.Keywords);
                var result = new LineResult(_jobId, line.LineNumber, workerId, counter.Count(line.Text));
                producer.Send(session.CreateTextMessage(JsonSerializer.Serialize(result)));
                session.Commit();
            }
            catch (Exception exception)
            {
                try
                {
                    session.Rollback();
                }
                catch (Exception rollbackError)
                {
                    throw new AggregateException("Falha ao processar a linha e desfazer a transação.",
                        exception, rollbackError);
                }

                throw;
            }
        }
    }

    private void Subscribe(
        TaskCompletionSource ready, SemaphoreSlim inFlight, CancellationToken cancellationToken, Action<Exception> fail)
    {
        using var connection = Connect(cancellationToken, fail);
        connection.ClientId = $"mom-dashboard-{_jobId:N}";
        using var session = connection.CreateSession(AcknowledgementMode.ClientAcknowledge);
        using var consumer = session.CreateDurableConsumer(session.GetTopic(_topicName), "dashboard");
        connection.Start();
        ready.TrySetResult();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = consumer.Receive(ReceiveTimeout);
                if (message is null)
                {
                    continue;
                }

                var result = Deserialize<LineResult>(message);
                message.Acknowledge();
                if (_progress.AddResult(result))
                {
                    inFlight.Release();
                }
            }
        }
        finally
        {
            consumer.Close();
#pragma warning disable CS0618
            // Apache.NMS.ActiveMQ 2.3.0 does not implement Unsubscribe.
            session.DeleteDurableConsumer("dashboard");
#pragma warning restore CS0618
        }
    }

    private IConnection Connect(CancellationToken cancellationToken, Action<Exception> fail)
    {
        var factory = CreateFactory();
        var connection = factory.CreateConnection();
        connection.ExceptionListener += exception =>
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                fail(new IOException("A conexão com o ActiveMQ foi interrompida.", exception));
            }
        };
        return connection;
    }

    private ActiveMqConnectionFactory CreateFactory()
    {
        var factory = new ActiveMqConnectionFactory(_brokerAddress)
        {
            RequestTimeout = (int)RequestTimeout.TotalMilliseconds,
            AlwaysSyncSend = true
        };
        factory.PrefetchPolicy.QueuePrefetch = 1;
        factory.PrefetchPolicy.TopicPrefetch = 100;
        return factory;
    }

    private void DeleteDestinations()
    {
        using var connection = CreateFactory().CreateConnection();
        using var session = connection.CreateSession();
        session.DeleteDestination(session.GetQueue(_queueName));
        session.DeleteDestination(session.GetTopic(_topicName));
    }

    private static T Deserialize<T>(IMessage message) where T : class
    {
        if (message is not ITextMessage textMessage || string.IsNullOrEmpty(textMessage.Text))
        {
            throw new InvalidDataException("O broker enviou uma mensagem sem texto.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(textMessage.Text)
                ?? throw new InvalidDataException("O broker enviou uma mensagem vazia.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("O broker enviou uma mensagem JSON inválida.", exception);
        }
    }
}
