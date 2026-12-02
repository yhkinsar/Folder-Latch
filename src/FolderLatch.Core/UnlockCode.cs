using System.Security.Cryptography;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// PBKDF2-HMAC-SHA256 hash of the unlock code. Only the hash, salt and iteration count are ever stored.
/// </summary>
public sealed class UnlockCode
{
    public const int DefaultIterations = 600_000;
    public const int MinimumLength = 4;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    private UnlockCode(byte[] salt, byte[] hash, int iterations)
    {
        Salt = salt;
        Hash = hash;
        Iterations = iterations;
    }

    public byte[] Salt { get; }

    public byte[] Hash { get; }

    public int Iterations { get; }

    /// <summary>Hashes a new code with a fresh random salt.</summary>
    /// <exception cref="ArgumentException">The code is shorter than <see cref="MinimumLength"/>.</exception>
    public static UnlockCode Create(string code, int iterations = DefaultIterations)
    {
        if (!IsValidNewCode(code))
        {
            throw new ArgumentException($"The unlock code must be at least {MinimumLength} characters.", nameof(code));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        return new UnlockCode(salt, Derive(code, salt, iterations), iterations);
    }

    /// <summary>Restores a stored hash (base64 salt and hash).</summary>
    /// <exception cref="FormatException">The stored values are not valid.</exception>
    public static UnlockCode FromStored(string saltBase64, string hashBase64, int iterations)
    {
        if (iterations < 1)
        {
            throw new FormatException("Stored iteration count is invalid.");
        }

        var salt = Convert.FromBase64String(saltBase64);
        var hash = Convert.FromBase64String(hashBase64);
        if (salt.Length == 0 || hash.Length != HashSize)
        {
            throw new FormatException("Stored unlock code hash is invalid.");
        }

        return new UnlockCode(salt, hash, iterations);
    }

    public static bool IsValidNewCode(string? code) => code is not null && code.Length >= MinimumLength;

    /// <summary>Constant-time comparison of the candidate code against the stored hash.</summary>
    public bool Verify(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Derive(code, Salt, Iterations), Hash);
    }

    private static byte[] Derive(string code, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(code), salt, iterations, HashAlgorithmName.SHA256, HashSize);
}
