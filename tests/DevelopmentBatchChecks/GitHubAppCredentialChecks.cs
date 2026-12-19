using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Archer.MissionControl.Services;

internal static class GitHubAppCredentialChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        Console.WriteLine("PASS: App credentials: " + label);
    }

    private static byte[] Decode(string value)
    {
        value = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '='));
    }

    private static async Task Rejected(Func<Task<string>> operation, string label)
    {
        try { _ = await operation(); }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message == "GitHub App credentials unavailable or scope verification failed."
                || ex.Message == "Dedicated GitHub App credentials are not configured for Archer.", label);
            return;
        }
        throw new Exception("Expected rejection: " + label);
    }

    public static async Task RunAsync()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportRSAPrivateKeyPem();
        var date = DateTimeOffset.Parse("2026-12-18T00:00:00Z");
        var profile = new GitHubAppInstallationTokens.Profile(19, 27, 42, "example/repo", 61);
        var testHandler = new Handler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                Check(req.RequestUri!.AbsoluteUri == "https://api.github.com/repos/example/repo/rules/branches/main?per_page=100" &&
                    req.Headers.Authorization?.Parameter == "TEST_INSTALLATION_TOKEN_write",
                    "writer verifies active restricted main rule");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    """[{"type":"update","ruleset_id":61,"ruleset_source":"example/repo"}]""") };
            }
            Check(req.Method == HttpMethod.Post &&
                req.RequestUri!.AbsoluteUri == "https://api.github.com/app/installations/27/access_tokens",
                "fixed installation exchange destination");
            var auth = req.Headers.Authorization;
            Check(auth?.Scheme == "Bearer", "JWT uses bearer authentication");
            var parts = auth!.Parameter!.Split('.');
            using var header = JsonDocument.Parse(Decode(parts[0]));
            using var payload = JsonDocument.Parse(Decode(parts[1]));
            Check(header.RootElement.GetProperty("alg").GetString() == "RS256" &&
                payload.RootElement.GetProperty("iss").GetString() == "19" &&
                payload.RootElement.GetProperty("iat").GetInt64() == date.AddMinutes(-1).ToUnixTimeSeconds() &&
                payload.RootElement.GetProperty("exp").GetInt64() == date.AddMinutes(5).ToUnixTimeSeconds() &&
                rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
                    Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                "valid signed, short-lived app JWT");
            using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            var perms = body.RootElement.GetProperty("permissions");
            var ids = body.RootElement.GetProperty("repository_ids");
            Check(ids.GetArrayLength() == 1 && ids[0].GetInt64() == 42 &&
                perms.EnumerateObject().Count() == 4 &&
                perms.GetProperty("actions").GetString() == "read" &&
                perms.GetProperty("metadata").GetString() == "read" &&
                perms.GetProperty("contents").GetString() == perms.GetProperty("pull_requests").GetString(),
                "one exact repo and narrow read or write permissions");
            var mode = perms.GetProperty("contents").GetString();
            return Response(date.AddHours(1), mode!, 42, "example/repo");
        });
        using var http = new HttpClient(testHandler);
        var provider = new GitHubAppInstallationTokens(http, profile, () => pem, () => date);
        var read = await provider.GetAsync(false, CancellationToken.None);
        var write = await provider.GetAsync(true, CancellationToken.None);
        Check(read != write && testHandler.Calls == 3, "read and write credentials independently minted");
        Check(await provider.GetAsync(false, CancellationToken.None) == read &&
            await provider.GetAsync(true, CancellationToken.None) == write && testHandler.Calls == 3,
            "valid tokens are cached by access mode");
        date = date.AddMinutes(56);
        await provider.GetAsync(false, CancellationToken.None);
        Check(testHandler.Calls == 4, "near-expiry token is refreshed");

        foreach (var failure in new[] { "wrong-repo", "wrong-name", "extra-permission", "wrong-mode", "expiry", "missing-repos", "unauthorized" })
        {
            using var handler = new Handler((_, _) => Task.FromResult(failure switch
            {
                "wrong-repo" => Response(date.AddHours(1), "read", 43, "example/repo"),
                "wrong-name" => Response(date.AddHours(1), "read", 42, "example/other"),
                "extra-permission" => Response(date.AddHours(1), "read", 42, "example/repo", extra: true),
                "wrong-mode" => Response(date.AddHours(1), "write", 42, "example/repo"),
                "expiry" => Response(date.AddMinutes(1), "read", 42, "example/repo"),
                "missing-repos" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"token":"TEST_NO_REPOSITORY_SCOPE"}""") },
                _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("TEST_DO_NOT_LOG_RESPONSE") }
            }));
            using var fake = new HttpClient(handler);
            var blocked = new GitHubAppInstallationTokens(fake, profile, () => pem, () => date);
            await Rejected(() => blocked.GetAsync(false, CancellationToken.None), "rejects " + failure + " without leaking details");
        }

        using (var handler = new Handler((req, _) => Task.FromResult(req.Method == HttpMethod.Post
            ? Response(date.AddHours(1), "write", 42, "example/repo")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") })))
        using (var fake = new HttpClient(handler))
        {
            var blocked = new GitHubAppInstallationTokens(fake, profile, () => pem, () => date);
            await Rejected(() => blocked.GetAsync(true, CancellationToken.None), "writer refuses absent main update restriction");
        }

        var self = "GravyBets/Archer";
        var selfWrite = ProjectGitHubCredentials.Prefix(self) + "_WRITE_TOKEN";
        var saved = Environment.GetEnvironmentVariable(selfWrite);
        try
        {
            Environment.SetEnvironmentVariable(selfWrite, "TEST_OWNER_PAT_MUST_NOT_BE_USED");
            Check(ProjectGitHubCredentials.Scoped(self, true) is null &&
                !ProjectGitHubCredentials.WriteConfigured(self) && !ProjectGitHubCredentials.IsConfigured(self),
                "owner PAT cannot authorize self-development");
            await Rejected(async () => (await ProjectGitHubCredentials.ForApiUrlAsync(
                "https://api.github.com/repos/GravyBets/Archer/git/refs", true, CancellationToken.None))!,
                "self write never falls back to owner PAT");
        }
        finally { Environment.SetEnvironmentVariable(selfWrite, saved); }
    }

    private static HttpResponseMessage Response(DateTimeOffset expires, string mode, long repoId,
        string repoName, bool extra = false)
    {
        var permissions = new Dictionary<string, string> { ["actions"] = "read",
            ["metadata"] = "read", ["contents"] = mode, ["pull_requests"] = mode };
        if (extra) permissions["administration"] = "write";
        var data = JsonSerializer.Serialize(new
        {
            token = "TEST_INSTALLATION_TOKEN_" + mode,
            expires_at = expires,
            repositories = new[] { new { id = repoId, full_name = repoName } },
            permissions
        });
        return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent(data) };
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return send(request, ct);
        }
    }
}
