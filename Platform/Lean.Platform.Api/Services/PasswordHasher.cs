namespace QuantConnect.Lean.Platform.Api.Services;

using System.Security.Cryptography;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public sealed class PasswordHasher : IPasswordHasher
{
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private const int Iterations = 200_000;

    public string Hash(string password)
    {
        using var rng = RandomNumberGenerator.Create();
        var salt = new byte[SaltSize];
        rng.GetBytes(salt);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        var hashBytes = new byte[1 + SaltSize + KeySize];
        hashBytes[0] = 0x01;
        Buffer.BlockCopy(salt, 0, hashBytes, 1, SaltSize);
        Buffer.BlockCopy(key, 0, hashBytes, 1 + SaltSize, KeySize);
        return Convert.ToBase64String(hashBytes);
    }

    public bool Verify(string password, string hash)
    {
        try
        {
            var hashBytes = Convert.FromBase64String(hash);
            if (hashBytes.Length != 1 + SaltSize + KeySize || hashBytes[0] != 0x01)
                return false;
            var salt = new byte[SaltSize];
            Buffer.BlockCopy(hashBytes, 1, salt, 0, SaltSize);
            var key = new byte[KeySize];
            Buffer.BlockCopy(hashBytes, 1 + SaltSize, key, 0, KeySize);
            var expected = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
            return CryptographicOperations.FixedTimeEquals(key, expected);
        }
        catch
        {
            return false;
        }
    }
}
