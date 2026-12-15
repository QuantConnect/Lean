using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using QuantConnect.Lean.Platform.Api.Models;
using QuantConnect.Lean.Platform.Api.Services;
using System.Security.Claims;

namespace QuantConnect.Lean.Platform.Tests;

[TestFixture]
public sealed class JwtTokenServiceTests
{
    private static IJwtTokenService CreateService()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                ["Jwt:Issuer"] = "lean-platform",
                ["Jwt:Audience"] = "lean-platform"
            })
            .Build();
        return new JwtTokenService(config);
    }

    [Test]
    public void CreateAccessToken_IncludesUserClaims()
    {
        var service = CreateService();
        var user = new User { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Email = "alice@example.com", Role = UserRole.User };
        var workspace = new QuantConnect.Lean.Platform.Api.Models.Workspace { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), Slug = "ws-1" };
        var token = service.CreateAccessToken(user, workspace);
        Assert.That(token, Is.Not.Empty);

        var principal = service.Validate(token);
        Assert.That(principal, Is.Not.Null);
        Assert.That(principal!.FindFirst(ClaimTypes.NameIdentifier)?.Value, Is.EqualTo(user.Id.ToString()));
        Assert.That(principal.FindFirst(ClaimTypes.Email)?.Value, Is.EqualTo(user.Email));
        Assert.That(principal.FindFirst(ClaimTypes.Role)?.Value, Is.EqualTo(UserRole.User.ToString()));
    }

    [Test]
    public void Validate_ReturnsNullForTamperedToken()
    {
        var service = CreateService();
        var principal = service.Validate("not.a.valid.token");
        Assert.That(principal, Is.Null);
    }
}
