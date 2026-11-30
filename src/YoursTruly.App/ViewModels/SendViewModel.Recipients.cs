using CommunityToolkit.Mvvm.ComponentModel;

namespace YoursTruly.App.ViewModels;

/// <summary>The list of people down the left of the Send screen: what its headings say,
/// which of its columns are worth showing, and whether the filters above it make sense.
/// Kept apart from the composing and sending, which is the rest of this class.</summary>
public sealed partial class SendViewModel
{
    /// <summary>The words on the sortable headings, with which way the list runs.</summary>
    public SortHeaders Headers { get; } = new();

    /// <summary>Whether anybody has an age or a birthday at all. A list without either
    /// gets two columns of dashes otherwise, and at the narrowest window their headings
    /// ran into each other.</summary>
    [ObservableProperty] private bool _hasAges;
    [ObservableProperty] private bool _hasBirthdays;

    /// <summary>"Type a number" when an age box holds something that is not one. The
    /// filter quietly ignored it before, so typing "thirty" looked like it worked.</summary>
    [ObservableProperty] private string _ageProblem = "";

    public bool HasAgeProblem => AgeProblem.Length > 0;

    partial void OnAgeProblemChanged(string value) => OnPropertyChanged(nameof(HasAgeProblem));

    private void RefreshColumns()
    {
        HasAges = _all.Any(p => p.Age is not null);
        HasBirthdays = _all.Any(p => p.BirthMonth is not null && p.BirthDay is not null);
        AgeProblem = NotANumber(MinAge) || NotANumber(MaxAge)
            ? "Type a number for the age, such as 18."
            : "";
        Headers.Update(_sort);
    }

    private static bool NotANumber(string typed) =>
        typed.Trim().Length > 0 && !int.TryParse(typed.Trim(), out _);
}
