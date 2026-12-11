namespace HudhudNestApi.Application.Listings.Translations.Quality;

/// <summary>
/// Settings of the Translation Quality Guardian (config section "TranslationQuality"). S1 is LOG-ONLY: when enabled the guardian
/// inspects what a visitor is about to see and records the decision it WOULD take; it never changes what is returned, never calls
/// the provider and never hides text. Off by default: with <see cref="Enabled"/> false none of this code runs.
/// </summary>
public sealed class TranslationQualityOptions
{
    public const string SectionName = "TranslationQuality";

    /// <summary>Master switch (default off). Off = the translation engine behaves exactly as before.</summary>
    public bool Enabled { get; set; }

    /// <summary>Version of the inspection rules. Bump it when the rules change so stored results are re-checked (never re-translated).</summary>
    public int QualityVersion { get; set; } = 1;

    /// <summary>Version of the approved-terms data the inspection used. Stays 0 until the terms table exists (S2).</summary>
    public int GlossaryVersion { get; set; }
}
