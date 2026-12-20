namespace Archer.PrivateGateway;

// Only private HTTPS origin, explicit routes and a separately pinned SPA
// client. Native mode retains its stricter no-Origin/no-query policy.
internal static class PocketBoundary
{
    internal static readonly string[] Assets = ["/", "/pocket.css", "/pocket.js",
        "/private-client.js", "/device-keys.js", "/auth0-spa-js.production.js",
        "/manifest.webmanifest", "/archer-icon.svg", "/pocket-config.json"];

    internal static bool Allows(PrivateSettings settings, string host, string method,
        string path, string? origin, bool hasQuery, int queryLength, bool reviewEnabled = false)
    {
        if (!settings.Pocket)
            return (host == settings.Host || host is "127.0.0.1" or "localhost") &&
                origin is null && !hasQuery;
        if (path == "/health/live" && method == "GET")
            return (host == settings.Host || host is "127.0.0.1" or "localhost") &&
                origin is null && !hasQuery;
        if (host != settings.Host || (origin is not null && origin != "https://" + settings.Host))
            return false;
        if (method == "GET" && Assets.Contains(path, StringComparer.Ordinal))
            return !hasQuery || (path == "/" && queryLength <= 4096);
        if (hasQuery || settings.EnrollmentOnly) return false;
        return (method == "GET" && path == DeviceProof.Overview) ||
            (method == "POST" && origin == "https://" + settings.Host &&
                (path is "/v1/challenge" or DeviceProof.Message or DeviceProof.Receipt or DeviceProof.Acknowledge || (reviewEnabled && path == DeviceProof.Review)));
    }
}


