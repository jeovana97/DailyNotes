using System.Security.Cryptography;
using System.Text;
using DailyNotes.Application.Abstractions;

namespace DailyNotes.Infrastructure.Security;

/// <summary>
/// Proteção local via Windows DPAPI (escopo <c>CurrentUser</c>) 100% interoperável
/// com <c>protect_saved_password</c> / <c>unprotect_saved_password</c> do Python.
/// </summary>
public sealed class WindowsDpapiProtector : ICredentialProtector
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("DailyNotes::LoginCredentials::v1");

    public string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(protectedBytes);
    }

    public string? Unprotect(string protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            if (protectedValue.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                var cipher = Convert.FromBase64String(protectedValue["dpapi:".Length..]);
                var plainBytes = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }

            if (protectedValue.StartsWith("b64:", StringComparison.Ordinal))
            {
                var raw = Convert.FromBase64String(protectedValue["b64:".Length..]);
                return Encoding.UTF8.GetString(raw);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }
}
