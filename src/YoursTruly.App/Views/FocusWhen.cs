using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace YoursTruly.App.Views;

/// <summary>Moves the keyboard to a control when a panel it is in opens, and back to
/// wherever it was when the panel closes. <c>views:FocusWhen.Open="{Binding SavingGroup}"</c>
/// on the first box of the panel is all it takes.
///
/// Without it, opening a panel from the keyboard leaves the cursor on the button that
/// opened it, so the next key types nothing; and closing one drops focus to the top of
/// the window, a long way from where the person was.</summary>
public static class FocusWhen
{
    public static readonly AttachedProperty<bool> OpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Open", typeof(FocusWhen));

    private static readonly AttachedProperty<IInputElement?> ReturnToProperty =
        AvaloniaProperty.RegisterAttached<Control, IInputElement?>("ReturnTo", typeof(FocusWhen));

    public static bool GetOpen(Control control) => control.GetValue(OpenProperty);
    public static void SetOpen(Control control, bool value) => control.SetValue(OpenProperty, value);

    static FocusWhen()
    {
        OpenProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            var focus = TopLevel.GetTopLevel(control)?.FocusManager;
            if (e.NewValue is true)
            {
                control.SetValue(ReturnToProperty, focus?.GetFocusedElement());
                Dispatcher.UIThread.Post(() => control.Focus(), DispatcherPriority.Loaded);
                return;
            }

            if (control.GetValue(ReturnToProperty) is Control { IsEffectivelyVisible: true } back
                && TopLevel.GetTopLevel(back) is not null)
                Dispatcher.UIThread.Post(() => back.Focus(), DispatcherPriority.Loaded);
            control.SetValue(ReturnToProperty, null);
        });
    }
}
