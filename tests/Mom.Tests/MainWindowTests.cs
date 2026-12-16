using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Mom.App;

namespace Mom.Tests;

public class MainWindowTests
{
    [Fact]
    public async Task ShowsValidationErrorsInsteadOfStartingWithoutAFile()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessAppBuilder));
        await session.Dispatch(() =>
        {
            var window = new MainWindow();
            window.Show();
            var start = Assert.IsType<Button>(window.FindControl<Button>("StartButton"));

            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var errorPanel = Assert.IsType<Border>(window.FindControl<Border>("ErrorPanel"));
            var errorText = Assert.IsType<TextBlock>(window.FindControl<TextBlock>("ErrorText"));
            Assert.True(errorPanel.IsVisible);
            Assert.Contains("arquivo existente", errorText.Text);
            Assert.True(start.IsEnabled);
            window.Close();
        }, CancellationToken.None);
    }

    [BrokerFact]
    public async Task StartsARealJobAndDisplaysItsFinalCounts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mom-ui-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "Casa e sol\nCASA, casamento\nsol sol\n");
            await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessAppBuilder));
            await session.Dispatch(async () =>
            {
                var window = new MainWindow();
                window.Show();
                Assert.IsType<TextBox>(window.FindControl<TextBox>("FilePathInput")).Text = path;
                Assert.IsType<TextBox>(window.FindControl<TextBox>("KeywordsInput")).Text = "casa, sol";
                Assert.IsType<TextBox>(window.FindControl<TextBox>("BrokerInput")).Text =
                    Environment.GetEnvironmentVariable("MOM_TEST_BROKER_URL");
                var start = Assert.IsType<Button>(window.FindControl<Button>("StartButton"));
                var status = Assert.IsType<TextBlock>(window.FindControl<TextBlock>("StatusBadge"));

                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var stopwatch = Stopwatch.StartNew();
                while (status.Text is not ("CONCLUÍDO" or "ERRO" or "CANCELADO") &&
                       stopwatch.Elapsed < TimeSpan.FromSeconds(30))
                {
                    await Task.Delay(25);
                }

                var error = Assert.IsType<TextBlock>(window.FindControl<TextBlock>("ErrorText"));
                Assert.True(status.Text == "CONCLUÍDO", $"Status: {status.Text}; erro: {error.Text}");
                Assert.Equal("3", Assert.IsType<TextBlock>(window.FindControl<TextBlock>("ProcessedCount")).Text);
                var results = Assert.IsType<ItemsControl>(window.FindControl<ItemsControl>("ResultsList"));
                var rows = Assert.IsAssignableFrom<IEnumerable<WordCountRow>>(results.ItemsSource).ToArray();
                Assert.Equal("2", rows.Single(row => row.Keyword == "casa").CountText);
                Assert.Equal("3", rows.Single(row => row.Keyword == "sol").CountText);
                Assert.True(start.IsEnabled);

                var screenshotPath = Environment.GetEnvironmentVariable("MOM_UI_SCREENSHOT");
                if (!string.IsNullOrWhiteSpace(screenshotPath))
                {
                    var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    frame.Save(screenshotPath, PngBitmapEncoderOptions.Default);
                }

                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public static class HeadlessAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Mom.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
