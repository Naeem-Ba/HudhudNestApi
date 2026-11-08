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

        var measurement = Assert.Single(seen);
        Assert.Equal(string.Empty, measurement.Unit);
        if (label is not null)
            Assert.Contains(label, measurement.Tags);
    }
}
