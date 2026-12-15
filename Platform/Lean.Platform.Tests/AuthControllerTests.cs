using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using QuantConnect.Lean.Platform.Api.Controllers;
using QuantConnect.Lean.Platform.Api.Models;
using QuantConnect.Lean.Platform.Api.Repositories;
using QuantConnect.Lean.Platform.Api.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace QuantConnect.Lean.Platform.Tests;

public sealed class FakeUserRepository : IUserRepository
{
    private readonly List<User> _users = new();
    public Task<User?> GetByEmailAsync(string email, CancellationToken ct = default)
        => Task.FromResult(_users.FirstOrDefault(u => u.Email == email));
    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_users.FirstOrDefault(u => u.Id == id));
    public Task AddAsync(User user, CancellationToken ct = default)
    {
        _users.Add(user);
        return Task.CompletedTask;
    }
    public Task UpdateAsync(User user, CancellationToken ct = default)
    {
        var idx = _users.FindIndex(u => u.Id == user.Id);
        if (idx >= 0) _users[idx] = user;
        return Task.CompletedTask;
    }
}

public sealed class FakeWorkspaceRepository : IWorkspaceRepository
{
    private readonly List<Workspace> _workspaces = new();
    public Task<Workspace?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_workspaces.FirstOrDefault(w => w.Id == id));
    public Task<Workspace?> GetBySlugAsync(string slug, CancellationToken ct = default)
        => Task.FromResult(_workspaces.FirstOrDefault(w => w.Slug == slug));
    public Task AddAsync(Workspace workspace, CancellationToken ct = default)
    {
        _workspaces.Add(workspace);
        return Task.CompletedTask;
    }
}

public sealed class FakeApiKeyRepository : IApiKeyRepository
{
    private readonly List<ApiKey> _keys = new();
    public Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_keys.FirstOrDefault(k => k.Id == id));
    public Task<List<ApiKey>> GetByUserAsync(Guid userId, CancellationToken ct = default)
        => Task.FromResult(_keys.Where(k => k.UserId == userId && !k.Revoked).ToList());
    public Task AddAsync(ApiKey apiKey, CancellationToken ct = default)
    {
        _keys.Add(apiKey);
        return Task.CompletedTask;
    }
    public Task UpdateAsync(ApiKey apiKey, CancellationToken ct = default)
    {
        var idx = _keys.FindIndex(k => k.Id == apiKey.Id);
        if (idx >= 0) _keys[idx] = apiKey;
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class AuthControllerTests
{
    private static IJwtTokenService CreateJwtService()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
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
    public async Task Register_CreatesUserAndReturnsToken()
    {
        var users = new FakeUserRepository();
        var workspaces = new FakeWorkspaceRepository();
        var controller = new AuthController(users, workspaces, new PasswordHasher(), CreateJwtService())
        {
            ControllerContext = new ControllerContext()
        };

        var result = await controller.Register(new AuthController.RegisterRequest
        {
            Email = "alice@example.com",
            Password = "Str0ngP@ssw0rd!"
        }, CancellationToken.None);

        Assert.That(result, Is.TypeOf<OkObjectResult>());
        var value = ((OkObjectResult)result).Value!;
        Assert.That(value.GetType().GetProperty("token")!.GetValue(value), Is.Not.Null);
        Assert.That(users.GetByEmailAsync("alice@example.com").Result, Is.Not.Null);
    }

    [Test]
    public async Task Register_RejectsDuplicateEmail()
    {
        var users = new FakeUserRepository();
        var workspaces = new FakeWorkspaceRepository();
        var controller = new AuthController(users, workspaces, new PasswordHasher(), CreateJwtService())
        {
            ControllerContext = new ControllerContext()
        };

        await controller.Register(new AuthController.RegisterRequest { Email = "alice@example.com", Password = "Str0ngP@ssw0rd!" }, CancellationToken.None);
        var result = await controller.Register(new AuthController.RegisterRequest { Email = "alice@example.com", Password = "Str0ngP@ssw0rd!" }, CancellationToken.None);
        Assert.That(result, Is.TypeOf<ConflictObjectResult>());
    }

    [Test]
    public async Task Login_ReturnsTokenForValidCredentials()
    {
        var users = new FakeUserRepository();
        var workspaces = new FakeWorkspaceRepository();
        var controller = new AuthController(users, workspaces, new PasswordHasher(), CreateJwtService())
        {
            ControllerContext = new ControllerContext()
        };
        await controller.Register(new AuthController.RegisterRequest { Email = "alice@example.com", Password = "Str0ngP@ssw0rd!" }, CancellationToken.None);

        var result = await controller.Login(new AuthController.LoginRequest { Email = "alice@example.com", Password = "Str0ngP@ssw0rd!" }, CancellationToken.None);
        Assert.That(result, Is.TypeOf<OkObjectResult>());
        Assert.That(((OkObjectResult)result).Value!.GetType().GetProperty("token")!.GetValue(((OkObjectResult)result).Value), Is.Not.Null);
    }

    [Test]
    public async Task Login_RejectsWrongPassword()
    {
        var users = new FakeUserRepository();
        var workspaces = new FakeWorkspaceRepository();
        var controller = new AuthController(users, workspaces, new PasswordHasher(), CreateJwtService())
        {
            ControllerContext = new ControllerContext()
        };
        await controller.Register(new AuthController.RegisterRequest { Email = "alice@example.com", Password = "Str0ngP@ssw0rd!" }, CancellationToken.None);

        var result = await controller.Login(new AuthController.LoginRequest { Email = "alice@example.com", Password = "WrongPassword!" }, CancellationToken.None);
        Assert.That(result, Is.TypeOf<UnauthorizedObjectResult>());
    }
}
