using System.Security.Cryptography;
using System.Text;

namespace LaserIA.Core.Settings;

public static class SecretStore
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LaserIA.SecretStore.v1");

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText))
            return string.Empty;

        var trimmed = plainText.Trim();
        if (OperatingSystem.IsWindows())
        {
            var data = Encoding.UTF8.GetBytes(trimmed);
            var protectedBytes = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }

        return "b64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(trimmed));
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return string.Empty;

        try
        {
            if (stored.StartsWith(Prefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows()) return string.Empty;
                var bytes = Convert.FromBase64String(stored[Prefix.Length..]);
                var plain = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }

            if (stored.StartsWith("b64:", StringComparison.Ordinal))
            {
                var bytes = Convert.FromBase64String(stored[4..]);
                return Encoding.UTF8.GetString(bytes);
            }

            return stored;
        }
        catch
        {
            return string.Empty;
        }
    }
}
