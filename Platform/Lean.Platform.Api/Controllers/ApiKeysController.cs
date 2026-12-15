namespace QuantConnect.Lean.Platform.Api.Controllers;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuantConnect.Lean.Platform.Api.Models;
using QuantConnect.Lean.Platform.Api.Repositories;
using QuantConnect.Lean.Platform.Api.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

[ApiController]
[Route("api/apikeys")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public sealed class ApiKeysController : ControllerBase
{
    private readonly IUserRepository _users;
    private readonly IApiKeyRepository _apiKeys;
    private readonly ICredentialVault _vault;

    public ApiKeysController(IUserRepository users, IApiKeyRepository apiKeys, ICredentialVault vault)
    {
        _users = users;
        _apiKeys = apiKeys;
        _vault = vault;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var userId = CurrentUserId();
        var keys = await _apiKeys.GetByUserAsync(userId, ct);
        return Ok(keys.Select(k => new { k.Id, k.Name, k.CreatedAt, k.ExpiresAt, k.LastUsedAt, k.Revoked }));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRequest request, CancellationToken ct)
    {
        var userId = CurrentUserId();
        var ciphertext = _vault.Encrypt(request.Value, out var iv);
        var key = new ApiKey
        {
            UserId = userId,
            Name = request.Name,
            EncryptedValue = ciphertext,
            Iv = iv,
            ExpiresAt = request.ExpiresAt
        };
        await _apiKeys.AddAsync(key, ct);
        return CreatedAtAction(nameof(Get), new { id = key.Id }, new { key.Id, key.Name });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var key = await _apiKeys.GetByIdAsync(id, ct);
        if (key is null) return NotFound(new { error = "api key not found" });
        return Ok(new { key.Id, key.Name, key.CreatedAt, key.ExpiresAt, key.LastUsedAt, key.Revoked });
    }

    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId();
        var key = await _apiKeys.GetByIdAsync(id, ct);
        if (key is null) return NotFound(new { error = "api key not found" });
        if (key.UserId != userId) return Forbid();
        key.Revoked = true;
        await _apiKeys.UpdateAsync(key, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/use")]
    public async Task<IActionResult> RecordUse(Guid id, CancellationToken ct)
    {
        var key = await _apiKeys.GetByIdAsync(id, ct);
        if (key is null) return NotFound(new { error = "api key not found" });
        key.LastUsedAt = DateTimeOffset.UtcNow;
        await _apiKeys.UpdateAsync(key, ct);
        return NoContent();
    }

    private Guid CurrentUserId()
    {
        var sub = User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                  ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(sub) || !Guid.TryParse(sub, out var id))
            throw new UnauthorizedAccessException("not authenticated");
        return id;
    }

    public sealed class CreateRequest { public string Name { get; set; } = string.Empty; public string Value { get; set; } = string.Empty; public DateTimeOffset? ExpiresAt { get; set; } }
}
