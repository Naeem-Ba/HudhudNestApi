using System.Diagnostics.Metrics;
using HudhudNestApi.Application.Common.Observability;
using Xunit;

namespace HudhudNestApi.Observability.Tests;

/// <summary>
/// QA Phase 21 (P21-D03, P21-D05): the alert rules query series like hudhudnest_email_send_total. They only exist when
/// the counter below is unit-less (the exporter appends a unit to the name) and carries the label the rule filters on.
/// </summary>
public sealed class AlertedMetricsTests
{
    [Theory]
    [InlineData("hudhudnest.email.send", "outcome")]
    [InlineData("auth.otp.send", "outcome")]
    [InlineData("auth.password_breach_screening", "outcome")]
    [InlineData("hudhudnest.rate_limiter.fail_closed", null)]
    [InlineData("hudhudnest.redis.feature_degraded", "feature")]
    [InlineData("hudhudnest.client.errors", "kind")]
    [InlineData("hudhudnest.ai.model.calls", "outcome")]
    public void Alerted_counter_is_unitless_and_labelled(string instrumentName, string? label)
    {
        var seen = new List<(string Unit, string[] Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ApplicationTelemetry.MeterName && instrument.Name == instrumentName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            seen.Add((instrument.Unit ?? string.Empty, tags.ToArray().Select(t => t.Key).ToArray())));
        listener.Start();

        ApplicationTelemetry.RecordEmailSend("failed");
        ApplicationTelemetry.RecordOtpSend("Sms", "daily_cap");
        ApplicationTelemetry.RecordPasswordBreachScreening("unavailable");
        ApplicationTelemetry.RecordRateLimiterFailClosed();
        ApplicationTelemetry.RecordRedisFeatureDegraded("rate_limit_fallback");
        ApplicationTelemetry.RecordClientError("js", "web");
        ApplicationTelemetry.RecordAiModelCall("Timeout", 1, null);

        var measurement = Assert.Single(seen);
        Assert.Equal(string.Empty, measurement.Unit);
        if (label is not null)
            Assert.Contains(label, measurement.Tags);
    }

    private static List<Dictionary<string, object?>> Collect(string instrumentName, Action act)
    {
        var seen = new List<Dictionary<string, object?>>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ApplicationTelemetry.MeterName && instrument.Name == instrumentName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            seen.Add(tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));
        listener.Start();
        act();
        return seen;
    }

    [Theory]
    [InlineData("js", "web", "js", "web")]
    [InlineData("promise", "android", "promise", "android")]
    [InlineData("a-kind-nobody-defined", "toaster", "other", "unknown")]
    public void Client_error_labels_come_from_fixed_sets(string kind, string platform, string expectedKind, string expectedPlatform)
    {
        var seen = Collect("hudhudnest.client.errors", () => ApplicationTelemetry.RecordClientError(kind, platform));

        var tags = Assert.Single(seen);
        Assert.Equal(expectedKind, tags["kind"]);
        Assert.Equal(expectedPlatform, tags["platform"]);
    }

    [Fact]
    public void Product_event_is_counted_with_its_variant_and_unknown_events_are_dropped()
    {
        var seen = Collect("hudhudnest.product.events", () =>
        {
            ApplicationTelemetry.RecordProductEvent(ApplicationTelemetry.ProductEvents.ListingSearch, "nearby");
            ApplicationTelemetry.RecordProductEvent(ApplicationTelemetry.ProductEvents.ListingShared, " ");
            ApplicationTelemetry.RecordProductEvent("someone_elses_event", "x");
        });

        Assert.Equal(2, seen.Count);
        Assert.Equal("listing_search", seen[0]["event"]);
        Assert.Equal("nearby", seen[0]["variant"]);
        Assert.Equal("none", seen[1]["variant"]);
    }
}
