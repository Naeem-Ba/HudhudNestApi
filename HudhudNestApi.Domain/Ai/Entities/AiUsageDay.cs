namespace HudhudNestApi.Domain.Ai.Entities;

/// <summary>
/// Usage counters of one subject for one UTC day: the basis of the fair-use limits. A subject is "u:{accountId}"
/// for a signed-in user or "g:{keyed hash}" for a guest (never a raw IP address). Only numbers are kept.
/// Rows are written with an atomic upsert by the infrastructure, never through change tracking.
/// </summary>
public sealed class AiUsageDay
{
    public const int MaxSubjectKeyLength = 80;

    private AiUsageDay() { }

    public string SubjectKey { get; private set; } = string.Empty;

    public DateOnly Day { get; private set; }

    public int Messages { get; private set; }
}
