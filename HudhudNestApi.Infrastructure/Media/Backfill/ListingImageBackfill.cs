using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Media.Backfill;

public sealed record ListingImageBackfillOptions
{
    /// <summary>False (default) = dry run: lists what would be done and changes nothing, anywhere.</summary>
    public bool Apply { get; init; }
    public int BatchSize { get; init; } = 25;
    /// <summary>Stop after this many photos (0 = no limit). Use it for staged runs (50, then the rest).</summary>
    public int MaxImages { get; init; }
    public int MaxPerMinute { get; init; } = 30;
    public int MaxAttempts { get; init; } = 3;
    /// <summary>Only photos whose provider id starts with this prefix (isolates a test folder from other data).</summary>
    public string? PublicIdPrefix { get; init; }
    /// <summary>
    /// After a photo is verified AND its database row points at the authenticated copy, remove the public legacy copy.
    /// Off by default: until this runs, the old public URL keeps working (CDN caches included). Never touches a photo
    /// that failed verification.
    /// </summary>
    public bool RetireLegacy { get; init; }
    /// <summary>JSON-lines report path (one line per photo + a summary line). No URLs with signatures are written.</summary>
    public string? ReportPath { get; init; }
}

/// <summary>One report line. <c>OldUrl</c>/<c>NewUrl</c> are the stored references (the public original and the unsigned authenticated one),
/// neither carries a signature or a secret; together they are the restore information for a row.</summary>
public sealed record BackfillItem(string Table, Guid Id, string PublicId, string Outcome, string? Detail, int Attempts, long Millis, string? OldUrl = null, string? NewUrl = null);

public sealed record BackfillSummary(bool Applied, int Candidates, int Migrated, int AlreadyAuthenticated, int Skipped, int Failed, int Retired, long Millis)
{
    public bool AnyFailed => Failed > 0;
}

/// <summary>
/// Moves legacy PUBLIC listing photos (property images and short-stay photos) to authenticated storage (watermark design A').
/// Per photo: download the public original -> validate it -> upload a byte-identical authenticated copy under the same
/// provider id (a COPY: the public original stays until retired) -> verify (size, dimensions, signed derivative 200, unsigned
/// original 401) -> only then point the database row at the authenticated copy. Idempotent and resumable (rows that
/// already point at an authenticated copy are skipped), rate limited, retried, and it never deletes an original that it did
/// not itself create in the same run and failed to verify.
/// </summary>
public sealed class ListingImageBackfill
{
    private static readonly Regex LegacyUrl = new(@"^https://res\.cloudinary\.com/(?<cloud>[^/]+)/image/upload/v\d{6,}/", RegexOptions.Compiled);

    private readonly AppDbContext _db;
    private readonly Cloudinary _cloudinary;
    private readonly string _cloudName;
    private readonly IImageDeliveryService _delivery;
    private readonly IOptionsMonitor<ImageDeliveryOptions> _deliveryOptions;
    private readonly HttpClient _http;
    private readonly ILogger<ListingImageBackfill> _logger;

    public ListingImageBackfill(
        AppDbContext db,
        IOptions<CloudinaryOptions> cloudinary,
        IImageDeliveryService delivery,
        IOptionsMonitor<ImageDeliveryOptions> deliveryOptions,
        HttpClient http,
        ILogger<ListingImageBackfill> logger)
    {
        _db = db;
        var c = cloudinary.Value;
        _cloudName = c.CloudName;
        _cloudinary = new Cloudinary(new Account(c.CloudName, c.ApiKey, c.ApiSecret));
        _delivery = delivery;
        _deliveryOptions = deliveryOptions;
        _http = http;
        _logger = logger;
    }

    /// <summary>For tests: the same runner, talking to a local stand-in of the provider's API.</summary>
    internal ListingImageBackfill(
        AppDbContext db,
        IOptions<CloudinaryOptions> cloudinary,
        IImageDeliveryService delivery,
        IOptionsMonitor<ImageDeliveryOptions> deliveryOptions,
        HttpClient http,
        ILogger<ListingImageBackfill> logger,
        string apiBaseAddress)
        : this(db, cloudinary, delivery, deliveryOptions, http, logger)
        => _cloudinary.Api.ApiBaseAddress = apiBaseAddress;

