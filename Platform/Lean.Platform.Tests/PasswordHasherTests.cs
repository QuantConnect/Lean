using NUnit.Framework;
using QuantConnect.Lean.Platform.Api.Services;

namespace QuantConnect.Lean.Platform.Tests;

[TestFixture]
public sealed class PasswordHasherTests
{
    [Test]
    public void Verify_ReturnsTrueForCorrectPassword()
    {
        var hasher = new PasswordHasher();
        var hash = hasher.Hash("Str0ngP@ssw0rd!");
        Assert.That(hasher.Verify("Str0ngP@ssw0rd!", hash), Is.True);
    }

    [Test]
    public void Verify_ReturnsFalseForWrongPassword()
    {
        var hasher = new PasswordHasher();
        var hash = hasher.Hash("Str0ngP@ssw0rd!");
        Assert.That(hasher.Verify("WrongP@ssw0rd!", hash), Is.False);
    }

    [Test]
    public void Verify_ReturnsFalseForMalformedHash()
    {
        var hasher = new PasswordHasher();
        Assert.That(hasher.Verify("password", "not-a-hash"), Is.False);
    }

    [Test]
    public void Hash_ProducesDifferentOutputsForSamePassword()
    {
        var hasher = new PasswordHasher();
        var h1 = hasher.Hash("password");
        var h2 = hasher.Hash("password");
        Assert.That(h1, Is.Not.EqualTo(h2));
    }
}
