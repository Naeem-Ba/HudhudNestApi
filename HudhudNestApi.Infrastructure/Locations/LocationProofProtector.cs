using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using HudhudNestApi.Application.Locations;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// Signs what a map provider said so it can travel through the browser and come back trusted. A client can
/// carry a proof but cannot forge or edit one, so "this street exists on the map" is never taken on the client's word.
/// </summary>
public sealed class LocationProofProtector
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ITimeLimitedDataProtector _protector;

    public LocationProofProtector(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("HudhudNest.LocationProof.v1").ToTimeLimitedDataProtector();
    }

    public string Protect(ProviderEvidence evidence) =>
        _protector.Protect(JsonSerializer.Serialize(evidence, Json), Lifetime);

    public ProviderEvidence? TryUnprotect(string? proof)
    {
        if (string.IsNullOrWhiteSpace(proof) || proof.Length > 4000) return null;
        try
        {
            return JsonSerializer.Deserialize<ProviderEvidence>(_protector.Unprotect(proof), Json);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException)
        {
            return null;
        }
    }
}
