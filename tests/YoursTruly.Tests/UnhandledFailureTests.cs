using Avalonia.Threading;
using YoursTruly.App;
using YoursTruly.App.ViewModels;
using YoursTruly.App.Views;

namespace YoursTruly.Tests;

/// <summary>A failure nothing caught, on the UI thread, is said on screen rather than
/// closing the window.</summary>
public sealed class UnhandledFailureTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-unhandled-{Guid.NewGuid():N}");

    [Fact]
    public Task A_command_that_throws_shows_what_went_wrong_instead_of_closing_the_window()
    {
        // See UserInterfaceTests.InWindow for why this returns a value.
        Func<Task<int>> action = async () =>
        {
            Directory.CreateDirectory(_folder);
            var services = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            var window = new MainWindow(services);
            window.Show();
            await window.FirstScreen;
            var model = (MainWindowViewModel)window.DataContext!;

            using (App.App.KeepGoingAfterFailures(window))
            {
                Dispatcher.UIThread.Post(() => throw new InvalidOperationException("The kettle is on fire."));
                Dispatcher.UIThread.RunJobs();
            }

            var shown = Assert.IsType<ScreenFailedViewModel>(model.Current);
            Assert.Contains("The kettle is on fire.", shown.Message, StringComparison.Ordinal);
            Assert.StartsWith("Something went wrong", shown.Message, StringComparison.Ordinal);
            window.Close();
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(action, CancellationToken.None);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }
}
