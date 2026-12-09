using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Infrastructure.Auth;
using HudhudNestApi.Infrastructure.Notifications.Push;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// Reports what the notice channels are configured to do, as yes/no and a provider name. It reads the same rules the senders use
/// (<see cref="PushOptions.IsConfigured"/>, the e-mail provider resolver, <c>Frontend:BaseUrl</c>) so the answer can't drift from
/// what is really used. It never returns a key, a service-account text or a URL.
/// </summary>
public sealed class LeadChannelProbe : ILeadChannelProbe
{
    private readonly IOptions<PushOptions> _push;
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;

    public LeadChannelProbe(IOptions<PushOptions> push, IConfiguration configuration, IHostEnvironment environment)
    {
        _push = push;
        _configuration = configuration;
        _environment = environment;
    }

    public LeadChannelConfig Describe()
    {
        var provider = AuthInfrastructureRegistration.ResolveEmailProvider(_configuration, _environment);
        var baseUrl = _configuration["Frontend:BaseUrl"]?.Trim();
        var https = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
        return new LeadChannelConfig(_push.Value.IsConfigured, provider, provider is "Smtp" or "Resend", https);
    }
}
