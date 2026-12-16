using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mom.App.Core;

namespace Mom.App;

public partial class MainWindow : Window
{
    private const int WorkerCount = 3;
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");
    private readonly ObservableCollection<WordCountRow> _rows = [];
    private readonly DispatcherTimer _refreshTimer;
    private CountingJob? _job;
    private CancellationTokenSource? _cancellation;
    private Task<JobSnapshot>? _runningTask;
    private bool _closeRequested;

    public MainWindow()
    {
        InitializeComponent();

        BrokerInput.Text = Environment.GetEnvironmentVariable("MOM_BROKER_URL")
            ?? "tcp://127.0.0.1:61616";
        ResultsList.ItemsSource = _rows;
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _refreshTimer.Tick += (_, _) => RenderSnapshot();
        BrowseButton.Click += BrowseFile;
        StartButton.Click += StartJob;
        CancelButton.Click += (_, _) => CancelJob();
        Closing += OnWindowClosing;
    }

    private async void BrowseFile(object? sender, RoutedEventArgs args)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Selecione o arquivo de texto",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Arquivos de texto") { Patterns = ["*.txt", "*.csv", "*.log"] },
                    FilePickerFileTypes.All
                ]
            });

            if (files.Count > 0)
            {
                using var file = files[0];
                var path = file.TryGetLocalPath();
                if (path is null)
                {
                    ShowError("Selecione um arquivo local.");
                    return;
                }

                FilePathInput.Text = path;
                ErrorPanel.IsVisible = false;
            }
        }
        catch (Exception exception)
        {
            ShowError($"Não foi possível selecionar o arquivo: {exception.Message}");
        }
    }

    private async void StartJob(object? sender, RoutedEventArgs args)
    {
        if (_runningTask is not null)
        {
            return;
        }

        CountingJob job;
        string[] keywords;
        try
        {
            var filePath = FilePathInput.Text?.Trim() ?? string.Empty;
            if (!File.Exists(filePath))
            {
                throw new ArgumentException("Selecione um arquivo existente.");
            }

            keywords = KeywordParser.Parse(KeywordsInput.Text ?? string.Empty);
            job = new CountingJob(BrokerInput.Text?.Trim() ?? string.Empty, filePath, keywords, WorkerCount);
        }
        catch (ArgumentException exception)
        {
            ShowError(exception.Message);
            return;
        }

        _job = job;
        _cancellation = new CancellationTokenSource();
        _rows.Clear();
        foreach (var keyword in keywords)
        {
            _rows.Add(new WordCountRow(keyword));
        }

        EmptyResultsText.IsVisible = false;
        ErrorPanel.IsVisible = false;
        SetRunning(true);
        StatusBadge.Text = "EM ANDAMENTO";
        StatusText.Text = "Conectando ao broker e iniciando o processamento...";
        JobProgressBar.Value = 0;
        JobProgressBar.IsIndeterminate = true;
        RenderSnapshot();
        _refreshTimer.Start();

        var task = job.RunAsync(_cancellation.Token);
        _runningTask = task;
        try
        {
            await task;
            RenderSnapshot();
            StatusBadge.Text = "CONCLUÍDO";
            StatusText.Text = "Todas as linhas enviadas foram contadas.";
            JobProgressBar.IsIndeterminate = false;
            JobProgressBar.Value = 100;
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
            StatusBadge.Text = "CANCELADO";
            StatusText.Text = "A execução foi cancelada; os totais exibidos são parciais.";
        }
        catch (Exception exception)
        {
            StatusBadge.Text = "ERRO";
            StatusText.Text = "A contagem não foi concluída; os totais exibidos são parciais.";
            ShowError(DescribeError(exception));
        }
        finally
        {
            _refreshTimer.Stop();
            RenderSnapshot();
            JobProgressBar.IsIndeterminate = false;
            _runningTask = null;
            _cancellation.Dispose();
            _cancellation = null;
            SetRunning(false);

            if (_closeRequested)
            {
                Close();
            }
        }
    }

    private void CancelJob()
    {
        if (_cancellation is null || _cancellation.IsCancellationRequested)
        {
            return;
        }

        StatusBadge.Text = "CANCELANDO";
        StatusText.Text = "Encerrando leitores, workers e conexões...";
        CancelButton.IsEnabled = false;
        _cancellation.Cancel();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_runningTask is { IsCompleted: false })
        {
            args.Cancel = true;
            _closeRequested = true;
            CancelJob();
        }
    }

    private void SetRunning(bool running)
    {
        StartButton.IsEnabled = !running;
        BrowseButton.IsEnabled = !running;
        FilePathInput.IsEnabled = !running;
        KeywordsInput.IsEnabled = !running;
        BrokerInput.IsEnabled = !running;
        CancelButton.IsEnabled = running;
    }

    private void RenderSnapshot()
    {
        if (_job is null)
        {
            return;
        }

        var snapshot = _job.GetSnapshot();
        PublishedCount.Text = Format(snapshot.PublishedLines);
        ProcessedCount.Text = Format(snapshot.ProcessedLines);
        ReaderCounts.Text = $"Ímpares: {Format(snapshot.OddLinesPublished)}  ·  Pares: {Format(snapshot.EvenLinesPublished)}";
        WorkerCounts.Text = $"Workers: {Format(snapshot.WorkerLines[1])}  ·  " +
                            $"{Format(snapshot.WorkerLines[2])}  ·  {Format(snapshot.WorkerLines[3])}";

        foreach (var row in _rows)
        {
            row.Count = snapshot.Counts[row.Keyword];
        }

        if (_runningTask is { IsCompleted: false } && _cancellation is { IsCancellationRequested: false })
        {
            StatusText.Text = snapshot.IsComplete
                ? "Finalizando a comunicação com o broker..."
                : snapshot.ReadersCompleted
                    ? "Aguardando os últimos resultados..."
                    : "Lendo e contando as linhas...";
        }

        if (snapshot.ReadersCompleted)
        {
            JobProgressBar.IsIndeterminate = false;
            JobProgressBar.Value = snapshot.PublishedLines == 0
                ? 100
                : Math.Min(100, 100.0 * snapshot.ProcessedLines / snapshot.PublishedLines);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.IsVisible = true;
    }

    private static string DescribeError(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            return string.Join(Environment.NewLine, aggregate.Flatten().InnerExceptions.Select(error => error.Message));
        }

        return exception.Message;
    }

    private static string Format(long value) => value.ToString("N0", Culture);
}