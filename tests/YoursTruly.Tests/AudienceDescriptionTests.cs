using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class AudienceDescriptionTests
{
    [Fact]
    public void Nothing_chosen_is_everyone_active() =>
        Assert.Equal("Everyone active (427)", AudienceDescription.Describe(427));

    [Fact]
    public void Says_every_filter_that_chose_them()
    {
        Assert.Equal("Choir or Youth leaders, Email, birthdays in Mar, ages 12–any, matching “ash” (3)",
            AudienceDescription.Describe(3, ["Choir", "Youth leaders"], "Email", "Mar", "12", "", " ash "));
        Assert.Equal("ages any–18 (9)", AudienceDescription.Describe(9, maxAge: "18"));
    }
}
