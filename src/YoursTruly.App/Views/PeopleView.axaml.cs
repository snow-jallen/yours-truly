using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using YoursTruly.App.ViewModels;

namespace YoursTruly.App.Views;

public partial class PeopleView : UserControl
{
    private PeopleViewModel? _model;
    private IInputElement? _returnTo;

    public PeopleView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) => Watch(DataContext as PeopleViewModel);
        if (this.FindControl<Grid>("Body") is { } body)
            body.SizeChanged += (_, e) => FitEditor(e.NewSize.Width);
    }

    /// <summary>The editor takes a share of the width rather than a fixed 310, so at the
    /// smallest window the list beside it still has room for a name and its chips.</summary>
    private void FitEditor(double width)
    {
        _bodyWidth = width;
        if (this.FindControl<Border>("Editor") is not { } editor
            || this.FindControl<Border>("ListCard") is not { } list) return;

        // Too narrow for both side by side — the smallest window — and the editor
        // takes the whole width while it is open, rather than squeezing the list into
        // a column of ellipses.
        var alone = width < NarrowestSideBySide && _model?.IsEditing == true;
        list.IsVisible = !alone;
        editor.Width = alone ? Math.Max(0, width - 14) : Math.Clamp(width * 0.36, 250, 330);
    }

    private const double NarrowestSideBySide = 760;
    private double _bodyWidth;

    private void Watch(PeopleViewModel? model)
    {
        if (_model is not null) _model.PropertyChanged -= OnModelChanged;
        _model = model;
        if (_model is not null) _model.PropertyChanged += OnModelChanged;
    }

    /// <summary>Opening the editor puts the cursor in its first box, and closing it puts
    /// the cursor back where it was — so somebody using the keyboard is never left
    /// somewhere they cannot see, or sent back to the top of the window.</summary>
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PeopleViewModel.Editing) || _model is null) return;
        FitEditor(_bodyWidth);
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;

        if (_model.Editing is { } editor)
        {
            _returnTo ??= focus?.GetFocusedElement();
            var first = editor.CanRename ? "LastNameBox" : "EmailBox";
            Dispatcher.UIThread.Post(() => this.FindControl<TextBox>(first)?.Focus(), DispatcherPriority.Loaded);
            return;
        }

        var back = _returnTo is Control { IsEffectivelyVisible: true } c && TopLevel.GetTopLevel(c) is not null
            ? c
            : (Control?)this.FindControl<TextBox>("SearchBox");
        _returnTo = null;
        Dispatcher.UIThread.Post(() => back?.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Opening a row by double-clicking it is what people try first; the Edit
    /// button stays for anyone who does not.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: PersonRow row })
        {
            row.EditCommand.Execute(null);
            e.Handled = true;
        }
    }
}
