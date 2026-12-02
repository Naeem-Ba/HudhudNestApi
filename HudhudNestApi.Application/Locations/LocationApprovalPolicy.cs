using HudhudNestApi.Domain.Lookups.Entities;

namespace HudhudNestApi.Application.Locations;

public enum ApprovalOutcome
{
    AutoApprove,
    Review,
    Duplicate,
    Reject
}

/// <summary>Reasons the policy gives; stable codes so the admin screen and tests do not depend on wording.</summary>
public static class ApprovalCodes
{
    public const string NameInvalid = "NAME_INVALID";
    public const string InvalidParent = "INVALID_PARENT";
    public const string BadHierarchy = "BAD_HIERARCHY";
    public const string ExactDuplicate = "EXACT_DUPLICATE";
    public const string AdministrativeLevel = "ADMIN_LEVEL_REVIEW";
    public const string AutoApprovalOff = "AUTO_APPROVAL_OFF";
    public const string UnverifiedSource = "UNVERIFIED_SOURCE";
    public const string PossibleDuplicate = "POSSIBLE_DUPLICATE";
    public const string ParentConflict = "PARENT_CONFLICT";
    public const string NotAStreet = "PROVIDER_NOT_A_STREET";
    public const string NameMismatch = "NAME_MISMATCH";
    public const string LowConfidence = "LOW_CONFIDENCE";
    public const string DailyAutoLimit = "DAILY_AUTO_LIMIT";
    public const string AutoStreetVerified = "AUTO_STREET_VERIFIED";
}

/// <summary>A trusted copy of what a provider said about a place (decoded from the server-signed proof, never from the client).</summary>
public sealed record ProviderEvidence(
    string Provider,
    string PlaceId,
    string Type,
    string Name,
    decimal? Latitude,
    decimal? Longitude,
    IReadOnlyList<MapChainItemDto> Chain);

public sealed record ApprovalInput(
    LocationType Type,
    string Name,
    Location? Parent,
    IReadOnlyList<Location> ParentChain,
    IReadOnlyList<Location> ExactDuplicates,
    IReadOnlyList<(Location Location, double Similarity)> SimilarSiblings,
    ProviderEvidence? Evidence,
    bool HasCoordinates,
    int AutoApprovalsByUserToday);

public sealed record ApprovalCheck(string Name, bool Passed, string? Detail);

public sealed record ApprovalDecision(
    ApprovalOutcome Outcome,
    string Code,
    string Reason,
    decimal Score,
    int? DuplicateOfLocationId,
    IReadOnlyList<ApprovalCheck> Checks);

/// <summary>
/// The Mixed Approval rule. Only a street, backed by a server-verified provider result that agrees with the
/// chosen parent chain, with no duplicate and enough confidence, is approved without a person. Everything
/// administrative (governorate, city, district, neighborhood) always goes to review, and so does anything
/// unverified, conflicting or similar to an existing place. Pure and deterministic so every outcome is testable.
/// </summary>
public static class LocationApprovalPolicy
{
    private const int MaxNameLength = 150;

