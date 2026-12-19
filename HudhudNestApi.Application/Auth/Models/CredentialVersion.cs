using System.Security.Cryptography;
using System.Text;

namespace HudhudNestApi.Application.Auth.Models;

/// <summary>
/// An opaque fingerprint of the credential a sign-in proved: the stored password hash of the account row that was
/// checked (an account without a password has its own fixed value). It moves exactly when the credential does (password
/// change, reset, deletion), and NOT for the other security-stamp rotations (a sign-out of another device, an e-mail
/// change...), which say nothing about the credential this sign-in used. Only the fingerprint travels (a SHA-256 of the
/// hash with a fixed label): the hash itself is never copied into a request object that could be logged.
/// </summary>
public static class CredentialVersion
{
    public static string Of(string? passwordHash)
    {
        var text = string.IsNullOrEmpty(passwordHash) ? "none" : "hash:" + passwordHash;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("hudhudnest.credential-version.v1:" + text)));
    }
}
