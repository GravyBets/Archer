using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Archer.MissionControl.Services;

public static class ProjectGitHubCredentials
{
    // The self-development profile is deliberately pinned to Archer's own
    // repository identity, not a model-supplied destination or global PAT.
    private const string SelfRepository = "GravyBets/Archer";
    private static bool IsSelf(string repo) => string.Equals(repo, SelfRepository, StringComparison.OrdinalIgnoreCase);
    private const long SelfRepositoryId = 1459480776L;
    private const string SelfKeyFile = "/etc/archer-app/self-github-app.pem";
    private static readonly object AppGate = new();
    private static GitHubAppInstallationTokens.Profile? activeProfile;
    private static GitHubAppInstallationTokens? activeApp;
    private static readonly HttpClient AppHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 256 * 1024
    };

    public static string Prefix(string repository) =>
        "ARCHER_REPO_" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(repository.ToLowerInvariant())))[..16];

    private static string? LegacyScoped(string repository, bool write) =>
        Environment.GetEnvironmentVariable(Prefix(repository) + (write ? "_WRITE_TOKEN" : "_READ_TOKEN"));

    public static string? Scoped(string repository, bool write) =>
        IsSelf(repository) ? null : LegacyScoped(repository, write);

    private static GitHubAppInstallationTokens.Profile? SelfAppProfile()
    {
        // This owner-only configuration is a prerequisite, not evidence that
        // GitHub's external branch policy actually denies the app a merge.
        if (Environment.GetEnvironmentVariable("ARCHER_SELF_GITHUB_APP_APPROVED") != "true" ||
            !long.TryParse(Environment.GetEnvironmentVariable("ARCHER_SELF_GITHUB_APP_ID"), out var app) ||
            !long.TryParse(Environment.GetEnvironmentVariable("ARCHER_SELF_GITHUB_INSTALLATION_ID"), out var installation) ||
            !long.TryParse(Environment.GetEnvironmentVariable("ARCHER_SELF_GITHUB_RULESET_ID"), out var ruleset) ||
            app <= 0 || installation <= 0 || ruleset <= 0 || !File.Exists(SelfKeyFile) ||
            !string.IsNullOrWhiteSpace(LegacyScoped(SelfRepository, false)) ||
            !string.IsNullOrWhiteSpace(LegacyScoped(SelfRepository, true)) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ARCHER_GITHUB_READ_TOKEN")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ARCHER_GITHUB_WRITE_TOKEN")))
            return null;
        return new(app, installation, SelfRepositoryId, SelfRepository, ruleset);
    }

    public static bool IsConfigured(string repository) =>
        IsSelf(repository)
            ? SelfAppProfile() is not null
            : !string.IsNullOrWhiteSpace(Scoped(repository, false)) &&
              !string.IsNullOrWhiteSpace(Scoped(repository, true));

    public static bool WriteConfigured(string repository) =>
        IsSelf(repository)
            ? SelfAppProfile() is not null
            : !string.IsNullOrWhiteSpace(Scoped(repository, true) ??
                Environment.GetEnvironmentVariable("ARCHER_GITHUB_WRITE_TOKEN"));

    private static string ReadSelfKey()
    {
        var info = new FileInfo(SelfKeyFile);
        if (!OperatingSystem.IsLinux() || !info.Exists || info.LinkTarget is not null ||
            info.Length is < 100 or > 32768)
            throw new InvalidOperationException("GitHub App key configuration is unavailable.");
        var mode = File.GetUnixFileMode(SelfKeyFile);
        if ((mode & (UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute |
                     UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.UserExecute)) != 0)
            throw new InvalidOperationException("GitHub App key permissions are invalid.");
        return File.ReadAllText(SelfKeyFile);
    }

    private static Task<string> SelfTokenAsync(bool write, CancellationToken ct)
    {
        var profile = SelfAppProfile() ??
            throw new InvalidOperationException("Dedicated GitHub App credentials are not configured for Archer.");
        GitHubAppInstallationTokens provider;
        lock (AppGate)
        {
            if (activeApp is null || activeProfile != profile)
            {
                activeApp = new GitHubAppInstallationTokens(AppHttp, profile, ReadSelfKey);
                activeProfile = profile;
            }
            provider = activeApp;
        }
        return provider.GetAsync(write, ct);
    }

    private static string ApiRepository(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.Host != "api.github.com" || uri.Port != 443 ||
            uri.UserInfo.Length != 0) throw new InvalidOperationException("Invalid GitHub API destination.");
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 3 || segments[0] != "repos")
            throw new InvalidOperationException("Expected repository-scoped GitHub API destination.");
        var owner = Uri.UnescapeDataString(segments[1]);
        var repo = Uri.UnescapeDataString(segments[2]);
        if (owner.Contains('/') || repo.Contains('/') || owner.Contains('\\') || repo.Contains('\\'))
            throw new InvalidOperationException("Invalid GitHub repository destination.");
        return owner + "/" + repo;
    }

    // Legacy callers can never obtain Archer's app token or an owner PAT.
    public static string? ForApiUrl(string url, bool write)
    {
        var repository = ApiRepository(url);
        if (IsSelf(repository))
            throw new InvalidOperationException("Archer requires dedicated GitHub App authentication.");
        return Scoped(repository, write) ??
            Environment.GetEnvironmentVariable(write ? "ARCHER_GITHUB_WRITE_TOKEN" : "ARCHER_GITHUB_READ_TOKEN");
    }

    public static async Task<string?> ForApiUrlAsync(string url, bool write, CancellationToken ct)
    {
        var repository = ApiRepository(url);
        if (IsSelf(repository))
            return await SelfTokenAsync(write, ct);
        return ForApiUrl(url, write);
    }

    public static async Task<string?> ScopedReadAsync(string repository, CancellationToken ct)
    {
        if (IsSelf(repository))
            return await SelfTokenAsync(false, ct);
        return Scoped(repository, false);
    }
}

