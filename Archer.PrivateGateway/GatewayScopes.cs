using System.Security.Claims;

namespace Archer.PrivateGateway;

/// <summary>
/// A validated owner JWT is necessary but not sufficient: requesting an
/// overview requires read scope, while message submissions and receipt lookup
/// require write scope. Neither scope authorizes admin routes.
/// </summary>
internal static class GatewayScopes
{
    // Clearing a seen alert is a narrow owner operation; it requires both
    // conversation permissions and never grants review/merge/release access.
    internal static bool CanAcknowledge(ClaimsPrincipal? user) =>
        Allows(user, "conversation:read") && Allows(user, "conversation:write");

    internal static bool CanAcceptReview(ClaimsPrincipal? user, bool enabled) => enabled &&
        Allows(user, "conversation:read") && Allows(user, "conversation:write") && Allows(user, "review:accept");

    internal static bool Allows(ClaimsPrincipal? user, string required)
    {
        if (user?.Identity?.IsAuthenticated != true ||
            required is not ("conversation:read" or "conversation:write" or "review:accept"))
            return false;
        return user.Claims
            .Where(c => c.Type is "scope" or "scp")
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(required, StringComparer.Ordinal);
    }
}


