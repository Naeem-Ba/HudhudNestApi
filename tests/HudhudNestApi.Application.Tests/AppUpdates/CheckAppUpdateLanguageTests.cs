using HudhudNestApi.Application.AppUpdates.Queries.CheckAppUpdate;
using HudhudNestApi.Domain.AppUpdates.Enums;
using Xunit;

namespace HudhudNestApi.Application.Tests.AppUpdates;

public sealed class CheckAppUpdateLanguageTests
{
    [Theory(DisplayName = "The app-update check accepts the four interface languages and no others")]
    [InlineData(null, true)]
    [InlineData("ar", true)]
    [InlineData("en", true)]
    [InlineData("de", true)]
    [InlineData("tr", true)]
    [InlineData("fr", false)]
    [InlineData("TR", false)] // the client sends the lower-case code; the rule has never been case-insensitive
    public void Validator_Languages(string? language, bool valid)
    {
        var result = new CheckAppUpdateQueryValidator().Validate(new CheckAppUpdateQuery(AppPlatform.Android, "1.2.3", language));

        Assert.Equal(valid, result.IsValid);
    }
}
