namespace QuantConnect.Lean.Platform.Api.Policy;

using Microsoft.AspNetCore.Authorization;

public static class AuthorizationPolicies
{
    public const string ApiKeyAccess = "ApiKeyAccess";
    public const string RequireAdmin = "RequireAdmin";
    public const string RequireTradingEnabled = "RequireTradingEnabled";
    public const string RequireLiveTradingAuthorization = "RequireLiveTradingAuthorization";

    public static void Register(AuthorizationOptions options)
    {
        options.AddPolicy(ApiKeyAccess, policy =>
            policy.RequireAuthenticatedUser());

        options.AddPolicy(RequireAdmin, policy =>
            policy.RequireAuthenticatedUser().RequireRole("Admin"));

        options.AddPolicy(RequireTradingEnabled, policy =>
            policy.RequireClaim("trading_enabled", "true"));

        options.AddPolicy(RequireLiveTradingAuthorization, policy =>
            policy.RequireAuthenticatedUser()
                .RequireRole("Admin", "User")
                .RequireClaim("live_trading_authorized", "true"));
    }
}
