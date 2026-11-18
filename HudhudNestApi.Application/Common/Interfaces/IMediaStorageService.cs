using HudhudNestApi.Application.Common.Models;

namespace HudhudNestApi.Application.Common.Interfaces;

/// <summary>
/// Abstraction for external media storage.
/// Application/API code must depend on this contract instead of Cloudinary/Azure concrete classes.
/// No ASP.NET-specific or Cloudinary-specific types are exposed here.
/// </summary>
public interface IMediaStorageService
{
    Task<MediaUploadResult> UploadImageAsync(
        Stream content,
        string fileName,
        string contentType,
        string folder,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an image using the provider-specific identifier stored in the database.
    /// In the current Cloudinary implementation this value is the Cloudinary PublicId.
    /// </summary>
    Task DeleteImageAsync(
        string publicId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Optional storage-agnostic read operation. The current controller does not use it yet,
    /// but the contract allows future providers or proxy-download endpoints.
    /// </summary>
    /// <summary>
    /// Stores a file only its owners may open (identity papers, deeds: platform audit 2026-11-18, HN-04).
    /// The stored URL is not usable on its own; <see cref="CreatePrivateDownloadUrl"/> gives a short-lived
    /// one after the caller checked access. A store without private delivery stores it like a normal image.
    /// </summary>
    Task<MediaUploadResult> UploadPrivateImageAsync(
        Stream content,
        string fileName,
        string contentType,
        string folder,
        CancellationToken cancellationToken = default)
        => UploadImageAsync(content, fileName, contentType, folder, cancellationToken);

    /// <summary>Deletes a file stored by <see cref="UploadPrivateImageAsync"/>.</summary>
    Task DeletePrivateImageAsync(
        string publicId,
        CancellationToken cancellationToken = default)
        => DeleteImageAsync(publicId, cancellationToken);

    /// <summary>
    /// A signed URL valid for <paramref name="lifetime"/> when <paramref name="storedUrl"/> is a private
    /// file, or null when it is an ordinary public one (older uploads), which is then shown as stored.
    /// </summary>
    string? CreatePrivateDownloadUrl(string storedUrl, string? publicId, TimeSpan lifetime)
        => null;

    Task<MediaFileResult?> GetImageAsync(
        string imageUrl,
        CancellationToken cancellationToken = default);
}

