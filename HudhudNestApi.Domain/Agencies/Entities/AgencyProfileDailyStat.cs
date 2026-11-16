using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// Per-day totals of counted office events (UTC days), incremented in the same statement that inserts the
/// ledger row. They outlive the 90-day ledger, so an office keeps its history of counts; unique visitors
/// are only known inside the ledger window.
/// </summary>
public sealed class AgencyProfileDailyStat
{
    public Guid AgencyId { get; private set; }
    public DateOnly Day { get; private set; }
    public AgencyProfileEventType Type { get; private set; }
    public AgencyEventChannel Channel { get; private set; }
    public AgencyEventSource Source { get; private set; }
    public int Count { get; private set; }

    private AgencyProfileDailyStat() { }
}