    public static ApprovalDecision Evaluate(ApprovalInput input, LocationPolicySettings settings)
    {
        var checks = new List<ApprovalCheck>();

        ApprovalDecision Done(ApprovalOutcome outcome, string code, string reason, decimal score = 0, int? duplicateOf = null) =>
            new(outcome, code, reason, score, duplicateOf, checks);

        // 1. The name itself.
        var nameProblem = NameProblem(input.Name);
        checks.Add(new ApprovalCheck("name", nameProblem is null, nameProblem));
        if (nameProblem is not null)
            return Done(ApprovalOutcome.Reject, ApprovalCodes.NameInvalid, nameProblem);

        // 2. The parent must exist, be usable, and sit above the proposed level.
        var parentOk = input.Parent is { IsSelectable: true };
        checks.Add(new ApprovalCheck("parent", parentOk, parentOk ? null : "Parent is missing, inactive or not approved."));
        if (!parentOk)
            return Done(ApprovalOutcome.Reject, ApprovalCodes.InvalidParent, "The parent place is missing, inactive or not approved.");

        var rankOk = input.Type > input.Parent!.Type && input.Type != LocationType.Country;
        checks.Add(new ApprovalCheck("hierarchy", rankOk, rankOk ? null : $"{input.Type} cannot be placed under {input.Parent.Type}."));
        if (!rankOk)
            return Done(ApprovalOutcome.Reject, ApprovalCodes.BadHierarchy, $"A {input.Type} cannot be placed under a {input.Parent.Type}.");

        // 3. Exact duplicate under the same parent (any language or alias).
        var exact = input.ExactDuplicates.FirstOrDefault();
        checks.Add(new ApprovalCheck("exactDuplicate", exact is null, exact is null ? null : $"Same as place {exact.Id}."));
        if (exact is not null)
            return Done(ApprovalOutcome.Duplicate, ApprovalCodes.ExactDuplicate,
                "A place with this name already exists under the same parent.", duplicateOf: exact.Id);

        // 4. Administrative levels are never approved without a person.
        if (input.Type != LocationType.Street)
        {
            checks.Add(new ApprovalCheck("level", false, $"{input.Type} always needs review."));
            return Done(ApprovalOutcome.Review, ApprovalCodes.AdministrativeLevel,
                $"A new {input.Type.ToString().ToLowerInvariant()} is an administrative place and needs an administrator's review.");
        }

        // From here on: a street.
        if (!settings.StreetAutoApprovalEnabled)
        {
            checks.Add(new ApprovalCheck("autoApproval", false, "Automatic street approval is switched off."));
            return Done(ApprovalOutcome.Review, ApprovalCodes.AutoApprovalOff, "Automatic approval of streets is switched off.");
        }

        if (input.Evidence is null)
        {
            checks.Add(new ApprovalCheck("source", false, "No server-verified map result accompanies the proposal."));
            return Done(ApprovalOutcome.Review, ApprovalCodes.UnverifiedSource,
                "The street was typed without a verified map result, so a person must confirm it.");
        }
        checks.Add(new ApprovalCheck("source", true, $"{input.Evidence.Provider}:{input.Evidence.PlaceId}"));

        var evidence = input.Evidence;

        var isStreet = string.Equals(evidence.Type, nameof(LocationType.Street), StringComparison.OrdinalIgnoreCase);
        checks.Add(new ApprovalCheck("providerType", isStreet, isStreet ? null : $"Provider says this is a {evidence.Type}."));
        if (!isStreet)
            return Done(ApprovalOutcome.Review, ApprovalCodes.NotAStreet, "The map result is not a street.");

        var nameScore = LocationTextNormalizer.Similarity(input.Name, evidence.Name);
        var nameOk = nameScore >= 0.7;
        checks.Add(new ApprovalCheck("nameMatchesProvider", nameOk, $"similarity {nameScore:0.00}"));
        if (!nameOk)
            return Done(ApprovalOutcome.Review, ApprovalCodes.NameMismatch, "The typed name differs from the name on the map.");

        // Do the provider's address levels agree with the chain the user chose?
        var (agreement, conflict, detail) = ChainAgreement(input.ParentChain, evidence.Chain);
        checks.Add(new ApprovalCheck("parentAgreement", !conflict, detail));
        if (conflict)
            return Done(ApprovalOutcome.Review, ApprovalCodes.ParentConflict,
                "The map places this street under a different area than the one chosen.");

        var similar = input.SimilarSiblings.OrderByDescending(s => s.Similarity).FirstOrDefault();
        var similarHit = similar.Location is not null && similar.Similarity >= (double)settings.FuzzyDuplicateThreshold;
        checks.Add(new ApprovalCheck("similarNames", !similarHit,
            similarHit ? $"Close to place {similar.Location!.Id} ({similar.Similarity:0.00})." : null));
        if (similarHit)
            return Done(ApprovalOutcome.Review, ApprovalCodes.PossibleDuplicate,
                "A very similar street already exists in this area.", duplicateOf: similar.Location!.Id);

        var score = Score(nameScore, agreement, input.HasCoordinates);
        var scoreOk = score >= settings.StreetAutoApprovalMinScore;
        checks.Add(new ApprovalCheck("confidence", scoreOk, $"score {score:0.000}, needs {settings.StreetAutoApprovalMinScore:0.000}"));
        if (!scoreOk)
            return Done(ApprovalOutcome.Review, ApprovalCodes.LowConfidence, "The confidence in this street is below the approval threshold.", score);

        var limitOk = input.AutoApprovalsByUserToday < settings.MaxAutoApprovalsPerUserPerDay;
        checks.Add(new ApprovalCheck("dailyLimit", limitOk, $"{input.AutoApprovalsByUserToday} of {settings.MaxAutoApprovalsPerUserPerDay} today"));
        if (!limitOk)
            return Done(ApprovalOutcome.Review, ApprovalCodes.DailyAutoLimit, "This account reached the daily limit for automatic approvals.", score);

        return Done(ApprovalOutcome.AutoApprove, ApprovalCodes.AutoStreetVerified,
            "A server-verified map result matches the name and the chosen area, and nothing similar exists.", score);
    }

