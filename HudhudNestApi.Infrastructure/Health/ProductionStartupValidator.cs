using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Infrastructure.Auth.Services;
using HudhudNestApi.Infrastructure.Email;
using HudhudNestApi.Infrastructure.Security.DataProtection;

namespace HudhudNestApi.Infrastructure.Health;

public sealed class ProductionStartupValidator : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<ProductionStartupValidator> _logger;

    public ProductionStartupValidator(
        IServiceProvider services,
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<ProductionStartupValidator> logger)
    {
        _services = services;
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_environment.IsProduction())
        {
            return;
        }

        ValidateProductionDatabaseConnection();
        ValidateSecrets();
        ValidateSmsSettings();
        ValidateEmailSettings();
        ValidatePaymentSettings();
        WarnWhenKeyRingIsUnencrypted();
        await ValidatePostGisAsync(cancellationToken);

        _logger.LogInformation("Production startup validation completed successfully.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void WarnWhenKeyRingIsUnencrypted() =>
        DataProtectionKeyEncryption.WarnWhenUnencrypted(_configuration, _logger);

    private void ValidateProductionDatabaseConnection()
    {
        var rawConnectionString = Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? _configuration.GetConnectionString("DefaultConnection")
            ?? string.Empty;

        if (string.IsNullOrWhiteSpace(rawConnectionString))
        {
            throw new InvalidOperationException(
                "Production database connection is missing. Configure DATABASE_URL or ConnectionStrings:DefaultConnection.");
        }

        if (rawConnectionString.Contains("Trust Server Certificate=true", StringComparison.OrdinalIgnoreCase) ||
            rawConnectionString.Contains("TrustServerCertificate=true", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Production database connection must not use Trust Server Certificate=true. Use a trusted CA certificate with SSL Mode=Require or VerifyFull.");
        }
    }

    // OtpService and HmacPhoneNumberLookupHasher read their keys in their constructors, i.e. on the
    // first request that needs them, so without this check a service missing either key started,
    // reported ready and then answered 500 to every phone registration and login.
    private void ValidateSecrets() => ProductionSecretsPolicy.EnsureValid(_configuration);

    private void ValidateSmsSettings()
    {
        using var scope = _services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<SmsProviderOptions>>().Value;
        options.ValidateForEnvironment(_environment.EnvironmentName);
    }

    private void ValidateEmailSettings()
    {
        using var scope = _services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<EmailOptions>>().Value;
        options.ValidateForEnvironment(_environment.EnvironmentName);
    }

    // Electronic payments are switched off by default. These are the ways a mistake could turn on something unsafe:
    // the sandbox provider (which takes no money) offered to real customers, or real payments with invoices that
    // carry no legal seller. Both refuse to boot rather than run quietly wrong.
    private void ValidatePaymentSettings()
    {
        using var scope = _services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<HudhudNestApi.Application.Payments.PaymentOptions>>().Value;

        if (options.AllowTestProvider)
        {
            throw new InvalidOperationException(
                "Payments:AllowTestProvider must be false in Production. The sandbox payment provider is for development and staging only.");
        }

        if (!options.Enabled)
        {
            return;
        }

        if (!options.Seller.IsComplete)
        {
            throw new InvalidOperationException(
                "Payments:Enabled is true but Payments:Seller (Name, Address, Country) is incomplete. Invoices need the legal seller; set it before enabling payments.");
        }

        if (!Uri.TryCreate(options.ReturnBaseUrl, UriKind.Absolute, out var returnUri) || returnUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                "Payments:Enabled is true but Payments:ReturnBaseUrl is not an absolute https URL.");
        }
    }

    private async Task ValidatePostGisAsync(CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var healthCheck = scope.ServiceProvider.GetRequiredService<PostGisHealthCheck>();
        var result = await healthCheck.CheckHealthAsync(
            new HealthCheckContext
            {
                Registration = new HealthCheckRegistration(
                    "postgis-startup",
                    _ => healthCheck,
                    HealthStatus.Unhealthy,
                    tags: null)
            },
            cancellationToken);

        if (result.Status != HealthStatus.Healthy)
        {
            throw new InvalidOperationException(
                $"PostGIS startup validation failed: {result.Description}",
                result.Exception);
        }
    }
}
