using System.Text.Json;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Domain.Enums;
using Microsoft.Extensions.Options;
using Moq;

namespace HudhudNestApi.Application.Tests.Ai;

public sealed class ModelIntentTests
{
    private static string Json(object? place = null, string kind = "search", string? listingType = null, string? propertyType = null,
        int? minRooms = null, decimal? minPrice = null, decimal? maxPrice = null, string? currency = null,
        int? floorFrom = null, string? sort = null, bool? elevator = null, string[]? keywords = null,
        string? answerLanguage = null, decimal? minArea = null, decimal? maxArea = null)
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["listingType"] = listingType,
            ["propertyType"] = propertyType,
            ["place"] = place,
            ["minRooms"] = minRooms,
            ["maxRooms"] = null,
            ["minPrice"] = minPrice,
            ["maxPrice"] = maxPrice,
            ["currency"] = currency,
            ["minArea"] = minArea,
            ["maxArea"] = maxArea,
            ["floorFrom"] = floorFrom,
            ["floorTo"] = null,
            ["floorMode"] = null,
            ["elevator"] = elevator,
            ["balcony"] = null,
            ["parking"] = null,
            ["sort"] = sort,
            ["answerLanguage"] = answerLanguage,
            ["refinesPrevious"] = false,
            ["keywords"] = keywords ?? []
        });

    [Fact]
    public void Valid_answer_maps_to_an_intent()
    {
        const string message = "بدي شقة آجار بالمزة تلات غرف مو أرضي مع مصعد لحد 300 دولار";
        var intent = ModelIntent.Parse(
            Json("المزة", listingType: "rent", propertyType: "apartment", minRooms: 3, maxPrice: 300, currency: "USD", floorFrom: 1, elevator: true),
            message);

        Assert.NotNull(intent);
        Assert.Equal(AiIntentKind.Search, intent!.Kind);
        Assert.Equal(ListingType.ForRent, intent.ListingType);
        Assert.Equal("apartment", intent.PropertyTypeCode);
        Assert.Equal("المزة", intent.PlaceCandidates[0]);
        Assert.True(intent.PlaceMarked);
        Assert.Equal(3, intent.MinRooms);
        Assert.Equal(300m, intent.MaxPrice);
        Assert.Equal("USD", intent.CurrencyCode);
        Assert.False(intent.CurrencyGuessed);
        Assert.Equal(1, intent.FloorFrom);
        Assert.True(intent.HasElevator);
    }

    [Theory]
    [InlineData("شقة للإيجار", "دمشق")]                     // place the person never wrote
    [InlineData("apartment for rent in Homs", "Damascus")]  // a different city
    [InlineData("Wohnung in Aleppo", "Aleppo Damaskus")]    // one invented word is enough to refuse it
    public void Place_that_is_not_in_the_message_is_dropped(string message, string place)
    {
        var intent = ModelIntent.Parse(Json(place, propertyType: "apartment"), message);
        Assert.NotNull(intent);
        Assert.Empty(intent!.PlaceCandidates);
        Assert.False(intent.PlaceMarked);
    }

    [Theory]
    [InlineData("بدي بيت آجار بالمزة", "المزة")]
    [InlineData("شقة والمالكي", "المالكي")]
    [InlineData("Halep'te satılık daire", "Halep")]
    [InlineData("apartment in Bab Touma", "Bab Touma")]
    public void Place_copied_from_the_message_is_kept_even_with_a_glued_prefix(string message, string place)
    {
        var intent = ModelIntent.Parse(Json(place, propertyType: "apartment"), message);
        Assert.Equal(place, Assert.Single(intent!.PlaceCandidates.Take(1)));
    }

    [Fact]
    public void Keywords_must_also_come_from_the_message()
    {
        var intent = ModelIntent.Parse(Json(propertyType: "apartment", keywords: ["مفروشة", "إطلالة بحرية", "مسبح"]), "شقة مفروشة للإيجار");
        Assert.Equal(["مفروشة"], intent!.Keywords);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{\"kind\":\"delete-everything\"}")]
    [InlineData("[1,2,3]")]
    public void Unusable_answer_is_null_so_the_rules_answer(string json)
        => Assert.Null(ModelIntent.Parse(json, "شقة في دمشق"));

    [Fact]
    public void Values_outside_the_allowed_sets_are_dropped()
    {
        var json = Json(listingType: "lease", propertyType: "castle", currency: "BTC", sort: "random", answerLanguage: "fr",
            minRooms: 500, minPrice: -5, minArea: 5_000_000);
        var intent = ModelIntent.Parse(json, "castle lease BTC")!;

        Assert.Null(intent.ListingType);
        Assert.Null(intent.PropertyTypeCode);
        Assert.Null(intent.CurrencyCode);
        Assert.Null(intent.SortBy);
        Assert.Null(intent.RequestedLanguage);
        Assert.Null(intent.MinRooms);
        Assert.Null(intent.MinPrice);
        Assert.Null(intent.MinArea);
        Assert.Equal(AiIntentKind.Unclear, intent.Kind); // a "search" with nothing usable asks instead
    }

    [Fact]
    public void Price_without_a_written_currency_is_shown_as_a_guess_like_the_rules_do()
    {
        var small = ModelIntent.Parse(Json(propertyType: "apartment", maxPrice: 300), "شقة لحد 300")!;
        Assert.Equal("USD", small.CurrencyCode);
        Assert.True(small.CurrencyGuessed);

        var large = ModelIntent.Parse(Json(propertyType: "apartment", maxPrice: 2_000_000), "شقة لحد 2 مليون")!;
        Assert.Equal("SYP", large.CurrencyCode);
        Assert.True(large.CurrencyGuessed);
    }

    [Fact]
    public void Swapped_range_is_put_in_order()
    {
        var intent = ModelIntent.Parse(Json(propertyType: "apartment", minPrice: 80000, maxPrice: 50000, currency: "USD", minArea: 200, maxArea: 100), "x")!;
        Assert.Equal(50000m, intent.MinPrice);
        Assert.Equal(80000m, intent.MaxPrice);
        Assert.Equal(100m, intent.MinArea);
        Assert.Equal(200m, intent.MaxArea);
    }

    [Fact]
    public void Schema_requires_every_field_and_allows_nothing_else()
    {
        using var schema = JsonDocument.Parse(ModelIntent.JsonSchema);
        var root = schema.RootElement;
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        var properties = root.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();
        var required = root.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToHashSet();
        Assert.Equal(properties, required!);
        Assert.Equal(21, properties.Count);
        Assert.DoesNotContain(properties, p => p.Contains("phone", StringComparison.OrdinalIgnoreCase) || p.Contains("user", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Only_the_message_itself_goes_to_the_model()
        => Assert.Equal("شقة في دمشق", ModelIntent.BuildUserContent("شقة في دمشق"));
}

public sealed class AiIntentResolverTests
{
    private sealed class FakeModel(bool available, ChatResult result) : IChatModelProvider
    {
        public List<ChatRequest> Requests { get; } = [];
        public string Name => "fake";
        public bool IsAvailable => available;

        public Task<ChatResult> CompleteAsync(ChatRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(result);
        }
    }

    private static AiIntentResolver Create(FakeModel model, string mode)
    {
        var options = new Mock<IOptionsMonitor<HudhudAiOptions>>();
        options.Setup(o => o.CurrentValue).Returns(new HudhudAiOptions { ModelMode = mode });
        return new AiIntentResolver(new RuleBasedIntentExtractor(), model, options.Object);
    }

    private const string ModelAnswer =
        """{"kind":"search","listingType":"sale","propertyType":"villa","place":"Yafour","minRooms":null,"maxRooms":null,"minPrice":null,"maxPrice":null,"currency":null,"minArea":null,"maxArea":null,"floorFrom":null,"floorTo":null,"floorMode":null,"elevator":null,"balcony":null,"parking":null,"sort":null,"answerLanguage":null,"refinesPrevious":false,"keywords":[]}""";

    private static ChatResult Ok => new(ModelAnswer, new ChatUsage(100, 40, TimeSpan.FromSeconds(1), "fake"), null);

    [Theory]
    [InlineData(AiModelModes.Off)]
    [InlineData("anything-else")]
    public async Task Off_never_asks_the_model(string mode)
    {
        var model = new FakeModel(true, Ok);
        var resolved = await Create(model, mode).ResolveAsync("villa for sale in Yafour", default);
        Assert.Empty(model.Requests);
        Assert.Equal(AiIntentSource.Rules, resolved.Source);
    }

    [Fact]
    public async Task Unavailable_model_is_never_asked()
    {
        var model = new FakeModel(false, Ok);
        var resolved = await Create(model, AiModelModes.Primary).ResolveAsync("villa for sale in Yafour", default);
        Assert.Empty(model.Requests);
        Assert.Equal(AiIntentSource.Rules, resolved.Source);
    }

    [Fact]
    public async Task WhenUnclear_asks_only_for_messages_the_rules_do_not_understand()
    {
        var model = new FakeModel(true, Ok);
        var resolver = Create(model, AiModelModes.WhenUnclear);

        var understood = await resolver.ResolveAsync("apartment for rent in Damascus", default);
        Assert.Empty(model.Requests);
        Assert.Equal(AiIntentSource.Rules, understood.Source);

        var rules = new RuleBasedIntentExtractor();
        var message = new[] { "بدي", "the", "und", "ok", "bitte", "please" }.First(m => rules.Extract(m).Kind == AiIntentKind.Unclear);
        var unclear = await resolver.ResolveAsync(message, default);
        Assert.Single(model.Requests);
        Assert.Equal(AiIntentSource.Model, unclear.Source);
    }

    [Fact]
    public async Task Primary_uses_the_model_answer()
    {
        var model = new FakeModel(true, Ok);
        var resolved = await Create(model, AiModelModes.Primary).ResolveAsync("villa for sale in Yafour", default);

        Assert.Equal(AiIntentSource.Model, resolved.Source);
        Assert.Equal("villa", resolved.Intent.PropertyTypeCode);
        var request = Assert.Single(model.Requests);
        Assert.Equal(["system", "user"], request.Messages.Select(m => m.Role));
        Assert.Equal("villa for sale in Yafour", request.Messages[1].Content);
        Assert.Equal(ModelIntent.JsonSchema, request.JsonSchema);
    }

    [Theory]
    [InlineData(ChatFailureKind.Timeout)]
    [InlineData(ChatFailureKind.Overloaded)]
    [InlineData(ChatFailureKind.Transient)]
    public async Task Model_failure_falls_back_to_the_rules(ChatFailureKind failure)
    {
        var model = new FakeModel(true, ChatResult.Fail(failure));
        var resolved = await Create(model, AiModelModes.Primary).ResolveAsync("apartment for rent in Damascus", default);

        Assert.Equal(AiIntentSource.RulesAfterModelFailure, resolved.Source);
        Assert.Equal("apartment", resolved.Intent.PropertyTypeCode);
    }

    [Fact]
    public async Task Answer_outside_the_schema_falls_back_to_the_rules()
    {
        var model = new FakeModel(true, new ChatResult("Sure! Here are some great villas…", null, null));
        var resolved = await Create(model, AiModelModes.Primary).ResolveAsync("apartment for rent in Damascus", default);
        Assert.Equal(AiIntentSource.RulesAfterModelFailure, resolved.Source);
    }
}
