using System.Net.Http.Headers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Contracts;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Domain.Users.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Real HTTP-lifecycle fixture for the Investment Discovery module (Phase 2, §16-17). Boots the
/// actual <c>Program</c> host against an isolated PostgreSQL instance (never production), mints
/// access tokens through the real <see cref="ITokenService"/>/Identity stack so JwtBearer's
/// security-stamp validation (see JwtAuthenticationRegistration.OnTokenValidated) is exercised
/// for real, and fakes only <see cref="IMediaStorageService"/> (Cloudinary) since no live
/// provider credentials exist in this environment — everything else in the request pipeline
/// (routing, [Authorize], MediatR, EF Core/Postgres, FluentValidation) is the genuine article.
/// </summary>
public sealed class InvestmentApiTestFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly IReadOnlyDictionary<string, string?> _extraConfiguration;
    private readonly Action<IServiceCollection>? _configureServices;

    public InvestmentApiTestFactory() : this((IReadOnlyDictionary<string, string?>?)null)
    {
    }

    /// <summary>Lets a test class replace a service (for example the geocoding provider) with a stand-in.</summary>
    internal InvestmentApiTestFactory(Action<IServiceCollection> configureServices) : this((IReadOnlyDictionary<string, string?>?)null)
    {
        _configureServices = configureServices;
    }

    /// <summary>Both: extra configuration and a replaced service (for example a stand-in challenge verifier).</summary>
    internal InvestmentApiTestFactory(IReadOnlyDictionary<string, string?> extraConfiguration, Action<IServiceCollection> configureServices)
        : this(extraConfiguration)
    {
        _configureServices = configureServices;
    }

    /// <summary>Lets a test class switch a feature on (for example Payments:Enabled) without touching the shared defaults.</summary>
    internal InvestmentApiTestFactory(IReadOnlyDictionary<string, string?>? extraConfiguration)
    {
        _extraConfiguration = extraConfiguration ?? new Dictionary<string, string?>();
        _connectionString =
            Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? throw new InvalidOperationException(
                "A PostgreSQL test connection string is required. Set " +
                "TEST_POSTGRES_CONNECTION_STRING or ConnectionStrings__DefaultConnection.");
    }

    public FakeMediaStorageService Media { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureLogging(logging => logging.ClearProviders());

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["RateLimiting:Redis:Enabled"] = "false",
                ["DataProtection:PersistKeysToDatabase"] = "true",
                ["OtpSettings:SecretKey"] = "integration-test-otp-secret-key-at-least-32-bytes",
                ["Security:PhoneLookupHmacKey"] = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
            });
            configuration.AddInMemoryCollection(_extraConfiguration);
        });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDataProtectionProvider>();
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());

            services.RemoveAll<IMediaStorageService>();
            services.AddSingleton<IMediaStorageService>(Media);

            _configureServices?.Invoke(services);
        });
    }

    /// <summary>Applies pending migrations (no-op if already current) and truncates every
    /// mutable table so each test class starts from a clean, isolated slate — never touches a
    /// database this factory did not itself connect to via the injected connection string.</summary>
    ///
    /// <remarks>
    /// Accessing <see cref="Services"/> above builds and starts the WebApplicationFactory host,
    /// which runs <c>Program.cs</c>'s best-effort <c>SeedReferenceDataAsync()</c> (roles,
    /// governorates, etc.) *before* the <see cref="AppDbContext.Database.MigrateAsync"/> call
    /// below has created any schema — against a brand-new database that first-run seed attempt
    /// fails (tables don't exist yet) and is swallowed by design (it must not block the app from
    /// serving requests). Re-running the same idempotent seeder here, after migrations, closes
    /// that startup race so role-dependent fixtures (e.g. <see cref="SeedUserAsync"/> with an
    /// "ADMIN" role) don't depend on seeding having already succeeded by luck of test ordering
    /// against a shared database.
    /// </remarks>
    public async Task PrepareDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
        await DatabaseSeeder.SeedAsync(scope.ServiceProvider);
        await TruncateMutableTablesAsync(db);

        // The lookup tables were just emptied, so a cached catalog no longer matches them.
        await scope.ServiceProvider.GetRequiredService<HudhudNestApi.Application.Common.Interfaces.ICommonLookupService>()
            .RefreshAllAsync();
    }

    public async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    public async Task InScopeAsync(Func<IServiceProvider, Task> action)
    {
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider);
    }

    /// <summary>Seeds a real Identity user + UserAccount + role(s), then mints a real access
    /// token via the production <see cref="ITokenService"/> using that user's actual current
    /// SecurityStamp — the same value the JwtBearer pipeline validates on every request. This is
    /// not a bypass of authentication: it is the same signing/claims code path the API's own
    /// login endpoint uses, without re-deriving login/OTP behavior already covered by
    /// HudhudNestApi.Auth.Tests.</summary>
    public Task<SeededUser> SeedUserAsync(string emailPrefix, params string[] roles) =>
        InScopeAsync(async services =>
        {
            var registrationIdentity = services.GetRequiredService<IRegisterIdentityService>();
            var userIdentity = services.GetRequiredService<IUserIdentityReadService>();
            var tokenService = services.GetRequiredService<ITokenService>();
            var db = services.GetRequiredService<AppDbContext>();

            var email = $"{emailPrefix}.{Guid.NewGuid():N}@investment-tests.local".ToLowerInvariant();
            var now = DateTime.UtcNow;
            var identityId = Guid.NewGuid();

            var createResult = await registrationIdentity.CreateAsync(
                new CreateIdentityAccount(
                    UserAccountId: identityId,
                    Email: email,
                    PhoneNumber: null,
                    Password: "StrongPass!123",
                    LegacyFirstName: "Test",
                    LegacyLastName: "User",
                    LegacyCreatedAtUtc: now,
                    EmailConfirmed: true,
                    LegacyProfileImageUrl: null,
                    PhoneConfirmed: false),
                CancellationToken.None);

            if (!createResult.Succeeded)
                throw new InvalidOperationException("Failed to seed integration-test identity.");

            db.UserAccounts.Add(UserAccount.Create(identityId, "Test", "User", now));
            await db.SaveChangesAsync(CancellationToken.None);

            foreach (var role in roles)
            {
                var roleResult = await registrationIdentity.AddToRoleAsync(identityId, role, CancellationToken.None);
                if (!roleResult.Succeeded)
                    throw new InvalidOperationException($"Failed to add role '{role}' to seeded test identity.");
            }

            var snapshot = await userIdentity.FindByIdAsync(identityId, CancellationToken.None)
                ?? throw new InvalidOperationException("Seeded integration-test identity could not be reloaded.");

            var token = tokenService.GenerateAccessToken(
                new AccessTokenSubject(identityId, email, email, snapshot.SecurityStamp),
                roles);

            return new SeededUser(identityId, email, token);
        });

    /// <summary>Minimal valid Property row to satisfy InvestmentProjects' FK — investments never
    /// duplicate Property fields, they reference this row (Phase 1 spec).</summary>
    public Task<Guid> SeedPropertyAsync(Guid ownerId) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create(
                $"Test Property {Guid.NewGuid():N}", "Integration test property", ownerId, ListingType.ForSale);
            db.Properties.Add(property);
            await db.SaveChangesAsync(CancellationToken.None);
            return property.Id;
        });

    /// <summary>A listing of somebody who is not an administrator: nobody decides about a project on their own property.</summary>
    public async Task<Guid> SeedStrangersPropertyAsync() =>
        await SeedPropertyAsync((await SeedUserAsync("owner", RoleNames.User)).Id);

    /// <summary>An office (agency) to be the offering party of investment projects (audit D-02). Verified by an
    /// administrator by default, through the entity's own verification method and history row.</summary>
    public Task<Guid> SeedOfferingAgencyAsync(Guid ownerUserId, bool verified = true, bool active = true) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var slug = $"office-{Guid.NewGuid():N}"[..20];
            var agency = Agency.Create($"Test Office {slug}", slug, ownerUserId, "SY", DateTime.UtcNow);
            if (verified)
            {
                db.AgencyVerificationEvents.Add(agency.SetVerification(
                    AgencyVerificationStatus.Verified, ownerUserId, "integration test", DateTime.UtcNow));
            }
            if (!active)
                agency.Deactivate(DateTime.UtcNow);
            db.Agencies.Add(agency);
            await db.SaveChangesAsync(CancellationToken.None);
            return agency.Id;
        });

    /// <summary>Makes an existing account a member of an office, the way accepting an invitation does.</summary>
    public Task JoinAgencyAsync(Guid userId, Guid agencyId) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var user = await db.UserAccounts.SingleAsync(u => u.Id == userId);
            user.JoinAgency(agencyId, DateTime.UtcNow);
            await db.SaveChangesAsync(CancellationToken.None);
        });

    /// <summary>A listing attributed to an office (<c>Property.AgencyId</c>), published by <paramref name="ownerId"/>.</summary>
    public Task<Guid> SeedAgencyPropertyAsync(Guid ownerId, Guid agencyId) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create(
                $"Office Property {Guid.NewGuid():N}", "Integration test property", ownerId, ListingType.ForSale);
            property.SetAgency(agencyId);
            db.Properties.Add(property);
            await db.SaveChangesAsync(CancellationToken.None);
            return property.Id;
        });

    /// <summary>Seeds an InvestmentProject directly at an arbitrary lifecycle status by driving
    /// its real state-machine methods in sequence (never an arbitrary field assignment) — lets
    /// tests start from Approved/Published/etc. without re-exercising every HTTP workflow step
    /// for fixture setup.</summary>
    public Task<Guid> SeedInvestmentProjectAsync(
        Guid propertyId,
        Guid ownerUserId,
        InvestmentProjectStatus status = InvestmentProjectStatus.Draft,
        decimal targetAmount = 100_000m,
        decimal minimumInvestment = 1_000m,
        Guid? offeringAgencyId = null,
        Guid? ownershipVerifiedBy = null) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();

            var project = InvestmentProject.Create(
                propertyId, ownerUserId, $"Test Project {Guid.NewGuid():N}",
                "Integration test project description.", InvestmentProjectType.Residential,
                offeringAgencyId: offeringAgencyId);

            project.UpdateInvestmentParameters(
                targetAmount, minimumInvestment, null, "USD", 12, 5m, 10m);

            if (status is not InvestmentProjectStatus.Draft)
                project.SubmitForReview();
            if (ownershipVerifiedBy is { } verifier && status is not InvestmentProjectStatus.Draft)
                project.VerifyOwnership(verifier, "integration test");
            if (status is InvestmentProjectStatus.Approved or InvestmentProjectStatus.Scheduled
                or InvestmentProjectStatus.Published or InvestmentProjectStatus.Suspended or InvestmentProjectStatus.Closed)
                project.Approve();
            if (status is InvestmentProjectStatus.Scheduled or InvestmentProjectStatus.Published
                or InvestmentProjectStatus.Suspended or InvestmentProjectStatus.Closed)
                project.Schedule(null);
            if (status is InvestmentProjectStatus.Published or InvestmentProjectStatus.Suspended or InvestmentProjectStatus.Closed)
                project.Publish();
            if (status is InvestmentProjectStatus.Suspended or InvestmentProjectStatus.Closed)
                project.Suspend();
            if (status is InvestmentProjectStatus.Closed)
                project.Close();
            if (status is InvestmentProjectStatus.Rejected)
                project.Reject("Integration test rejection reason.");

            db.InvestmentProjects.Add(project);
            await db.SaveChangesAsync(CancellationToken.None);
            return project.Id;
        });

    public Task SeedFinancialsAsync(Guid projectId) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var financials = InvestmentProjectFinancials.Create(projectId);
            financials.UpdateCosts(50_000m, 5_000m, 0m, 2_000m, 1_000m, 1_000m, 500m, 500m, 1_000m);
            db.InvestmentProjectFinancials.Add(financials);
            await db.SaveChangesAsync(CancellationToken.None);
        });

    public Task SeedRiskAsync(Guid projectId) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var risk = InvestmentRiskAssessment.Create(
                projectId, InvestmentRiskLevel.Medium, InvestmentRiskLevel.Medium, InvestmentRiskLevel.Low,
                InvestmentRiskLevel.Medium, InvestmentRiskLevel.Low, InvestmentRiskLevel.Medium,
                45, "Indicative, non-guaranteed risk summary for testing.");
            db.InvestmentRiskAssessments.Add(risk);
            await db.SaveChangesAsync(CancellationToken.None);
        });

    public Task<Guid> SeedDocumentAsync(Guid projectId, bool isPublic, InvestmentDocumentType type = InvestmentDocumentType.ProjectPlan) =>
        InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var document = InvestmentDocument.Create(
                projectId, type, "test-document.pdf", "fake", $"fake-{Guid.NewGuid():N}",
                $"https://fake.local/{Guid.NewGuid():N}.pdf", null, isPublic);
            db.InvestmentDocuments.Add(document);
            await db.SaveChangesAsync(CancellationToken.None);
            return document.Id;
        });

    public HttpClient AuthedClient(string? token = null)
    {
        var client = CreateClient();
        if (!string.IsNullOrWhiteSpace(token))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Same routine as PostgresAuthTestFactory's — truncates every mapped table except
    /// the shared Roles table (never re-seed roles per test) and __EFMigrationsHistory.</summary>
    private static async Task TruncateMutableTablesAsync(AppDbContext db)
    {
        var roleEntity = db.Model.FindEntityType(typeof(HudhudNestApi.Infrastructure.Identity.Entities.ApplicationRole));
        var roleTable = roleEntity?.GetTableName();
        var roleSchema = roleEntity?.GetSchema() ?? "public";

        var modelTables = db.Model.GetEntityTypes()
            .Select(e => new { Table = e.GetTableName(), Schema = e.GetSchema() ?? "public" })
            .Where(x => !string.IsNullOrWhiteSpace(x.Table))
            .Distinct()
            .Where(x => !string.Equals(x.Table, roleTable, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(x.Schema, roleSchema, StringComparison.OrdinalIgnoreCase))
            .Where(x => !string.Equals(x.Table, "__EFMigrationsHistory", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (modelTables.Length == 0)
            return;

        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
            await connection.OpenAsync();

        try
        {
            var existingTables = new HashSet<string>(StringComparer.Ordinal);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT table_schema, table_name
                    FROM information_schema.tables
                    WHERE table_type = 'BASE TABLE'
                      AND table_schema NOT IN ('pg_catalog', 'information_schema');
                    """;
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    existingTables.Add($"{reader.GetString(0)}{reader.GetString(1)}");
            }

            var tablesToTruncate = modelTables
                .Where(x => existingTables.Contains($"{x.Schema}{x.Table}"))
                .Select(x => $"\"{x.Schema}\".\"{x.Table!.Replace("\"", "\"\"")}\"")
                .ToArray();

            if (tablesToTruncate.Length == 0)
                return;

            var sql = $"TRUNCATE TABLE {string.Join(", ", tablesToTruncate)} RESTART IDENTITY CASCADE;";
            await HudhudNestApi.Integration.Tests.TestInfrastructure.TruncateRetry.ExecuteAsync(db, sql);
        }
        finally
        {
            if (shouldClose)
                await connection.CloseAsync();
        }
    }
}

public sealed record SeededUser(Guid Id, string Email, string AccessToken);

/// <summary>In-memory stand-in for Cloudinary — no real provider credentials exist in this test
/// environment. Exercises the exact same IMediaStorageService contract AddInvestmentDocumentCommandHandler
/// depends on, so document-upload HTTP tests still verify real routing/auth/validation/EF
/// persistence; only the actual network call to Cloudinary is faked.</summary>
public sealed class FakeMediaStorageService : IMediaStorageService
{
    /// <summary>Public ids of the files stored through the private path, so a test can prove a deed never went to the
    /// public store. Signed links are faked as <c>https://fake.local/signed/&lt;publicId&gt;</c>.</summary>
    public System.Collections.Concurrent.ConcurrentBag<string> PrivateUploads { get; } = new();
    public System.Collections.Concurrent.ConcurrentBag<string> PublicUploads { get; } = new();

    public Task<MediaUploadResult> UploadImageAsync(
        Stream content, string fileName, string contentType, string folder, CancellationToken cancellationToken = default)
    {
        var publicId = $"fake-{Guid.NewGuid():N}";
        PublicUploads.Add(publicId);
        return Task.FromResult(MediaUploadResult.Success($"https://fake.local/{folder}/{Guid.NewGuid():N}-{fileName}", publicId));
    }

    public Task<MediaUploadResult> UploadPrivateImageAsync(
        Stream content, string fileName, string contentType, string folder, CancellationToken cancellationToken = default)
    {
        var publicId = $"fake-private-{Guid.NewGuid():N}";
        PrivateUploads.Add(publicId);
        return Task.FromResult(MediaUploadResult.Success($"https://fake.local/private/{folder}/{Guid.NewGuid():N}-{fileName}", publicId));
    }

    public string? CreatePrivateDownloadUrl(string storedUrl, string? publicId, TimeSpan lifetime) =>
        publicId is not null && publicId.StartsWith("fake-private-", StringComparison.Ordinal)
            ? $"https://fake.local/signed/{publicId}"
            : null;

    public Task DeleteImageAsync(string publicId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
