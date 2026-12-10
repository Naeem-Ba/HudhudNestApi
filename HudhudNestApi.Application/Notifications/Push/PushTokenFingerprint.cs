using System.Security.Cryptography;
using System.Text;

namespace HudhudNestApi.Application.Notifications.Push;

/// <summary>
/// A short, irreversible label for a push token, so logs can tell devices apart without ever holding the token.
/// </summary>
public static class PushTokenFingerprint
{
    public static string Of(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..10];
}
