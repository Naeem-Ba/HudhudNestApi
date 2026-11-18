using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Pricing;
using HudhudNestApi.Domain.Valuation.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Valuation;

/// <summary>
/// Valuation audit 2026-11-17 (P0): the request's automatic estimate is the area price statistics, in one stated
/// currency, from the real endpoint down to the database — the same numbers GET /api/price-estimates gives.
/// </summary>
[Trait("Feature", "Valuation")]
public sealed class ValuationEstimateIntegrationTests : IClassFixture<ValuationApiTestFactory>, IAsyncLifetime
{
    private readonly ValuationApiTestFactory _factory;

    public ValuationEstimateIntegrationTests(ValuationApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "A request in an area with statistics gets the price-estimate range in USD and is completed at once")]
    public async Task Estimate_ComesFromAreaStatistics_InOneCurrency()
    {
        var governorateId = await _factory.SeedGovernorateAsync();
        var propertyTypeId = await _factory.SeedPropertyTypeAsync();
        var computedAt = new DateTime(2026, 11, 18, 6, 0, 0, DateTimeKind.Utc);
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            db.AreaPriceStats.Add(AreaPriceStat.Create(
                governorateId, null, propertyTypeId, PriceKind.Sale, sampleCount: 12, excludedCount: 2,
                p25: 800m, median: 1_000m, p75: 1_250m, EstimateConfidence.Low,
                oldest: computedAt.AddDays(-60), newest: computedAt.AddDays(-1), computedAt: computedAt));
            await db.SaveChangesAsync();
        });

        var client = _factory.CreateClient();
        var body = new { governorateId, propertyTypeId, area = 100m, requestType = "ForSale" };

        var response = await client.PostAsJsonAsync("/api/ValuationInquiries", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<Created>();

        Assert.NotNull(created);
        Assert.Equal("Completed", created!.Status);
        Assert.False(created.RequiresOfficeValuation);
        Assert.True(created.Estimate.Available);
        Assert.Equal("USD", created.Estimate.CurrencyCode);
        Assert.Equal(80_000m, created.Estimate.Low);
        Assert.Equal(100_000m, created.Estimate.Mid);
        Assert.Equal(125_000m, created.Estimate.High);
        Assert.Equal(12, created.Estimate.SampleCount);
        Assert.Equal("Low", created.Estimate.Confidence);

        // Old app versions read the same numbers through FastPath, with the currency named.
        Assert.Equal(80_000m, created.FastPath.MinPrice);
        Assert.Equal("USD", created.FastPath.Source);
        Assert.Null(created.FastPath.Disclaimer);

        // Same numbers as the public price-estimate endpoint.
        var direct = await client.GetFromJsonAsync<EstimatePart>(
            $"/api/price-estimates?kind=Sale&governorateId={governorateId}&propertyTypeId={propertyTypeId}&area=100");
        Assert.Equal(created.Estimate.Low, direct!.Low);
        Assert.Equal(created.Estimate.High, direct.High);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var stored = await db.ValuationInquiries.SingleAsync(i => i.Id == created.InquiryId);
            Assert.Equal(ValuationInquiryStatus.Completed, stored.Status);
        });
    }

    [Theory(DisplayName = "A request without a type or a size, or for rent and sale together, is refused before anything is stored")]
    [InlineData(false, true, "ForSale")]
    [InlineData(true, false, "ForSale")]
    [InlineData(true, true, "ForRentAndSale")]
    public async Task IncompleteRequest_Is422(bool withType, bool withArea, string requestType)
    {
        var governorateId = await _factory.SeedGovernorateAsync();
        var propertyTypeId = await _factory.SeedPropertyTypeAsync();

        var response = await _factory.CreateClient().PostAsJsonAsync("/api/ValuationInquiries", new
        {
            governorateId,
            propertyTypeId = withType ? propertyTypeId : (int?)null,
            area = withArea ? 100m : (decimal?)null,
            requestType,
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await _factory.InScopeAsync(async services =>
            Assert.False(await services.GetRequiredService<AppDbContext>().ValuationInquiries.AnyAsync(i => i.GovernorateId == governorateId)));
    }

    private sealed record Created(
        Guid InquiryId, string Status, bool RequiresOfficeValuation, EstimatePart Estimate, FastPathPart FastPath);
    private sealed record EstimatePart(
        bool Available, string CurrencyCode, decimal? Low, decimal? Mid, decimal? High, int SampleCount, string? Confidence);
    private sealed record FastPathPart(decimal? MinPrice, string Source, string? Disclaimer);
}
