using FluentValidation.Results;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Listings.Services;

/// <summary>
/// The one rule for putting a hidden listing on the market (platform audit 2026-11-18, HN-09).
/// PATCH /publish and PUT with isPublished=true both go through it. Before this the PUT route only
/// called Property.Publish(), so it skipped the photo requirement and never started a publication
/// window for a listing without one (a NULL ExpiresAt is never expired by the sweep).
/// </summary>
public static class ListingPublication
{
    public const string ImageRequiredMessage = "At least one property image is required before publishing.";

    /// <param name="hasImages">Whether the listing has at least one photo that is not deleted.</param>
    public static void Publish(Property property, bool hasImages, DateTime utcNow)
    {
        // Before the image check: a taken-down or expired listing needs a different action, not photos.
        property.EnsureCanBePublished();

        if (!hasImages)
            throw new ValidationException(
            [
                new ValidationFailure("Images", ImageRequiredMessage)
            ]);

        property.Publish();

        // Publication period comes from ListingLifecyclePolicy so the scheduler, the extension
        // flow and both publish routes cannot disagree about how long a window is.
        if (property.ExpiresAt is null || property.ExpiresAt <= utcNow)
            property.ExpiresAt = utcNow.Add(ListingLifecyclePolicy.PublicationPeriod);
    }
}