// The app JWT is used only for a fixed installation-token endpoint. The
// installation token is narrowed to one repository and one access mode.
// This class never installs an app, updates a ref, or authorizes a release.
public sealed class GitHubAppInstallationTokens
{
    public sealed record Profile(long AppId, long InstallationId, long RepositoryId, string Repository, long RulesetId)
    {
        public bool Valid => AppId > 0 && InstallationId > 0 && RepositoryId > 0 && RulesetId > 0 &&
            !string.IsNullOrWhiteSpace(Repository) && Repository.Split('/').Length == 2;
    }

    private sealed record Cached(string Token, DateTimeOffset ExpiresAt);
    private readonly HttpClient http;
    private readonly Profile profile;
    private readonly Func<string> readPrivateKey;
    private readonly Func<DateTimeOffset> now;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Cached? reader, writer;

    public GitHubAppInstallationTokens(HttpClient http, Profile profile,
        Func<string> readPrivateKey, Func<DateTimeOffset>? now = null)
    {
        if (!profile.Valid) throw new InvalidOperationException("Invalid GitHub App installation profile.");
        this.http = http;
        this.profile = profile;
        this.readPrivateKey = readPrivateKey;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string CreateJwt(DateTimeOffset instant)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iat = instant.AddMinutes(-1).ToUnixTimeSeconds(),
            exp = instant.AddMinutes(5).ToUnixTimeSeconds(),
            iss = profile.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }));
        var unsigned = header + "." + payload;
        var pem = readPrivateKey();
        if (pem.Length is < 100 or > 32768) throw new InvalidOperationException("Invalid GitHub App signing key.");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        if (rsa.KeySize < 2048) throw new InvalidOperationException("Invalid GitHub App signing key.");
        return unsigned + "." + Base64Url(rsa.SignData(Encoding.ASCII.GetBytes(unsigned),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    private static Dictionary<string, string> Permissions(bool write) => new(StringComparer.Ordinal)
    {
        ["actions"] = "read", ["metadata"] = "read",
        ["contents"] = write ? "write" : "read",
        ["pull_requests"] = write ? "write" : "read"
    };

    public async Task<string> GetAsync(bool write, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var instant = now();
            var cached = write ? writer : reader;
            if (cached is not null && cached.ExpiresAt > instant.AddMinutes(5))
                return cached.Token;
            var expected = Permissions(write);
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "https://api.github.com/app/installations/" + profile.InstallationId.ToString(
                    System.Globalization.CultureInfo.InvariantCulture) + "/access_tokens");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt(instant));
            request.Headers.UserAgent.ParseAdd("Archer-Isolated-GitHub-App/1.0");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                repository_ids = new[] { profile.RepositoryId }, permissions = expected
            }), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("GitHub App token exchange rejected (HTTP " + (int)response.StatusCode + ").");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;

            // A response without affirmative evidence of the requested repository
            // and exact permission set is not a usable credential.
            if (!root.TryGetProperty("repositories", out var repos) ||
                repos.ValueKind != JsonValueKind.Array || repos.GetArrayLength() != 1 ||
                !repos[0].TryGetProperty("id", out var id) || !id.TryGetInt64(out var actualId) ||
                actualId != profile.RepositoryId ||
                !repos[0].TryGetProperty("full_name", out var name) ||
                !string.Equals(name.GetString(), profile.Repository, StringComparison.OrdinalIgnoreCase) ||
                !root.TryGetProperty("permissions", out var granted) || granted.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("GitHub App token scope not confirmed.");
            var actual = granted.EnumerateObject().ToArray();
            if (actual.Length != expected.Count || actual.Any(p =>
                    !expected.TryGetValue(p.Name, out var value) ||
                    p.Value.ValueKind != JsonValueKind.String || p.Value.GetString() != value) ||
                actual.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != expected.Count)
                throw new InvalidOperationException("GitHub App token permissions not confirmed.");
            if (!root.TryGetProperty("expires_at", out var exp) ||
                exp.ValueKind != JsonValueKind.String || !exp.TryGetDateTimeOffset(out var expires) ||
                expires <= now().AddMinutes(5) || expires > now().AddMinutes(65) ||
                !root.TryGetProperty("token", out var tok) || tok.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException("GitHub App token expiry not confirmed.");
            var token = tok.GetString();
            if (token is null || token.Length is < 20 or > 4096 ||
                token.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')))
                throw new InvalidOperationException("Invalid GitHub App token.");
            if (write)
            {
                // Recheck the independent main update restriction before allowing
                // a fresh writer. This cannot validate the owner-only bypass list.
                using var rulesRequest = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/" + profile.Repository + "/rules/branches/main?per_page=100");
                rulesRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                rulesRequest.Headers.UserAgent.ParseAdd("Archer-Isolated-GitHub-App/1.0");
                rulesRequest.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var rulesResponse = await http.SendAsync(rulesRequest, ct);
                if (!rulesResponse.IsSuccessStatusCode)
                    throw new InvalidOperationException("GitHub update rule unavailable.");
                using var rules = JsonDocument.Parse(await rulesResponse.Content.ReadAsStringAsync(ct));
                if (rules.RootElement.ValueKind != JsonValueKind.Array ||
                    !rules.RootElement.EnumerateArray().Any(r =>
                        r.TryGetProperty("type", out var kind) && kind.GetString() == "update" &&
                        r.TryGetProperty("ruleset_id", out var rid) && rid.TryGetInt64(out var ruleId) && ruleId == profile.RulesetId &&
                        r.TryGetProperty("ruleset_source", out var source) &&
                        string.Equals(source.GetString(), profile.Repository, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("GitHub update rule unavailable.");
            }
            var result = new Cached(token, expires);
            if (write) writer = result; else reader = result;
            return result.Token;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never propagate HTTP bodies, key paths or parsing errors containing credentials.
            throw new InvalidOperationException("GitHub App credentials unavailable or scope verification failed.");
        }
        finally { gate.Release(); }
    }
}