    private sealed record Row(string Table, Guid Id, string Url, string PublicId);

    public async Task<BackfillSummary> RunAsync(ListingImageBackfillOptions o, Action<BackfillItem>? progress = null, CancellationToken ct = default)
    {
        if (o.BatchSize is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(o), "BatchSize must be 1..500.");
        if (o.MaxPerMinute is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(o), "MaxPerMinute must be 1..600.");

        var total = Stopwatch.StartNew();
        StreamWriter? report = o.ReportPath is null ? null : new StreamWriter(o.ReportPath, append: true) { AutoFlush = true };
        int candidates = 0, migrated = 0, already = 0, skipped = 0, failed = 0, retired = 0;
        var minGap = TimeSpan.FromSeconds(60.0 / o.MaxPerMinute);
        var lastStart = DateTime.MinValue;

        try
        {
            foreach (var table in new[] { "PropertyImages", "ShortStayListingPhotos" })
            {
                Guid after = Guid.Empty;
                while (!ct.IsCancellationRequested)
                {
                    var batch = await NextBatchAsync(table, after, o, ct);
                    if (batch.Count == 0) break;
                    after = batch[^1].Id;

                    foreach (var row in batch)
                    {
                        if (o.MaxImages > 0 && candidates >= o.MaxImages) goto done;
                        ct.ThrowIfCancellationRequested();
                        candidates++;

                        var wait = minGap - (DateTime.UtcNow - lastStart);
                        if (o.Apply && wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                        lastStart = DateTime.UtcNow;

                        var sw = Stopwatch.StartNew();
                        var (outcome, detail, attempts, didRetire, newUrl) = await ProcessAsync(row, o, ct);
                        var item = new BackfillItem(row.Table, row.Id, row.PublicId, outcome, detail, attempts, sw.ElapsedMilliseconds, row.Url, newUrl);
                        progress?.Invoke(item);
                        report?.WriteLine(JsonSerializer.Serialize(item));

                        switch (outcome)
                        {
                            case "migrated": migrated++; if (didRetire) retired++; break;
                            case "already-authenticated": already++; break;
                            case "dry-run" or "skipped": skipped++; break;
                            default: failed++; break;
                        }
                    }
                }
            }
        done:;
        }
        finally
        {
            var summary = new BackfillSummary(o.Apply, candidates, migrated, already, skipped, failed, retired, total.ElapsedMilliseconds);
            report?.WriteLine(JsonSerializer.Serialize(new { summary }));
            report?.Dispose();
        }

        return new BackfillSummary(o.Apply, candidates, migrated, already, skipped, failed, retired, total.ElapsedMilliseconds);
    }

    // Keyset paging by Id: rows that fail stay legacy but are not retried within the same run (no endless loop);
    // a later run picks them up again (resume).
    private async Task<List<Row>> NextBatchAsync(string table, Guid after, ListingImageBackfillOptions o, CancellationToken ct)
    {
        var pattern = "%/image/upload/%";
        var prefix = string.IsNullOrWhiteSpace(o.PublicIdPrefix) ? null : o.PublicIdPrefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        if (table == "PropertyImages")
        {
            var q = _db.PropertyImages.AsNoTracking().Where(i => i.Id.CompareTo(after) > 0 && EF.Functions.Like(i.Url, pattern));
            if (prefix is not null) q = q.Where(i => EF.Functions.Like(i.PublicId, prefix));
            return await q.OrderBy(i => i.Id).Take(o.BatchSize).Select(i => new Row(table, i.Id, i.Url, i.PublicId)).ToListAsync(ct);
        }
        var s = _db.ShortStayListingPhotos.AsNoTracking().Where(i => i.Id.CompareTo(after) > 0 && EF.Functions.Like(i.Url, pattern));
        if (prefix is not null) s = s.Where(i => EF.Functions.Like(i.PublicId, prefix));
        return await s.OrderBy(i => i.Id).Take(o.BatchSize).Select(i => new Row(table, i.Id, i.Url, i.PublicId)).ToListAsync(ct);
    }

    private async Task<(string Outcome, string? Detail, int Attempts, bool Retired, string? NewUrl)> ProcessAsync(Row row, ListingImageBackfillOptions o, CancellationToken ct)
    {
        var m = LegacyUrl.Match(row.Url);
        if (!m.Success) return ("skipped", "not a plain public original URL (transformed or unknown shape)", 0, false, null);
        if (!string.Equals(m.Groups["cloud"].Value, _cloudName, StringComparison.OrdinalIgnoreCase)) return ("skipped", "belongs to another cloud", 0, false, null);
        if (string.IsNullOrWhiteSpace(row.PublicId)) return ("skipped", "no provider id", 0, false, null);
        if (!o.Apply) return ("dry-run", "would copy to authenticated, verify, then update the row", 0, false, null);

        string? lastError = null;
        for (var attempt = 1; attempt <= Math.Max(1, o.MaxAttempts); attempt++)
        {
            try
            {
                var (outcome, detail, retired, newUrl) = await MigrateOnceAsync(row, o, ct);
                return (outcome, detail, attempt, retired, newUrl);
            }
            catch (TransientBackfillException ex)
            {
                lastError = ex.Message;
                if (attempt < o.MaxAttempts) await Task.Delay(TimeSpan.FromSeconds(Math.Pow(4, attempt - 1)), ct); // 1s, 4s, 16s
            }
        }
        return ("failed", $"gave up after {o.MaxAttempts} attempts: {lastError}", o.MaxAttempts, false, null);
    }

    private async Task<(string Outcome, string? Detail, bool Retired, string? NewUrl)> MigrateOnceAsync(Row row, ListingImageBackfillOptions o, CancellationToken ct)
    {
        // 1. download the public original
        byte[] bytes;
        string contentType;
        try
        {
            using var res = await _http.GetAsync(row.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.StatusCode == HttpStatusCode.NotFound) return ("failed", "the public original no longer exists (404); row left as it is", false, null);
            if (!res.IsSuccessStatusCode) throw Transient($"download answered {(int)res.StatusCode}", res.StatusCode);
            if (res.Content.Headers.ContentLength is > 25_000_000) return ("failed", "original is larger than 25 MB; not copied", false, null);
            contentType = res.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            bytes = await res.Content.ReadAsByteArrayAsync(ct);
        }
        catch (HttpRequestException ex) { throw new TransientBackfillException("download failed: " + ex.GetType().Name, ex); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new TransientBackfillException("download timed out", null); }

        // 2. validate before anything is written anywhere
        var size = ImageHeaderReader.TryRead(new MemoryStream(bytes), contentType);
        var limit = ImageHeaderReader.CheckLimits(size);
        if (limit is not null) return ("failed", "original does not pass the image limits: " + limit, false, null);

        // 3. byte-identical authenticated copy, same provider id; the 480 watermarked derivative is made synchronously
        var version = _deliveryOptions.CurrentValue.WatermarkVersion;
        if (!ImageDeliveryOptions.IsValidVersion(version)) return ("failed", "ImageDelivery:WatermarkVersion is not valid", false, null);

        ImageUploadResult up;
        try
        {
            up = await _cloudinary.UploadAsync(new ImageUploadParams
            {
                File = new FileDescription(Path.GetFileName(row.PublicId) + ".bin", new MemoryStream(bytes)),
                PublicId = row.PublicId,
                Type = CloudinaryMediaStorageService.AuthenticatedDeliveryType,
                Overwrite = false,
                UniqueFilename = false,
                UseFilename = false,
                EagerTransforms = new List<Transformation> { new Transformation().Named($"wm_{version}_w{ImageDeliveryDefaults.ThumbnailWidth}") },
                EagerAsync = false,
            }, ct);
        }
        catch (Exception ex) when (CloudinaryMediaStorageService.IsProviderUnreachable(ex, ct)) { throw new TransientBackfillException("upload: provider unreachable", ex); }

        if (up.Error is not null)
        {
            var msg = up.Error.Message ?? "unknown";
            if (up.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError) throw Transient("upload: " + msg, up.StatusCode);
            return ("failed", "upload refused: " + msg, false, null);
        }

        // 4. verify
        var existing = up.JsonObj?["existing"]?.Value<bool>() ?? false;
        var problems = new List<string>();
        if (up.Bytes != bytes.Length) problems.Add($"bytes differ ({up.Bytes} vs {bytes.Length})");
        if (size is { } sz && (up.Width != sz.Width || up.Height != sz.Height)) problems.Add($"dimensions differ ({up.Width}x{up.Height} vs {sz.Width}x{sz.Height})");
        if (!string.Equals(up.Type, CloudinaryMediaStorageService.AuthenticatedDeliveryType, StringComparison.Ordinal)) problems.Add("copy is not authenticated");

        var storedRef = up.SecureUrl is null ? null : CloudinaryMediaStorageService.StripSignature(up.SecureUrl.AbsoluteUri);
        if (storedRef is null) problems.Add("no URL returned");

        if (problems.Count == 0)
        {
            var signed = _delivery.GetUrl(storedRef, row.PublicId, ImageDeliveryDefaults.ThumbnailWidth);
            if (signed is null || signed == storedRef) problems.Add("signed derivative URL could not be built");
            else
            {
                var s = await StatusAsync(signed, ct);
                if (s != HttpStatusCode.OK) problems.Add($"signed derivative answered {(int)s}");
                var raw = await StatusAsync(storedRef!, ct);
                if (raw != HttpStatusCode.Unauthorized) problems.Add($"unsigned original answered {(int)raw}, expected 401");
            }
        }

        if (problems.Count > 0)
        {
            // Only a copy created in THIS run may be removed; an authenticated asset that was already there (existing) is left alone.
            if (!existing) await TryDeleteCopyAsync(row.PublicId, ct);
            return ("failed", "verification failed: " + string.Join("; ", problems), false, null);
        }

        // 5. only now does the database point at the authenticated copy (optimistic: the row must still hold the old URL)
        var changed = row.Table == "PropertyImages"
            ? await _db.PropertyImages.Where(i => i.Id == row.Id && i.Url == row.Url).ExecuteUpdateAsync(s => s.SetProperty(i => i.Url, storedRef!), ct)
            : await _db.ShortStayListingPhotos.Where(i => i.Id == row.Id && i.Url == row.Url).ExecuteUpdateAsync(s => s.SetProperty(i => i.Url, storedRef!), ct);
        if (changed != 1) return ("failed", "the row changed while it was being migrated; copy kept, nothing updated (a rerun will reconcile)", false, null);

        // 6. optionally take the public legacy copy away
        var retired = false;
        if (o.RetireLegacy)
        {
            // The public copy is shared by everything that stored the same reference: another photo row, or a social post that
            // kept the photo URL when it was created. Removing it would break those, so it stays until nothing points at it.
            var holder = await StillReferencedByAsync(row, ct);
            if (holder is not null)
                return ("migrated", $"row updated; the public legacy copy was KEPT because it is still referenced by {holder}", false, storedRef);

            var del = await _cloudinary.DestroyAsync(new DeletionParams(row.PublicId) { Type = "upload", Invalidate = true });
            retired = del.Error is null && (del.Result == "ok" || del.Result == "not found");
            if (!retired) return ("migrated", "row updated; the public legacy copy could NOT be retired: " + (del.Error?.Message ?? del.Result), false, storedRef);
        }

        return ("migrated", retired ? "authenticated copy verified, row updated, public copy retired" : "authenticated copy verified, row updated (public copy still exists)", retired, storedRef);
    }

    /// <summary>Where else the same public reference is stored (the row being migrated is excluded); null when nowhere.</summary>
    private async Task<string?> StillReferencedByAsync(Row row, CancellationToken ct)
    {
        if (await _db.PropertyImages.IgnoreQueryFilters().AnyAsync(i => i.Url == row.Url && !(row.Table == "PropertyImages" && i.Id == row.Id), ct))
            return "another property photo row";
        if (await _db.ShortStayListingPhotos.IgnoreQueryFilters().AnyAsync(i => i.Url == row.Url && !(row.Table == "ShortStayListingPhotos" && i.Id == row.Id), ct))
            return "another short-stay photo row";
        if (await _db.SocialPostContents.IgnoreQueryFilters().AnyAsync(c => c.ImageUrl == row.Url, ct))
            return "a social post (SocialPostContents.ImageUrl)";
        return null;
    }

    /// <summary>
    /// Undoes a backfill from its own report: every <c>migrated</c> line carries the old (public) and the new (authenticated)
    /// reference, so the row is pointed back at the public copy. Nothing is deleted anywhere. It refuses a row whose public copy
    /// is gone (retired) and a row that no longer holds the new reference (changed since). Whether the public copy exists is asked
    /// of the provider's Admin API, never of the CDN: a retired file can keep answering 200 from the CDN cache for a while.
    /// Dry run unless <paramref name="apply"/>.
    /// </summary>
    public async Task<BackfillSummary> RestoreFromReportAsync(string reportPath, bool apply, Action<BackfillItem>? progress = null, CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        var items = new List<BackfillItem>();
        foreach (var line in File.ReadLines(reportPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("Outcome", out var oc) || oc.GetString() != "migrated") continue;
            var item = doc.RootElement.Deserialize<BackfillItem>();
            if (item?.OldUrl is not null && item.NewUrl is not null) items.Add(item);
        }

        var publicIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in items.Where(i => LegacyUrl.IsMatch(i.OldUrl!)).Select(i => i.PublicId).Distinct().Chunk(100))
        {
            // type=upload explicitly: without it the authenticated copy of the same provider id would count as a public copy
            var found = await _cloudinary.ListResourcesAsync(new ListSpecificResourcesParams { PublicIds = chunk.ToList(), Type = "upload" }, ct);
            if (found.Error is not null) throw new InvalidOperationException("Could not ask the provider which public copies exist: " + found.Error.Message);
            foreach (var r in found.Resources ?? []) publicIds.Add(r.PublicId);
        }

        int restored = 0, skipped = 0, failed = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            string outcome, detail;
            if (!LegacyUrl.IsMatch(item.OldUrl!)) { outcome = "skipped"; detail = "the old reference is not a plain public original URL"; }
            else if (!publicIds.Contains(item.PublicId)) { outcome = "failed"; detail = "the public copy no longer exists at the provider (retired or removed); the row is NOT restored"; }
            else if (!apply) { outcome = "dry-run"; detail = "would point the row back at its public copy"; }
            else
            {
                var changed = item.Table == "PropertyImages"
                    ? await _db.PropertyImages.Where(i => i.Id == item.Id && i.Url == item.NewUrl).ExecuteUpdateAsync(s => s.SetProperty(i => i.Url, item.OldUrl), ct)
                    : await _db.ShortStayListingPhotos.Where(i => i.Id == item.Id && i.Url == item.NewUrl).ExecuteUpdateAsync(s => s.SetProperty(i => i.Url, item.OldUrl), ct);
                (outcome, detail) = changed == 1 ? ("restored", "row points at the public copy again") : ("skipped", "the row no longer holds the migrated reference (changed since); left alone");
            }

            progress?.Invoke(item with { Outcome = outcome, Detail = detail, Attempts = 0, Millis = 0 });
            switch (outcome) { case "restored": restored++; break; case "failed": failed++; break; default: skipped++; break; }
        }
        return new BackfillSummary(apply, items.Count, restored, 0, skipped, failed, 0, total.ElapsedMilliseconds);
    }

    private async Task<HttpStatusCode> StatusAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Accept", "image/jpeg");
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            return res.StatusCode;
        }
        catch (HttpRequestException) { throw new TransientBackfillException("verification request failed", null); }
    }

    private async Task TryDeleteCopyAsync(string publicId, CancellationToken ct)
    {
        try { await _cloudinary.DestroyAsync(new DeletionParams(publicId) { Type = CloudinaryMediaStorageService.AuthenticatedDeliveryType, Invalidate = true }); }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not remove a copy that failed verification ({PublicId}).", publicId); }
    }

    private static TransientBackfillException Transient(string message, HttpStatusCode status)
        => new($"{message} (HTTP {(int)status})", null);

    private sealed class TransientBackfillException(string message, Exception? inner) : Exception(message, inner);
}
