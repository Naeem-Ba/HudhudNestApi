namespace HudhudNestApi.Application.Services;

/// <summary>Access terms of private service-request documents (platform audit 2026-11-18, HN-04).</summary>
public static class ServiceDocumentAccess
{
    /// <summary>
    /// How long a signed download URL stays valid. Long enough to open the documents tab and view a
    /// file, short enough that a copied link stops working the same hour. Each list request signs anew.
    /// </summary>
    public static readonly TimeSpan DownloadUrlLifetime = TimeSpan.FromMinutes(30);
}
