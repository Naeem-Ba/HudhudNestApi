using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HudhudNestApi.Integration.Tests.TestInfrastructure;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>QA phase 25 (P4-D11): an address nobody confirmed cannot sign in, and only the password holder learns why.</summary>
public sealed class UnconfirmedEmailLoginApiTests : IClassFixture<PhoneAuthWebApplicationFactory>
{
    private const string Password = "SecurePass9!";

    private readonly PhoneAuthWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public UnconfirmedEmailLoginApiTests(PhoneAuthWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<string> RegisterAsync()
    {
        var email = $"unconfirmed-{Guid.NewGuid():N}@example.com";
        var registration = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            firstName = "Mail",
            lastName = "Owner",
            email,
            password = Password,
            privacyPolicyAccepted = true,
            privacyPolicyVersion = "2026-10-01",
            termsAccepted = true,
            termsVersion = "2026-10-01",
            consentSource = "Web"
        });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        return email;
    }

    [Fact(DisplayName = "An unconfirmed address is refused with EMAIL_NOT_CONFIRMED only after the right password, and signs in once confirmed")]
    [Trait("Category", "Security")]
    public async Task UnconfirmedEmail_IsRefusedAfterTheRightPassword_AndWorksOnceConfirmed()
    {
        var email = await RegisterAsync();

        var refused = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("EMAIL_NOT_CONFIRMED", body.GetProperty("errorCode").GetString());
        Assert.Null(body.GetProperty("accessToken").GetString());

        // A stranger guessing the address learns nothing: the wrong password is the ordinary 401.
        var wrong = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = "Wrong-pass1!" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        await _factory.ConfirmEmailAsync(email);

        var ok = await _client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }
}
