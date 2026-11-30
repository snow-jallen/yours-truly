using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using YoursTruly.App.ViewModels;
using YoursTruly.App.Views;
using YoursTruly.Core.Diagnostics;

namespace YoursTruly.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime relay && Relay.RelayMode.Current is { } mode)
        {
            mode.Attach(relay);
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = AppServices.Start();
            var looks = new Messaging.Settings.SettingsStore(services.SettingsPath).Load();
            Looks.Apply(looks.Appearance);
            Looks.Apply(looks.TextSize);
            var window = new MainWindow(services);
            desktop.MainWindow = window;
            KeepGoingAfterFailures(window);

            // Deliberately not awaited: the window opens now, and the rail grows a
            // restart button later if there turns out to be anything to restart into.
            window.StartUpdateCheck();

            // If this Mac texts for the user's other computers, make sure that is still
            // going — a reinstall quits it, and opening the app is the natural moment to
            // put that right. Off the UI thread: it starts a process.
            if (OperatingSystem.IsMacOS())
                _ = System.Threading.Tasks.Task.Run(() => new Relay.LaunchAgentRelay().EnsureRunning());
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>An exception nothing caught, on the UI thread, used to close the window
    /// — and a button whose command throws is enough for that, since the toolkit's
    /// async commands rethrow on the UI thread. Losing the window loses whatever the
    /// user was in the middle of, and tells them nothing. So it is written to the log,
    /// marked handled, and said on screen in place of the screen that failed.</summary>
    public static IDisposable KeepGoingAfterFailures(MainWindow window)
    {
        DispatcherUnhandledExceptionEventHandler handler = (_, e) =>
        {
            Log.Failure("app.unhandled", e.Exception);
            e.Handled = true;
            try
            {
                (window.DataContext as MainWindowViewModel)?.ShowFailure(
                    "Something went wrong, and what you were doing may not have finished. "
                    + e.Exception.Message
                    + " If it keeps happening, copy the log from Setup and send it to whoever helps you.");
            }
            catch (Exception failure)
            {
                Log.Failure("app.unhandled.show", failure);
            }
        };
        Dispatcher.UIThread.UnhandledException += handler;
        return new Unsubscribe(() => Dispatcher.UIThread.UnhandledException -= handler);
    }

    private sealed class Unsubscribe(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
