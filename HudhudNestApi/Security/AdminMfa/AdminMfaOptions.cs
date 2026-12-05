namespace HudhudNestApi.Security.AdminMfa;

public enum AdminMfaMode
{
    /// <summary>Nothing enforced. The default, so deploying this code changes no behaviour.</summary>
    Off = 0,

    /// <summary>Administrative calls without a verified code are logged, not blocked. Use it to see who is not enrolled yet.</summary>
    Observe = 1,

    /// <summary>Administrative calls without a verified code get 403 ADMIN_MFA_REQUIRED.</summary>
    Enforce = 2
}

public sealed class AdminMfaOptions
{
    public const string SectionName = "Security:AdminMfa";

    public AdminMfaMode Mode { get; set; } = AdminMfaMode.Off;
}
