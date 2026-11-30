using CommunityToolkit.Mvvm.ComponentModel;
using YoursTruly.Core.Domain;

namespace YoursTruly.App.ViewModels;

/// <summary>The words on a list's sortable headings, and what a screen reader says for
/// each, kept in step with the order the list is in. One of these per list.</summary>
public sealed partial class SortHeaders : ObservableObject
{
    public SortHeaders() => Update(AudienceSort.ByName);

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _nameSpoken = "";
    [ObservableProperty] private string _age = "";
    [ObservableProperty] private string _ageSpoken = "";
    [ObservableProperty] private string _birthday = "";
    [ObservableProperty] private string _birthdaySpoken = "";
    [ObservableProperty] private string _channel = "";
    [ObservableProperty] private string _channelSpoken = "";

    public void Update(AudienceSort sort)
    {
        Name = SortHeading.Label(AudienceSortKey.Name, "NAME", sort);
        NameSpoken = SortHeading.Spoken(AudienceSortKey.Name, "Name", sort);
        Age = SortHeading.Label(AudienceSortKey.Age, "AGE", sort);
        AgeSpoken = SortHeading.Spoken(AudienceSortKey.Age, "Age", sort);
        Birthday = SortHeading.Label(AudienceSortKey.Birthday, "BIRTHDAY", sort);
        BirthdaySpoken = SortHeading.Spoken(AudienceSortKey.Birthday, "Birthday", sort);
        Channel = SortHeading.Label(AudienceSortKey.Channel, "SEND BY", sort);
        ChannelSpoken = SortHeading.Spoken(AudienceSortKey.Channel, "Send by", sort);
    }
}
