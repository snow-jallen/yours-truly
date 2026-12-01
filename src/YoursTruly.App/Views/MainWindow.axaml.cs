using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using YoursTruly.App.Sending;
using YoursTruly.App.ViewModels;
using YoursTruly.Core.Diagnostics;

namespace YoursTruly.App.Views;

public partial class MainWindow : Window, IFilePicker, IClipboardWriter, IDatabasePicker
{
    private MainWindowViewModel? _model;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FitToScreen();
        ApplyScale();
        Looks.ScaleChanged += ApplyScale;
        Closed += (_, _) => Looks.ScaleChanged -= ApplyScale;
    }

    /// <summary>1400 × 900 is more than a small laptop has. The first window takes at
    /// most nine-tenths of the screen it opens on, so it is never born hanging off the
    /// bottom with its own buttons out of reach.</summary>
    private void FitToScreen()
    {
        if (Screens?.Primary is not { } screen) return;
        var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
        Width = Math.Max(MinWidth, Math.Min(Width, area.Width * 0.92));
        Height = Math.Max(MinHeight, Math.Min(Height, area.Height * 0.92));
    }

    /// <summary>Draws everything at the text size chosen in Setup.</summary>
    private void ApplyScale()
    {
        if (this.FindControl<LayoutTransformControl>("Scaler") is { } scaler)
            scaler.LayoutTransform = Math.Abs(Looks.Scale - 1) < 0.001
                ? null
                : new Avalonia.Media.ScaleTransform(Looks.Scale, Looks.Scale);
    }

    public MainWindow(AppServices services, IUpdates? updates = null, SendSession? session = null) : this()
    {
        _model = new MainWindowViewModel(services, this, this, updates, session);
        DataContext = _model;
        _model.CloseNow += () =>
        {
            _closingAnyway = true;
            Close();
        };
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Current)) MarkRail();
        };
        FirstScreen = Show(m => m.OpenFirstScreenAsync());
    }

    /// <summary>Set once the user has chosen to stop a running send and close, so the
    /// second Closing goes through.</summary>
    private bool _closingAnyway;

    /// <summary>Closing in the middle of a send cuts it off, so the window asks first —
    /// in the window, not in a dialog box of the system's — and stays open until it
    /// has an answer.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closingAnyway && _model is not null && !_model.MayClose()) e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>Finishes when the first screen has been chosen and loaded. Tests wait on
    /// it; the app has no need to.</summary>
    public Task FirstScreen { get; } = Task.CompletedTask;

    /// <summary>Keeps the rail on the screen actually showing. Clicking a button marks
    /// it on its own, but the window can also open on Send, and the rail must say so.</summary>
    private void MarkRail()
    {
        var button = _model?.Current switch
        {
            PeopleViewModel => "NavPeople",
            GroupsViewModel => "NavGroups",
            SendViewModel => "NavSend",
            ChangesViewModel => "NavChanges",
            HistoryViewModel => "NavHistory",
            SetupViewModel => "NavSetup",
            _ => null,
        };
        if (button is not null && this.FindControl<RadioButton>(button) is { } nav) nav.IsChecked = true;
    }

    /// <summary>Starts the background look for a newer version. Called by App rather
    /// than from the constructor, so a window built directly — as the tests build it —
    /// never reaches for the network unless the test asks it to.</summary>
    public void StartUpdateCheck() => _ = _model?.CheckForUpdateAsync();

    public async Task<string?> PickPdfAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a file of people",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("A file of people") { Patterns = ["*.pdf", "*.csv", "*.xlsx", "*.tsv"] },
                new FilePickerFileType("PDF") { Patterns = ["*.pdf"] },
                new FilePickerFileType("Spreadsheet") { Patterns = ["*.csv", "*.xlsx", "*.tsv"] },
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static FilePickerFileType AppDatabase =>
        new("Yours Truly list") { Patterns = ["*.db"] };

    public async Task<string?> PickExistingAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a Yours Truly list",
            AllowMultiple = false,
            FileTypeFilter = [AppDatabase],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public Task<string?> PickNewAsync() => PickNewAsync(IDatabasePicker.PlainName);

    public async Task<string?> PickNewAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Where should the new list be kept?",
            SuggestedFileName = suggestedName,
            DefaultExtension = "db",
            FileTypeChoices = [AppDatabase],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task CopyAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null) await clipboard.SetTextAsync(text);
    }

    private async void OnPeople(object? sender, RoutedEventArgs e) => await Show(m => m.ShowPeopleAsync());
    private async void OnGroups(object? sender, RoutedEventArgs e) => await Show(m => m.ShowGroupsAsync());
    private async void OnSend(object? sender, RoutedEventArgs e) => await Show(m => m.ShowSendAsync());
    private async void OnChanges(object? sender, RoutedEventArgs e) => await Show(m => m.ShowChangesAsync());
    private async void OnHistory(object? sender, RoutedEventArgs e) => await Show(m => m.ShowHistoryAsync());
    private void OnSetup(object? sender, RoutedEventArgs e) => _model?.ShowSetup();

    /// <summary>A screen that cannot load is not a reason to take the whole window
    /// down, which is what an unhandled exception in an async void handler would do.</summary>
    private async Task Show(Func<MainWindowViewModel, Task> open)
    {
        if (_model is null) return;
        try
        {
            await open(_model);
        }
        catch (Exception failure)
        {
            Log.Failure("screen.open", failure);
            _model.Current = new ScreenFailedViewModel(ScreenFailedViewModel.Plain);
        }
    }
}
