using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Data;

namespace YoursTruly.App.ViewModels;

/// <summary>"Choose how these people hear from you", for everybody the list is showing.
///
/// Kept apart from the rest of the People screen because it is one button with one
/// job: after a first import nobody has a channel chosen, and ticking one beside each
/// of four hundred names is not a reasonable thing to ask. Pressed by the user, never
/// done by an import.</summary>
public sealed partial class PeopleViewModel
{
    public IReadOnlyList<ChannelRuleChoice> ChannelRuleOptions => ChannelRuleChoice.All;

    [ObservableProperty] private string _channelsLine = "";
    private IReadOnlyDictionary<Guid, ChannelSet>? _channelsBefore;

    public bool HasChannelsLine => ChannelsLine.Length > 0;
    public bool CanUndoChannels => _channelsBefore is { Count: > 0 };

    partial void OnChannelsLineChanged(string value) => OnPropertyChanged(nameof(HasChannelsLine));

    [RelayCommand]
    private async Task ChooseChannelsAsync(ChannelRuleChoice? choice)
    {
        if (choice is null) return;
        var shown = Rows.Select(r => r.Id).ToList();
        if (shown.Count == 0) { ChannelsLine = "Nobody is showing to choose for."; return; }

        try
        {
            await using var db = Services.Db();
            var chosen = await new DirectoryService(db).SetChannelsAsync(shown, choice.Rule);
            _channelsBefore = chosen.Before;
            ChannelsLine = chosen.Description;
            Log.Record("channels.choose", Log.Details(
                ("screen", "people"), ("rule", choice.Rule.ToString()),
                ("email", chosen.Email), ("text", chosen.Text), ("leftAlone", chosen.LeftAlone)));
            await LoadAsync();
        }
        catch (Exception e)
        {
            Log.Failure("channels.choose", e);
            ChannelsLine = "That could not be saved, so nothing was changed. Try again, or choose beside each name.";
        }
        OnPropertyChanged(nameof(CanUndoChannels));
    }

    [RelayCommand]
    private async Task UndoChannelsAsync()
    {
        if (_channelsBefore is not { Count: > 0 } before) return;
        try
        {
            await using var db = Services.Db();
            await new DirectoryService(db).RestoreChannelsAsync(before);
            ChannelsLine = "Put back how everybody was before.";
            Log.Record("channels.undo", Log.Details(("screen", "people"), ("people", before.Count)));
            await LoadAsync();
        }
        catch (Exception e)
        {
            Log.Failure("channels.undo", e);
            ChannelsLine = "That could not be undone. Change the channels beside each name instead.";
        }
        _channelsBefore = null;
        OnPropertyChanged(nameof(CanUndoChannels));
    }
}
