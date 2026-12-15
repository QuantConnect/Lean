namespace QuantConnect.Lean.Platform.Api.Controllers;

using Microsoft.AspNetCore.Mvc;
using QuantConnect.Lean.Platform.Api.Models;
using QuantConnect.Lean.Platform.Api.Repositories;
using QuantConnect.Lean.Platform.Api.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly IUserRepository _users;
    private readonly IWorkspaceRepository _workspaces;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtTokenService _jwt;

    public AuthController(IUserRepository users, IWorkspaceRepository workspaces, IPasswordHasher passwordHasher, IJwtTokenService jwt)
    {
        _users = users;
        _workspaces = workspaces;
        _passwordHasher = passwordHasher;
        _jwt = jwt;
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            return BadRequest(new { error = "email and password are required" });
        if (request.Password.Length < 8)
            return BadRequest(new { error = "password must be at least 8 characters" });

        var existing = await _users.GetByEmailAsync(request.Email, ct);
        if (existing is not null)
            return Conflict(new { error = "email already registered" });

        var user = new User
        {
            Email = request.Email.Trim().ToLowerInvariant(),
            PasswordHash = _passwordHasher.Hash(request.Password),
            Role = UserRole.User
        };
        await _users.AddAsync(user, ct);

        var workspace = new Workspace
        {
            OwnerId = user.Id,
            Name = $"{user.Email}'s workspace",
            Slug = $"user-{user.Id.ToString("N")[..8]}"
        };
        await _workspaces.AddAsync(workspace, ct);

        var token = _jwt.CreateAccessToken(user, workspace);
        return Ok(new { token, user = new { user.Id, user.Email, user.Role }, workspace = new { workspace.Id, workspace.Slug } });
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var user = await _users.GetByEmailAsync(request.Email, ct);
        if (user is null || !user.IsActive || !_passwordHasher.Verify(request.Password, user.PasswordHash))
            return Unauthorized(new { error = "invalid email or password" });

        user.LastLoginAt = DateTimeOffset.UtcNow;
        await _users.UpdateAsync(user, ct);

        var workspace = await _workspaces.GetBySlugAsync($"user-{user.Id.ToString("N")[..8]}", ct)
            ?? await _workspaces.GetByIdAsync(user.Id, ct)
            ?? throw new InvalidOperationException("workspace not found");

        var token = _jwt.CreateAccessToken(user, workspace);
        return Ok(new { token, user = new { user.Id, user.Email, user.Role } });
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                     ?? User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        if (string.IsNullOrEmpty(userId) || !Guid.TryParse(userId, out var id))
            return Unauthorized(new { error = "not authenticated" });

        var user = await _users.GetByIdAsync(id, ct);
        if (user is null)
            return NotFound(new { error = "user not found" });

        return Ok(new { user.Id, user.Email, user.Role, user.IsActive });
    }

    public sealed class RegisterRequest { public string Email { get; set; } = string.Empty; public string Password { get; set; } = string.Empty; }
    public sealed class LoginRequest { public string Email { get; set; } = string.Empty; public string Password { get; set; } = string.Empty; }
}
