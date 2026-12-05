namespace HudhudNestApi.Application.Common.Exceptions;

/// <summary>
/// The request looks automated or repeated enough that the caller must pass a human check before it is accepted
/// (HTTP 428). Normal visitors never meet it. <see cref="SiteKey"/> is the public key of the check widget.
/// </summary>
public sealed class ChallengeRequiredException : Exception
{
    public ChallengeRequiredException(string code, string? siteKey)
        : base("A verification step is required before this request can be accepted.")
    {
        Code = code;
        SiteKey = siteKey;
    }

    public string Code { get; }

    public string? SiteKey { get; }
}
