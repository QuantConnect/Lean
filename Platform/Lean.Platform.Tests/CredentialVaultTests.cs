using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using QuantConnect.Lean.Platform.Api.Services;

namespace QuantConnect.Lean.Platform.Tests;

[TestFixture]
public sealed class CredentialVaultTests
{
    private static ICredentialVault CreateVault()
    {
        var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CredentialVault:KeyBase64"] = key })
            .Build();
        return new CredentialVault(config, new TestLogger());
    }

    private sealed class TestLogger : ILogger<CredentialVault>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null!;
        public bool IsEnabled(LogLevel logLevel) => false;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }

    [Test]
    public void Decrypt_ReturnsOriginalPlaintext()
    {
        var vault = CreateVault();
        var ciphertext = vault.Encrypt("super-secret-api-key", out var iv);
        var decrypted = vault.Decrypt(ciphertext, iv);
        Assert.That(decrypted, Is.EqualTo("super-secret-api-key"));
    }

    [Test]
    public void Decrypt_WithWrongIv_Throws()
    {
        var vault = CreateVault();
        var ciphertext = vault.Encrypt("value", out var iv);
        var wrongIv = new byte[12];
        Assert.That(() => vault.Decrypt(ciphertext, wrongIv), Throws.InstanceOf<System.Security.Cryptography.CryptographicException>());
    }

    [Test]
    public void Encrypt_ProducesDifferentOutputs()
    {
        var vault = CreateVault();
        var c1 = vault.Encrypt("value", out var _);
        var c2 = vault.Encrypt("value", out var _);
        Assert.That(c1, Is.Not.EqualTo(c2));
    }
}
