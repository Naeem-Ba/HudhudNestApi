using System.Text.Json;
using System.Text.Json.Serialization;
using HudhudNestApi.Application.Contact.Commands.SubmitContact;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Application.Listings.Validators;
using HudhudNestApi.Application.Users.Commands.UpdateUser;

namespace HudhudNestApi.Application.Tests.Listings;

/// <summary>QA Phase 26, P26-D05: values that only a probe or a paste accident produces must not be stored.</summary>
public sealed class Phase26InputSanityTests
{
    private static readonly UpdatePropertyCommandValidator Validator = new();

    private static readonly JsonSerializerOptions BodyOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static UpdatePropertyCommand Body(string json)
        => JsonSerializer.Deserialize<UpdatePropertyCommand>(json, BodyOptions)!;

    [Fact]
    public void NullIsland_IsRefused()
        => Assert.Contains(
            Validator.Validate(Body("""{"latitude": 0, "longitude": 0}""")).Errors,
            e => e.ErrorCode == "INVALID_COORDINATES");

    [Theory]
    [InlineData(0, 36.29)]
    [InlineData(33.51, 0)]
    [InlineData(33.51, 36.29)]
    [InlineData(52.5, 13.4)] // Berlin is a real place: listings in Germany are allowed
    public void RealCoordinates_AreAccepted(double lat, double lon)
        => Assert.DoesNotContain(
            Validator.Validate(Body(JsonSerializer.Serialize(new { latitude = lat, longitude = lon }))).Errors,
            e => e.ErrorCode == "INVALID_COORDINATES");

    [Theory]
    [InlineData("1900-01-01T00:00:00Z", false)]
    [InlineData("3000-01-01T00:00:00Z", false)]
    [InlineData("2001-06-01T00:00:00Z", true)]   // free for years: an old date is normal
    public void AvailableFrom_MustBeAPlausibleMoveInDate(string value, bool valid)
        => Assert.Equal(
            valid,
            !Validator.Validate(Body($$"""{"availableFrom": "{{value}}"}""")).Errors.Any(e => e.ErrorCode == "DATE_OUT_OF_RANGE"));

    [Fact]
    public void AvailableFrom_Today_And_NextYear_AreAccepted()
    {
        foreach (var date in new[] { DateTime.UtcNow, DateTime.UtcNow.AddYears(1) })
            Assert.DoesNotContain(
                Validator.Validate(Body($$"""{"availableFrom": "{{date:O}}"}""")).Errors,
                e => e.ErrorCode == "DATE_OUT_OF_RANGE");
    }

    [Theory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("street")]
    [InlineData("city")]
    public void HiddenControlCharacters_AreRefused_ButLineBreaksInTextAreStillFine(string field)
    {
        var withControl = Validator.Validate(Body($$"""{"{{field}}": "ab\u0001cd more text"}""")).Errors;
        Assert.Contains(withControl, e => string.Equals(e.PropertyName, field, StringComparison.OrdinalIgnoreCase) && e.ErrorCode == "INVALID_CHARACTER");

        var withNewline = Validator.Validate(Body($$"""{"{{field}}": "line one\nline two\tend"}""")).Errors;
        Assert.DoesNotContain(withNewline, e => e.ErrorCode == "INVALID_CHARACTER");
    }

    [Fact]
    public void ContactForm_RefusesHiddenControlCharacters()
    {
        var validator = new SubmitContactCommandValidator();

        Assert.Contains(validator.Validate(new SubmitContactCommand("Bee\u0001", "b@example.com", "Subject", "Hello there friend", null)).Errors, e => e.PropertyName == "Name");
        Assert.Contains(validator.Validate(new SubmitContactCommand("Bee", "b@example.com", "Sub\u001fject", "Hello there friend", null)).Errors, e => e.PropertyName == "Subject");
        Assert.Contains(validator.Validate(new SubmitContactCommand("Bee", "b@example.com", "Subject", "Hello\u0007 friend", null)).Errors, e => e.PropertyName == "Message");
        Assert.Empty(validator.Validate(new SubmitContactCommand("Bee", "b@example.com", "Subject", "Hello\nthere friend", null)).Errors);
    }

    [Fact]
    public void ProfileNames_RefuseHiddenControlCharacters()
    {
        var validator = new UpdateUserCommandValidator();
        var command = new UpdateUserCommand(Guid.NewGuid(), "A\u0001li", null, null, null, null, null, null, null);

        Assert.Contains(validator.Validate(command).Errors, e => e.PropertyName == "FirstName" && e.ErrorCode == "INVALID_CHARACTER");
        Assert.Empty(validator.Validate(command with { FirstName = "Ali" }).Errors);
    }
}
