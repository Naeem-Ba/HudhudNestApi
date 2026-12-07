using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Marketing.Entities;

/// <summary>What an administrator decided. "Scheduled" and "Expired" are not stored: they follow from the dates (<see cref="HomeCard.EffectiveStatus"/>).</summary>
public enum HomeCardStatus
{
    Draft = 1,
    Published = 2,
    Paused = 3,
    Archived = 4
}

/// <summary>The six states an administrator sees: the stored status combined with the schedule.</summary>
public enum HomeCardEffectiveStatus
{
    Draft,
    Scheduled,
    Published,
    Paused,
    Expired,
    Archived
}

public enum HomeCardAccountAudience
{
    Everyone = 0,
    SignedIn = 1,
    Guests = 2,

    /// <summary>Signed-in real-estate office owners only (role AgencyOwner).</summary>
    Offices = 3,

    /// <summary>Signed-in agents only: independent agents (role Agent) and agents working under an office (role AgencyAgent).</summary>
    Agents = 4
}

/// <summary>What the visitor is looking for. None = not targeted by intent. Only what the visitor's own current search or
/// saved search says is ever used, nothing is inferred about a person.</summary>
[Flags]
public enum HomeCardIntents
{
    None = 0,
    Sale = 1,
    Rent = 2,
    ShortStay = 4
}

/// <summary>A small label chosen from a fixed list (translated by the app), never free text.</summary>
public enum HomeCardBadge
{
    None = 0,
    New = 1,
    Service = 2,
    Feature = 3,
    Campaign = 4,
    Offer = 5,
    Invitation = 6
}

public enum HomeCardEventKind
{
    Impression = 1,
    Click = 2
}

/// <summary>
/// A promotional card an administrator puts in the home page carousel next to the property cards (smart homepage).
/// The visual design is the real carousel card; this row only holds what is shown, to whom and when. Rows are never
/// removed from the database (a deleted card keeps its statistics): see <see cref="SoftDelete"/>.
/// </summary>
public sealed class HomeCard : AuditableEntity
{
    public const int MaxPriority = 100;
    public const int TitleMaxLength = 80;
    public const int DescriptionMaxLength = 240;
    public const int CtaMaxLength = 30;
    public const int LinkMaxLength = 300;
    public const int MaxTargetGovernorates = 20;
    public const string DefaultTimeZone = "Asia/Damascus";
    public static readonly string[] Languages = ["ar", "de", "en", "tr"];

    private readonly List<HomeCardTranslation> _translations = [];

    private HomeCard() { }

    public HomeCardStatus Status { get; private set; } = HomeCardStatus.Draft;

    /// <summary>0..100, higher first. A pinned card (see the carousel options) goes to the first position.</summary>
    public int Priority { get; private set; }

    /// <summary>First instant the card may be shown (UTC); null = as soon as it is published.</summary>
    public DateTime? StartsAtUtc { get; private set; }

    /// <summary>First instant the card is no longer shown (UTC); null = until paused or archived.</summary>
    public DateTime? EndsAtUtc { get; private set; }

    /// <summary>IANA zone the administrator typed the dates in. Display only: the schedule is always compared in UTC.</summary>
    public string TimeZoneId { get; private set; } = DefaultTimeZone;

    public HomeCardAccountAudience AccountAudience { get; private set; } = HomeCardAccountAudience.Everyone;
    public HomeCardIntents Intents { get; private set; } = HomeCardIntents.None;

    /// <summary>Governorate ids the card is for; empty = everywhere. A card targeted at places is only shown to a visitor whose area is known and in the list.</summary>
    public List<int> TargetGovernorateIds { get; private set; } = [];

    public HomeCardBadge Badge { get; private set; } = HomeCardBadge.None;

    public string? ImageUrl { get; private set; }
    public string? ImagePublicId { get; private set; }

    /// <summary>An internal path ("/offices") or an https address on an allowed host; see <see cref="HomeCardLink"/>.</summary>
    public string? LinkUrl { get; private set; }

    /// <summary>Show the action button (needs a link and a label in every language).</summary>
    public bool ShowCta { get; private set; }

    public DateTime? PublishedAt { get; private set; }
    public DateTime? PausedAt { get; private set; }
    public DateTime? ArchivedAt { get; private set; }

    public IReadOnlyCollection<HomeCardTranslation> Translations => _translations;

    public static HomeCard Create(Guid? adminUserId, DateTime utcNow)
        => new() { CreatedAt = utcNow, UpdatedAt = utcNow, CreatedByUserId = adminUserId, UpdatedByUserId = adminUserId };

