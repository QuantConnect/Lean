namespace QuantConnect.Lean.Platform.Api.Services;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuantConnect.Lean.Platform.Api.Models;

public interface IJwtTokenService
{
    string CreateAccessToken(User user, Workspace workspace);
    ClaimsPrincipal? Validate(string token);
}

public sealed class JwtTokenService : IJwtTokenService
{
    private readonly byte[] _signingKey;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly TimeSpan _lifetime = TimeSpan.FromMinutes(15);

    public JwtTokenService(IConfiguration configuration)
    {
        var jwtSection = configuration.GetSection("Jwt");
        var base64Key = jwtSection["SigningKey"] ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        _signingKey = Convert.FromBase64String(base64Key);
        if (_signingKey.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must decode to at least 32 bytes (256 bits).");
        _issuer = jwtSection["Issuer"] ?? "lean-platform";
        _audience = jwtSection["Audience"] ?? "lean-platform";
    }

    public string CreateAccessToken(User user, Workspace workspace)
    {
        var now = DateTimeOffset.UtcNow;
        var header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payload = new
        {
            sub = user.Id.ToString(),
            email = user.Email,
            role = user.Role.ToString(),
            workspace_id = workspace.Id.ToString(),
            workspace_slug = workspace.Slug,
            iss = _issuer,
            aud = _audience,
            iat = now.ToUnixTimeSeconds(),
            exp = now.Add(_lifetime).ToUnixTimeSeconds(),
            nbf = now.ToUnixTimeSeconds(),
            jti = Guid.NewGuid().ToString()
        };
        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var payloadPart = Base64UrlEncode(payloadBytes);
        var signingInput = Encoding.UTF8.GetBytes($"{header}.{payloadPart}");
        using var hmac = new HMACSHA256(_signingKey);
        var signature = Base64UrlEncode(hmac.ComputeHash(signingInput));
        return $"{header}.{payloadPart}.{signature}";
    }

    public ClaimsPrincipal? Validate(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3)
                return null;

            var signingInput = Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}");
            var signature = Base64UrlDecode(parts[2]);
            using var hmac = new HMACSHA256(_signingKey);
            var expected = hmac.ComputeHash(signingInput);
            if (!CryptographicOperations.FixedTimeEquals(signature, expected))
                return null;

            var payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (root.TryGetProperty("exp", out var exp) && exp.GetInt64() <= now)
                return null;
            if (root.TryGetProperty("nbf", out var nbf) && nbf.GetInt64() > now)
                return null;
            if (root.TryGetProperty("iss", out var iss) && iss.GetString() != _issuer)
                return null;
            if (root.TryGetProperty("aud", out var aud) && aud.GetString() != _audience)
                return null;

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, root.GetProperty("sub").GetString()!),
                new(ClaimTypes.Email, root.GetProperty("email").GetString()!),
                new(ClaimTypes.Role, root.GetProperty("role").GetString()!),
                new("workspace_id", root.GetProperty("workspace_id").GetString()!),
                new("workspace_slug", root.GetProperty("workspace_slug").GetString()!),
                new(JwtRegisteredClaimNames.Jti, root.GetProperty("jti").GetString()!)
            };
            var identity = new ClaimsIdentity(claims, "Jwt");
            return new ClaimsPrincipal(identity);
        }
        catch
        {
            return null;
        }
    }

    private static string Base64UrlEncode(byte[] input)
        => Convert.ToBase64String(input).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }
}
