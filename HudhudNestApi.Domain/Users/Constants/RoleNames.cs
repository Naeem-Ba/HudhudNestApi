namespace HudhudNestApi.Domain.Users.Constants;

public static class RoleNames
{
    public const string User = "User";
    public const string Agent = "Agent";
    public const string Admin = "Admin";

    /// <summary>
    /// Owns a real-estate office. The only member who may add or remove other members,
    /// edit the agency profile, or transfer ownership.
    ///
    /// The role says WHAT a user may do; UserAccount.AgencyId says WHICH agency they do
    /// it for. Holding this role without an AgencyId grants nothing — every agency
    /// handler resolves the caller's AgencyId and compares it to the target.
    /// </summary>
    public const string AgencyOwner = "AgencyOwner";

    /// <summary>
    /// Works under an agency. Manages their own listings exactly as any other user and
    /// is shown on the agency's public page. Deliberately NOT able to act on a colleague's
    /// listings: a Property still belongs to its OwnerId, and shared write access across
    /// members would need real per-listing permissions rather than a role name.
    /// </summary>
    public const string AgencyAgent = "AgencyAgent";

    /// <summary>
    /// Administers exactly one governorate, named by an active AdministrativeAssignment row. The role alone grants
    /// nothing. It is given and taken only by the assignment lifecycle, never by the general role endpoints.
    /// </summary>
    public const string ProvinceAdmin = "ProvinceAdmin";

    /// <summary>Roles the general role endpoints may give or take.</summary>
    public static readonly string[] Assignable =
    [
        User,
        Agent,
        Admin,
        AgencyOwner,
        AgencyAgent
    ];

    /// <summary>Every role that can exist, for filters and lookups.</summary>
    public static readonly string[] All = [.. Assignable, ProvinceAdmin];
}