    /// <summary>Everything an administrator edits, in one call. Status never changes here.</summary>
    public void UpdateContent(
        int priority,
        DateTime? startsAtUtc,
        DateTime? endsAtUtc,
        string? timeZoneId,
        HomeCardAccountAudience audience,
        HomeCardIntents intents,
        IEnumerable<int>? targetGovernorateIds,
        HomeCardBadge badge,
        string? normalizedLinkUrl,
        bool showCta,
        IEnumerable<HomeCardTranslation> translations,
        Guid? adminUserId,
        DateTime utcNow)
    {
        if (Status == HomeCardStatus.Archived)
            throw new DomainException("بطاقة مؤرشفة لا يمكن تعديلها؛ أعدها إلى مسودة أولاً.");

        Priority = Math.Clamp(priority, 0, MaxPriority);
        StartsAtUtc = startsAtUtc;
        EndsAtUtc = endsAtUtc;
        TimeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZone : timeZoneId.Trim();
        AccountAudience = audience;
        Intents = intents;
        TargetGovernorateIds = (targetGovernorateIds ?? []).Where(id => id > 0).Distinct().OrderBy(id => id).Take(MaxTargetGovernorates).ToList();
        Badge = badge;
        LinkUrl = string.IsNullOrWhiteSpace(normalizedLinkUrl) ? null : normalizedLinkUrl;
        ShowCta = showCta;

        var incoming = translations.ToDictionary(t => t.Language, StringComparer.Ordinal);
        _translations.RemoveAll(t => !incoming.ContainsKey(t.Language));
        foreach (var next in incoming.Values)
        {
            var existing = _translations.FirstOrDefault(t => t.Language == next.Language);
            if (existing is null)
                _translations.Add(next);
            else
                existing.Set(next.Title, next.Description, next.CtaLabel, next.IsAutoTranslated, next.SourceHash);
        }

        Touch(adminUserId, utcNow);
    }

    public void SetImage(string url, string publicId, Guid? adminUserId, DateTime utcNow)
    {
        ImageUrl = url;
        ImagePublicId = publicId;
        Touch(adminUserId, utcNow);
    }

    public void ClearImage(Guid? adminUserId, DateTime utcNow)
    {
        ImageUrl = null;
        ImagePublicId = null;
        Touch(adminUserId, utcNow);
    }

    public HomeCardEffectiveStatus EffectiveStatus(DateTime utcNow) => Status switch
    {
        HomeCardStatus.Draft => HomeCardEffectiveStatus.Draft,
        HomeCardStatus.Paused => HomeCardEffectiveStatus.Paused,
        HomeCardStatus.Archived => HomeCardEffectiveStatus.Archived,
        _ when EndsAtUtc is { } end && end <= utcNow => HomeCardEffectiveStatus.Expired,
        _ when StartsAtUtc is { } start && start > utcNow => HomeCardEffectiveStatus.Scheduled,
        _ => HomeCardEffectiveStatus.Published
    };

    /// <summary>True while visitors may see the card: published, started and not ended.</summary>
    public bool IsLive(DateTime utcNow) => EffectiveStatus(utcNow) == HomeCardEffectiveStatus.Published;

    /// <summary>The reasons the card cannot be published (empty = it can). Stable codes the admin screen translates.</summary>
    public IReadOnlyList<string> PublishProblems(DateTime utcNow)
    {
        var problems = new List<string>();

        if (StartsAtUtc is { } start && EndsAtUtc is { } end && end <= start)
            problems.Add("SCHEDULE_END_BEFORE_START");
        if (EndsAtUtc is { } ended && ended <= utcNow)
            problems.Add("SCHEDULE_ALREADY_ENDED");

        if (_translations.Count == 0 || _translations.All(t => t.Language != "ar"))
            problems.Add("ARABIC_REQUIRED");

        foreach (var t in _translations.OrderBy(t => t.Language, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Description))
                problems.Add($"LANGUAGE_INCOMPLETE:{t.Language}");
            else if (ShowCta && string.IsNullOrWhiteSpace(t.CtaLabel))
                problems.Add($"CTA_LABEL_MISSING:{t.Language}");
        }

        if (ShowCta && string.IsNullOrWhiteSpace(LinkUrl))
            problems.Add("CTA_REQUIRES_LINK");

