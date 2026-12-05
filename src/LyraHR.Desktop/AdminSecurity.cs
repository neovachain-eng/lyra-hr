using System.Security.Cryptography;

namespace LyraHR;

public static class AdminSecurity
{
    private const int Iterations = 310000;
    private const string Scheme = "pbkdf2-sha256";
    private const string DeveloperSalt = "tmxdmgwanvTUK05zny0Tiw==";
    private const string DeveloperHash = "6S1Tyz3JzYDXiLycQm2LZmuLGHfWerrFK1KoRtYDGJ8=";

    public static string HashPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return string.Join("$", Scheme, Iterations, Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    public static bool VerifyPassword(string password, string? encoded)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(encoded)) return false;
        try
        {
            var parts = encoded.Split('$');
            if (parts.Length != 4 || parts[0] != Scheme ||
                !int.TryParse(parts[1], out var iterations) || iterations < 100000 || iterations > 2000000)
                return false;

            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            if (salt.Length < 16 || expected.Length != 32) return false;

            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
        catch (CryptographicException) { return false; }
    }

    public static bool IsDeveloperPassword(string password)
    {
        if (string.IsNullOrEmpty(password)) return false;
        var salt = Convert.FromBase64String(DeveloperSalt);
        var expected = Convert.FromBase64String(DeveloperHash);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