    /// <summary>name 0.40, parent agreement 0.45, coordinates present 0.15; the provider's road type is a gate, not a score.</summary>
    public static decimal Score(double nameScore, double agreement, bool hasCoordinates) =>
        decimal.Round((decimal)(nameScore * 0.40 + agreement * 0.45 + (hasCoordinates ? 0.15 : 0)), 3);

    /// <summary>
    /// Compares the user's chosen chain (governorate, city, district, neighborhood) with the provider's. Only
    /// levels both sides know are compared: a missing level is not a conflict but earns no agreement either.
    /// </summary>
    public static (double Agreement, bool Conflict, string Detail) ChainAgreement(
        IReadOnlyList<Location> chosen, IReadOnlyList<MapChainItemDto> provider)
    {
        var compared = 0;
        var agreed = 0;
        var conflicts = new List<string>();

        foreach (var level in chosen.Where(c => c.Type is LocationType.Governorate or LocationType.City or LocationType.District or LocationType.Neighborhood))
        {
            var theirs = provider.Where(p => string.Equals(p.Type, level.Type.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (theirs.Count == 0) continue;

            compared++;
            var matches = theirs.Any(t => t.MatchedLocationId == level.Id || NamesMatch(level, t.Name));
            if (matches) agreed++;
            else conflicts.Add($"{level.Type}: chose '{level.NameEn}', map says '{theirs[0].Name}'");
        }

        if (compared == 0) return (0, false, "The map returned no administrative levels to compare.");
        return ((double)agreed / compared, conflicts.Count > 0, conflicts.Count > 0 ? string.Join("; ", conflicts) : $"{agreed}/{compared} levels agree");
    }

    private static bool NamesMatch(Location level, string providerName)
    {
        var target = LocationTextNormalizer.NormalizeCore(providerName);
        if (target.Length == 0) return false;
        return new[] { level.OfficialName, level.NameAr, level.NameEn, level.NameDe, level.NameTr }
            .Any(n => LocationTextNormalizer.NormalizeCore(n) == target);
    }

    public static string? NameProblem(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "The name is empty.";
        var trimmed = name.Trim();
        if (trimmed.Length < 2) return "The name is too short.";
        if (trimmed.Length > MaxNameLength) return $"The name is longer than {MaxNameLength} characters.";
        if (trimmed.Any(char.IsControl)) return "The name contains control characters.";
        if (trimmed.All(c => char.IsDigit(c) || char.IsPunctuation(c) || char.IsWhiteSpace(c))) return "The name has no letters.";
        if (trimmed.Contains("http", StringComparison.OrdinalIgnoreCase) || trimmed.Contains("://", StringComparison.Ordinal) || trimmed.Contains('<') || trimmed.Contains('>'))
            return "The name looks like a link or markup.";
        return null;
    }
}