        return problems;
    }

    public void Publish(Guid? adminUserId, DateTime utcNow)
    {
        if (Status == HomeCardStatus.Archived)
            throw new DomainException("بطاقة مؤرشفة لا يمكن نشرها؛ أعدها إلى مسودة أولاً.");

        var problems = PublishProblems(utcNow);
        if (problems.Count > 0)
            throw new HomeCardNotPublishableException(problems);

        Status = HomeCardStatus.Published;
        PublishedAt ??= utcNow;
        PausedAt = null;
        Touch(adminUserId, utcNow);
    }

    /// <summary>Stops showing the card at once. It can be published again.</summary>
    public void Pause(Guid? adminUserId, DateTime utcNow)
    {
        if (Status != HomeCardStatus.Published)
            throw new DomainException("يمكن إيقاف البطاقات المنشورة فقط.");

        Status = HomeCardStatus.Paused;
        PausedAt = utcNow;
        Touch(adminUserId, utcNow);
    }

    public void Archive(Guid? adminUserId, DateTime utcNow)
    {
        if (Status == HomeCardStatus.Archived)
            return;

        Status = HomeCardStatus.Archived;
        ArchivedAt = utcNow;
        Touch(adminUserId, utcNow);
    }

    /// <summary>An archived card comes back as a draft: it must be reviewed and published again on purpose.</summary>
    public void Unarchive(Guid? adminUserId, DateTime utcNow)
    {
        if (Status != HomeCardStatus.Archived)
            throw new DomainException("البطاقة ليست مؤرشفة.");

        Status = HomeCardStatus.Draft;
        ArchivedAt = null;
        Touch(adminUserId, utcNow);
    }

    /// <summary>Only a draft or an archived card may be deleted, so a card visitors can see is never one click from gone. The row and its statistics stay.</summary>
    public void SoftDelete(Guid? adminUserId, DateTime utcNow)
    {
        if (Status is HomeCardStatus.Published or HomeCardStatus.Paused)
            throw new HomeCardDeleteBlockedException();

        IsDeleted = true;
        DeletedAt = utcNow;
        DeletedByUserId = adminUserId;
        Touch(adminUserId, utcNow);
    }

    private void Touch(Guid? adminUserId, DateTime utcNow)
    {
        UpdatedAt = utcNow;
        UpdatedByUserId = adminUserId;
    }
}

public sealed class HomeCardTranslation
{
    private HomeCardTranslation() { }

    public Guid HomeCardId { get; private set; }
    public string Language { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string? CtaLabel { get; private set; }

    /// <summary>True when the text was produced by the machine-translation provider from the Arabic text, not typed by a person.</summary>
    public bool IsAutoTranslated { get; private set; }

    /// <summary>Hash of the Arabic text this translation was made from: an unchanged source is never translated (or paid for) twice.</summary>
    public string? SourceHash { get; private set; }

    public static HomeCardTranslation Create(string language, string title, string description, string? ctaLabel, bool isAutoTranslated = false, string? sourceHash = null)
    {
        var t = new HomeCardTranslation { Language = language };
        t.Set(title, description, ctaLabel, isAutoTranslated, sourceHash);
        return t;
    }

    public void Set(string title, string description, string? ctaLabel, bool isAutoTranslated = false, string? sourceHash = null)
    {
        Title = (title ?? string.Empty).Trim();
        Description = (description ?? string.Empty).Trim();
        CtaLabel = string.IsNullOrWhiteSpace(ctaLabel) ? null : ctaLabel.Trim();
        IsAutoTranslated = isAutoTranslated;
        SourceHash = isAutoTranslated ? sourceHash : null;
    }
}

/// <summary>One counted impression or click. One row per viewer per card per kind per day (the dedupe key), no identity stored: the viewer is a keyed hash.</summary>
public sealed class HomeCardEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HomeCardId { get; set; }
    public HomeCardEventKind Kind { get; set; }
    public string ViewerHash { get; set; } = string.Empty;
    public DateOnly Day { get; set; }
    public DateTime OccurredAt { get; set; }
    public string Language { get; set; } = "ar";

    /// <summary>mobile, tablet or desktop.</summary>
    public string Device { get; set; } = "desktop";

    /// <summary>The governorate of the area the card was shown for, when the client said one.</summary>
    public int? GovernorateId { get; set; }
}

/// <summary>The card cannot go live yet; <see cref="Problems"/> are stable codes the admin screen translates.</summary>
public sealed class HomeCardNotPublishableException : DomainException
{
    public HomeCardNotPublishableException(IReadOnlyList<string> problems)
        : base("البطاقة غير جاهزة للنشر: " + string.Join(", ", problems))
        => Problems = problems;

    public IReadOnlyList<string> Problems { get; }
}

public sealed class HomeCardDeleteBlockedException : DomainException
{
    public HomeCardDeleteBlockedException()
        : base("لا يُحذف إلا مسوّدة أو بطاقة مؤرشفة: أوقف البطاقة ثم أرشفها أولاً.") { }
}
