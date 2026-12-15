using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace QuantConnect.Lean.Platform.Api.Services;

public interface ICredentialVault
{
    byte[] Encrypt(string plaintext, out byte[] iv);
    string Decrypt(byte[] ciphertext, byte[] iv);
}

public sealed class CredentialVault : ICredentialVault
{
    private readonly byte[] _key;
    private readonly ILogger<CredentialVault> _logger;

    public CredentialVault(IConfiguration configuration, ILogger<CredentialVault> logger)
    {
        var base64Key = configuration["CredentialVault:KeyBase64"];
        if (string.IsNullOrEmpty(base64Key))
        {
            _key = RandomNumberGenerator.GetBytes(32);
            _logger = logger;
            logger.LogWarning("CredentialVault:KeyBase64 is not configured; a random development key was generated. Encrypted credentials will not survive restart and this must not be used in production.");
        }
        else
        {
            _logger = logger;
            _key = Convert.FromBase64String(base64Key);
            if (_key.Length != 32)
                throw new InvalidOperationException("CredentialVault:KeyBase64 must decode to 32 bytes (AES-256).");
        }
    }

    public byte[] Encrypt(string plaintext, out byte[] iv)
    {
        var plaintextBytes = System.Text.Encoding.UTF8.GetBytes(plaintext);
        iv = RandomNumberGenerator.GetBytes(12);
#pragma warning disable SYSLIB0053
        using var aes = new AesGcm(_key);
#pragma warning restore SYSLIB0053
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[16];
        aes.Encrypt(iv, plaintextBytes, ciphertext, tag);
        var result = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, result, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, result, ciphertext.Length, tag.Length);
        return result;
    }

    public string Decrypt(byte[] ciphertext, byte[] iv)
    {
        if (ciphertext.Length < 16)
            throw new CryptographicException("Ciphertext too short to contain authentication tag.");
        var tag = new byte[16];
        var payload = new byte[ciphertext.Length - 16];
        Buffer.BlockCopy(ciphertext, 0, payload, 0, payload.Length);
        Buffer.BlockCopy(ciphertext, payload.Length, tag, 0, 16);
#pragma warning disable SYSLIB0053
        using var aes = new AesGcm(_key);
#pragma warning restore SYSLIB0053
        var plaintext = new byte[payload.Length];
        aes.Decrypt(iv, payload, tag, plaintext);
        return System.Text.Encoding.UTF8.GetString(plaintext);
    }
}
