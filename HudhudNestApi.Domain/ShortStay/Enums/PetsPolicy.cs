namespace HudhudNestApi.Domain.ShortStay.Enums;

/// <summary>
/// The host's house rule about pets. A house rule, not an amenity: "Conditional" means allowed under the
/// conditions written in the listing's additional rules.
/// </summary>
public enum PetsPolicy
{
    NotAllowed = 0,
    Allowed = 1,
    Conditional = 2,
}
