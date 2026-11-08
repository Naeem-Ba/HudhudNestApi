using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.TestInfrastructure;

/// <summary>
/// Test host for the Phone Auth integration flow.
///
/// It keeps the real API pipeline, controllers, MediatR, EF Core, Identity,
/// refresh-token persistence, and routing, but replaces external OTP/SMS
/// dependencies with deterministic test doubles.
/// </summary>
public sealed class PhoneAuthWebApplicationFactory
    : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"HudhudNestApiPhoneAuthTests_{Guid.NewGuid():N}";

    public PhoneAuthWebApplicationFactory()
    {
        TestSecuritySettings.EnsureEnvironmentConfigured();
    }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseStableTestLogging();

        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] =
    TestSecuritySettings.JwtIssuer,

                ["Jwt:Audience"] =
    TestSecuritySettings.JwtAudience,

                ["Jwt:Key"] =
    TestSecuritySettings.JwtKey,

                ["OtpSettings:SecretKey"] =
    TestSecuritySettings.OtpSecretKey,

                ["Security:PhoneLookupHmacKey"] =
    TestSecuritySettings.PhoneLookupHmacKey,

                // CI enables the Redis-backed limiter for the whole test process.
                // Give this host its own key namespace so another factory cannot
                // exhaust auth-login for TestServer's shared "unknown" client IP.
                ["RateLimiting:Redis:InstanceName"] =
    $"HudhudNestApiTests:PhoneAuth:{_databaseName}:"
            };

            TestHostConfiguration.AddDataProtectionSettings(
                settings,
                nameof(PhoneAuthWebApplicationFactory));

            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.UseEphemeralDataProtection();

            services.UseInMemoryAppDbContext(_databaseName);

            services.RemoveAll<IOtpService>();
            services.AddSingleton<IOtpService, DeterministicOtpService>();

            services.RemoveAll<ISmsService>();
            services.AddSingleton<ISmsService, AlwaysSuccessfulSmsService>();

            services.RemoveAll<IRefreshTokenRepository>();
            services.AddScoped<EfInMemoryRefreshTokenRepository>();
            services.AddScoped<IRefreshTokenRepository>(sp =>
                sp.GetRequiredService<EfInMemoryRefreshTokenRepository>());
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);

        TestHostConfiguration.SeedApplicationRoles(host.Services);

        return host;
    }

    /// <summary>
    /// Confirms an address the way the emailed link would. Sign-in refuses an unconfirmed address
    /// (QA phase 25, P4-D11), so a test that registers by email and then signs in confirms it first.
    /// </summary>
    public async Task ConfirmEmailAsync(string email)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<HudhudNestApi.Infrastructure.Identity.Entities.ApplicationUser>>();
        var user = await users.FindByEmailAsync(email) ?? throw new InvalidOperationException("No account for " + email);
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var result = await users.ConfirmEmailAsync(user, token);
        if (!result.Succeeded) throw new InvalidOperationException("Could not confirm " + email);
    }
}
