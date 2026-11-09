using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Infrastructure.Identity.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Seeds;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var context =
            services.GetRequiredService<AppDbContext>();

        var roleManager =
            services.GetRequiredService<
                RoleManager<ApplicationRole>>();

        var logger = services
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("DatabaseSeeder");

        var providerName =
            context.Database.ProviderName ?? string.Empty;

        var isPostgres = providerName.Contains(
            "Npgsql",
            StringComparison.OrdinalIgnoreCase);

        if (isPostgres)
        {
            var strategy =
                context.Database.CreateExecutionStrategy();

            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction =
                    await context.Database.BeginTransactionAsync(
                        cancellationToken);

                await context.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_xact_lock(20260621194421::bigint);",
                    cancellationToken);

                logger.LogInformation(
                    "Database seed lock acquired.");

                await CurrencySeed.SeedAsync(context);
                await GovernoratesSeed.SeedAsync(context);
                await NeighborhoodsSeed.SeedAsync(context);
                await SyncLocationCatalogAsync(context, logger, cancellationToken);
                await PropertyTypesSeed.SeedAsync(context);
                await AccommodationTypesSeed.SeedAsync(context);
                await AmenitiesSeed.SeedAsync(context);
                await PlansSeed.SeedAsync(context);
                await ApplicationRolesSeed.SeedAsync(roleManager);

                await transaction.CommitAsync(
                    cancellationToken);

                logger.LogInformation(
                    "Database seed completed.");
            });

            return;
        }

        await CurrencySeed.SeedAsync(context);
        await GovernoratesSeed.SeedAsync(context);
        await NeighborhoodsSeed.SeedAsync(context);
        await SyncLocationCatalogAsync(context, logger, cancellationToken);
        await PropertyTypesSeed.SeedAsync(context);
        await AccommodationTypesSeed.SeedAsync(context);
        await AmenitiesSeed.SeedAsync(context);
        await PlansSeed.SeedAsync(context);
        await ApplicationRolesSeed.SeedAsync(roleManager);
    }

    /// <summary>
    /// Mirrors the original lookup tables into the location catalog and links existing listings to it. Idempotent
    /// and additive: a second run changes nothing, and it never edits the old tables or a listing's old columns.
    /// </summary>
    private static async Task SyncLocationCatalogAsync(AppDbContext context, ILogger logger, CancellationToken ct)
    {
        var sync = new HudhudNestApi.Infrastructure.Locations.LocationLegacySync(
            context,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HudhudNestApi.Infrastructure.Locations.LocationLegacySync>.Instance);
        var report = await sync.SyncAllAsync(ct);
        logger.LogInformation(
            "Location catalog sync: +{Governorates} governorates, +{Districts} districts, +{Neighborhoods} neighborhoods, {Properties} listings linked, {Unmappable} unmappable.",
            report.GovernoratesLinked, report.DistrictsLinked, report.NeighborhoodsLinked, report.PropertiesLinked, report.Unmappable);
    }
}
