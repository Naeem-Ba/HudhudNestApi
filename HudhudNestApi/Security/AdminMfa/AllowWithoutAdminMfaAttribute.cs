namespace HudhudNestApi.Security.AdminMfa;

/// <summary>Marks the endpoints an administrator needs in order to enrol or prove a code, so enforcement cannot lock them out.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowWithoutAdminMfaAttribute : Attribute
{
}
