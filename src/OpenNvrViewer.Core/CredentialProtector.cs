using System.Security.Cryptography;
using System.Text;

namespace OpenNvrViewer.Core;

/// <summary>
/// Protects device passwords with Windows DPAPI (CurrentUser scope).
/// Secrets are bound to the Windows account and never leave the machine.
/// </summary>
public static class CredentialProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OpenNvrViewer.v1");

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(plain);
            var enc = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(enc);
        }
        catch
        {
            // DPAPI unavailable (very old/blocked environments): refuse to persist a plain secret.
            return "";
        }
    }

    public static string Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrEmpty(protectedBase64)) return "";
        try
        {
            var enc = Convert.FromBase64String(protectedBase64);
            var bytes = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return "";
        }
    }

    public static bool IsProtected(string? value) => !string.IsNullOrEmpty(value);
}
