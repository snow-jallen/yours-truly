using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace YoursTruly.App.Views;

public partial class SendView : UserControl
{
    public SendView()
    {
        AvaloniaXamlLoader.Load(this);
        if (this.FindControl<ScrollViewer>("WhoScroller") is not { } scroller) return;
        scroller.SizeChanged += (_, _) => FitWho();
        foreach (var name in (string[])["Filters", "SelectionBar", "MatchLine"])
            if (this.FindControl<Control>(name) is { } part) part.SizeChanged += (_, _) => FitWho();
    }

    /// <summary>The room the list of people is always given, however short the window:
    /// a heading and three or four people, so ticking somebody never needs a bigger one.</summary>
    private const double ListFloor = 210;

    /// <summary>Fills the height the window gives — so the list takes up any extra — but
    /// never less than the filters, the selection bar and <see cref="ListFloor"/> need.
    /// Below that the column scrolls as a whole, instead of the list being squeezed
    /// under the filters until not a single person shows.</summary>
    private void FitWho()
    {
        if (this.FindControl<ScrollViewer>("WhoScroller") is not { } scroller
            || this.FindControl<Grid>("Who") is not { } who) return;

        double Tall(string name) => this.FindControl<Control>(name) is { IsVisible: true } c
            ? c.Bounds.Height + c.Margin.Top + c.Margin.Bottom
            : 0;

        var floor = Tall("Filters") + Tall("SelectionBar") + Tall("MatchLine") + ListFloor;
        var height = Math.Max(scroller.Bounds.Height, floor);
        if (double.IsNaN(who.Height) || Math.Abs(who.Height - height) > 0.5) who.Height = height;
    }
}
