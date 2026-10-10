using System.Security.Cryptography;
using System.Text;

namespace DbMaster.Core.Storage;

/// <summary>
/// Encrypts saved passwords. On Windows it uses DPAPI (CurrentUser scope), so a copied portable folder cannot be
/// decrypted by another Windows account. Elsewhere (development, tests) it uses AES-GCM with a key file in the data folder.
/// </summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DbMaster.v1.secret");

    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        var data = Encoding.UTF8.GetBytes(plain);
        if (OperatingSystem.IsWindows())
            return "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser));

        var key = LocalKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, data, cipher, tag);
        return "aes:" + Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            if (stored.StartsWith("dpapi:") && OperatingSystem.IsWindows())
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            if (stored.StartsWith("aes:"))
            {
                var all = Convert.FromBase64String(stored[4..]);
                var nonce = all[..12];
                var tag = all[12..28];
                var cipher = all[28..];
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(LocalKey(), 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
        }
        catch
        {
            // Wrong user / moved machine: behave as if no password was saved.
        }
        return null;
    }

    private static byte[] LocalKey()
    {
        var path = AppPaths.File(".secret.key");
        if (File.Exists(path)) return Convert.FromBase64String(File.ReadAllText(path));
        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(path, Convert.ToBase64String(key));
        return key;
    }
}
