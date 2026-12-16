using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hogsmeade.Server.Modules.Auth;

public static class PasswordCredentialHasher
{
    public const string AlgorithmName = "pbkdf2-sha256";
    public const int Iterations = 210_000;
    public const int SaltSizeBytes = 16;
    public const int HashSizeBytes = 32;
    public const int MaxPasswordLength = 256;

    private const int MinIterations = 10_000;
    private const int MaxIterations = 1_000_000;
    private const int MinSaltSizeBytes = 8;
    private const int MaxSaltSizeBytes = 64;
    private const int MinHashSizeBytes = 16;
    private const int MaxHashSizeBytes = 64;

    public static string HashPassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
        {
            throw new ArgumentException($"Password must be between 1 and {MaxPasswordLength} characters.", nameof(password));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashSizeBytes);

        return string.Join(
            '$',
            AlgorithmName,
            Iterations.ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public static bool VerifyPassword(string? password, string? storedHash)
    {
        if (string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        try
        {
            var parts = storedHash.Split('$');
            if (parts.Length != 4 || !string.Equals(parts[0], AlgorithmName, StringComparison.Ordinal))
            {
                return false;
            }

            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
                || iterations < MinIterations
                || iterations > MaxIterations)
            {
                return false;
            }

            // Standard base64 encodes 64 bytes into at most 88 characters; reject oversized segments early.
            if (parts[2].Length is < 12 or > 88 || parts[3].Length is < 24 or > 88)
            {
                return false;
            }

            var salt = Convert.FromBase64String(parts[2]);
            var expectedHash = Convert.FromBase64String(parts[3]);
            if (salt.Length < MinSaltSizeBytes
                || salt.Length > MaxSaltSizeBytes
                || expectedHash.Length < MinHashSizeBytes
                || expectedHash.Length > MaxHashSizeBytes)
            {
                return false;
            }

            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            return false;
        }
    }
}
