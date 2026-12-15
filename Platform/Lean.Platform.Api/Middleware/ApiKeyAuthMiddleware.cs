namespace QuantConnect.Lean.Platform.Api.Middleware;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using QuantConnect.Lean.Platform.Api.Repositories;
using QuantConnect.Lean.Platform.Api.Services;

public sealed class ApiKeyAuthMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ICredentialVault _vault;
    private readonly IApiKeyRepository _apiKeys;
    private readonly ILogger<ApiKeyAuthMiddleware> _logger;

    public ApiKeyAuthMiddleware(RequestDelegate next, ICredentialVault vault, IApiKeyRepository apiKeys, ILogger<ApiKeyAuthMiddleware> logger)
    {
        _next = next;
        _vault = vault;
        _apiKeys = apiKeys;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("X-Api-Key", out var provided) || string.IsNullOrEmpty(provided))
        {
            await _next(context);
            return;
        }

        var allKeys = await _apiKeys.GetByUserAsync(Guid.Empty, CancellationToken.None);
        foreach (var key in allKeys.Where(k => !k.Revoked && k.ExpiresAt == null || k.ExpiresAt > DateTimeOffset.UtcNow))
        {
            try
            {
                var decrypted = _vault.Decrypt(key.EncryptedValue, key.Iv);
                if (decrypted == provided)
                {
                    context.Items["AuthenticatedApiKeyId"] = key.Id;
                    key.LastUsedAt = DateTimeOffset.UtcNow;
                    await _apiKeys.UpdateAsync(key, CancellationToken.None);
                    break;
                }
            }
            catch
            {
                // ignore malformed entries
            }
        }

        await _next(context);
    }
}
