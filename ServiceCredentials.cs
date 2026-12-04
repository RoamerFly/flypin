using System;
using System.Security.Cryptography;
using System.Text;

internal static class ServiceCredentials
{
    internal static string Protect(string key, string account)
    {
        if (string.IsNullOrEmpty(key)) return "";
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key),
            Encoding.UTF8.GetBytes(account), DataProtectionScope.CurrentUser));
    }

    internal static string Read(string protectedKey, string account)
    {
        if (string.IsNullOrEmpty(protectedKey)) return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedKey),
                Encoding.UTF8.GetBytes(account), DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException) { return ""; }
        catch (FormatException) { return ""; }
    }
}
