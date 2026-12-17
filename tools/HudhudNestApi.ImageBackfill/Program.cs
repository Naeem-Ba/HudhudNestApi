// Moves legacy PUBLIC listing photos to authenticated storage (watermark design A'). See docs/security/image-watermarking/backfill.md.
//
//   Dry run (default, changes nothing):
//     dotnet run --project tools/HudhudNestApi.ImageBackfill -- --confirm-cloud <cloud> --confirm-database <db>
//   Apply a first batch of 50:
//     ... --apply --max-images 50 --report ./backfill-report.jsonl
//
// Configuration (never on the command line): ConnectionStrings__DefaultConnection, Cloudinary__CloudName / __ApiKey / __ApiSecret,
// ImageDelivery__WatermarkVersion. Options: --apply --batch-size N --max-images N --max-per-minute N --max-attempts N
//   --public-id-prefix P --retire-legacy (needs --public-id-prefix) --report PATH --restore-from REPORT (undo, dry run unless --apply)
//   --confirm-cloud NAME --confirm-database NAME
// The two --confirm-* values are mandatory: they must equal the cloud and database this process is configured for.
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Infrastructure.Media;
using HudhudNestApi.Infrastructure.Media.Backfill;
using HudhudNestApi.Infrastructure.Persistence;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
bool Flag(string n) => args.Contains("--" + n);
string? Arg(string n) { var i = Array.IndexOf(args, "--" + n); return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null; }
int IntArg(string n, int d) => int.TryParse(Arg(n), out var v) ? v : d;

var connectionString = config.GetConnectionString("DefaultConnection") ?? config["ConnectionStrings:DefaultConnection"];
var cloud = new CloudinaryOptions
{
    CloudName = config["Cloudinary:CloudName"] ?? string.Empty,
    ApiKey = config["Cloudinary:ApiKey"] ?? string.Empty,
    ApiSecret = config["Cloudinary:ApiSecret"] ?? string.Empty,
};
var version = config["ImageDelivery:WatermarkVersion"] ?? "v1";

if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(cloud.CloudName) || string.IsNullOrWhiteSpace(cloud.ApiKey) || string.IsNullOrWhiteSpace(cloud.ApiSecret))
{
    Console.Error.WriteLine("Missing configuration: ConnectionStrings__DefaultConnection and Cloudinary__CloudName/__ApiKey/__ApiSecret are required.");
    return 2;
}

var dbName = new NpgsqlConnectionStringBuilder(connectionString).Database;
if (!string.Equals(Arg("confirm-cloud"), cloud.CloudName, StringComparison.Ordinal) || !string.Equals(Arg("confirm-database"), dbName, StringComparison.Ordinal))
{
    Console.Error.WriteLine("Refused: --confirm-cloud and --confirm-database must equal the configured cloud name and database name. This guards against pointing the tool at the wrong environment.");
    Console.Error.WriteLine($"Configured database: {dbName}   (cloud name is not echoed; type it yourself)");
    return 2;
}

var delivery = new ImageDeliveryOptions { Enabled = true, WatermarkVersion = version };
var monitor = new FixedMonitor<ImageDeliveryOptions>(delivery);
var cloudOptions = Options.Create(cloud);
var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;

await using var db = new AppDbContext(dbOptions);
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
var runner = new ListingImageBackfill(db, cloudOptions, new CloudinaryImageDeliveryService(cloudOptions, monitor), monitor, http, NullLogger<ListingImageBackfill>.Instance);

var options = new ListingImageBackfillOptions
{
    Apply = Flag("apply"),
    BatchSize = IntArg("batch-size", 25),
    MaxImages = IntArg("max-images", 0),
    MaxPerMinute = IntArg("max-per-minute", 30),
    MaxAttempts = IntArg("max-attempts", 3),
    PublicIdPrefix = Arg("public-id-prefix"),
    RetireLegacy = Flag("retire-legacy"),
    ReportPath = Arg("report"),
};
if (options.RetireLegacy && !options.Apply) { Console.Error.WriteLine("--retire-legacy only makes sense with --apply."); return 2; }
// A cloud can be shared by two environments (Staging and Production use folder roots inside one cloud): deleting public copies must
// always be limited to the folder root of the environment being migrated.
if (options.RetireLegacy && string.IsNullOrWhiteSpace(options.PublicIdPrefix)) { Console.Error.WriteLine("--retire-legacy requires --public-id-prefix (the folder root of this environment)."); return 2; }

var restoreFrom = Arg("restore-from");
if (restoreFrom is not null)
{
    if (options.RetireLegacy) { Console.Error.WriteLine("--restore-from cannot be combined with --retire-legacy."); return 2; }
    if (!File.Exists(restoreFrom)) { Console.Error.WriteLine("Report file not found."); return 2; }
    Console.WriteLine(options.Apply ? $"RESTORE (apply) on database '{dbName}' from the report" : $"RESTORE DRY RUN on database '{dbName}' (nothing is changed). Add --apply to act.");
    var rn = 0;
    var restoreSummary = await runner.RestoreFromReportAsync(restoreFrom, options.Apply, item =>
    {
        rn++;
        Console.WriteLine($"{rn,5}  {item.Table,-22} {item.Id}  {item.Outcome,-10} {item.Detail}");
    });
    Console.WriteLine();
    Console.WriteLine($"{(restoreSummary.Applied ? "RESTORED" : "DRY RUN")}: candidates {restoreSummary.Candidates}, restored {restoreSummary.Migrated}, skipped/dry {restoreSummary.Skipped}, failed {restoreSummary.Failed}");
    return restoreSummary.Failed > 0 ? 1 : 0;
}

Console.WriteLine(options.Apply
    ? $"APPLY on database '{dbName}', watermark {version}, max {(options.MaxImages == 0 ? "all" : options.MaxImages.ToString())} photos, {options.MaxPerMinute}/min{(options.RetireLegacy ? ", RETIRING public legacy copies" : "")}"
    : $"DRY RUN on database '{dbName}' (nothing is changed). Add --apply to act.");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.Error.WriteLine("Stopping after the current photo..."); };

var n = 0;
var summary = await runner.RunAsync(options, item =>
{
    n++;
    Console.WriteLine($"{n,5}  {item.Table,-22} {item.Id}  {item.Outcome,-22} {item.Millis,6} ms  {item.Detail}");
}, cts.Token);

Console.WriteLine();
Console.WriteLine($"{(summary.Applied ? "APPLIED" : "DRY RUN")}: candidates {summary.Candidates}, migrated {summary.Migrated}, retired {summary.Retired}, skipped/dry {summary.Skipped}, failed {summary.Failed}, {summary.Millis / 1000.0:F1}s");
return summary.AnyFailed ? 1 : 0;

sealed class FixedMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
