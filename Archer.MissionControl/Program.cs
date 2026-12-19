using Archer.MissionControl.Domain;
using Archer.MissionControl.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<JsonFileStore>();
builder.Services.AddSingleton<ApiUsageLedger>();
builder.Services.AddSingleton<BusinessBriefingComposer>();
builder.Services.AddHostedService<MissionAutoRunner>();
builder.Services.AddHttpClient("site-health", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ArcherHealthMonitor/0.6");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    UseProxy = false
});
builder.Services.AddHostedService<WebsiteMonitorWorker>();
// Local inbox materializes source-backed events; no push, SMS or AI side effects.
builder.Services.AddSingleton<OperatorInboxService>();
builder.Services.AddHostedService<OperatorInboxWorker>();
builder.Services.AddHostedService<BusinessOperationsWorker>();
builder.Services.AddHttpClient("gateway-loopback", client =>
{
    client.Timeout = TimeSpan.FromSeconds(6);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    UseProxy = false
});
builder.Services.AddHostedService<LocalMobileGatewaySyncWorker>();
builder.Services.AddSingleton<GatewayConversationBridge>();
builder.Services.AddHttpClient<TwilioGateway>(client =>
    client.Timeout = TimeSpan.FromSeconds(25));
builder.Services.AddSingleton<CommunicationCoordinator>();
builder.Services.AddHostedService<CommunicationWorker>();
builder.Services.AddHttpClient("github-reader", client => client.Timeout = TimeSpan.FromSeconds(90))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddSingleton<GitHubRepositoryReader>(service =>
    new GitHubRepositoryReader(service.GetRequiredService<IHttpClientFactory>().CreateClient("github-reader")));
// Separate local-only opt-in realtime audio integration. This NEVER exposes
// OPENAI_API_KEY to the browser and does not use desktop admin permissions.
builder.Services.AddSingleton<RealtimeVoiceCoordinator>();
builder.Services.AddHttpClient("openai-realtime", client =>
{
    client.Timeout = TimeSpan.FromSeconds(40);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    UseProxy = false
});
builder.Services.AddHttpClient<ArcherAiService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(240);
});
builder.Services.AddHttpClient<GitHubDraftPrPublisher>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(45);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

builder.Services.AddHttpClient<ProjectReviewFeedbackReader>(client => client.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });
builder.Services.AddHttpClient<ProjectCiVerifier>(client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient<SandboxArchiveReader>(client => client.Timeout = TimeSpan.FromSeconds(90))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<ProjectSandboxRunner>();
builder.Services.AddSingleton<ProjectDevelopmentWorker>();
builder.Services.AddHostedService<ProjectDevelopmentWorker>(services =>
    services.GetRequiredService<ProjectDevelopmentWorker>());

var app = builder.Build();

// Archer V0.1 intentionally binds to loopback only: no remote users and no authentication yet.
// Do NOT expose this server on the internet until real authentication and rate limiting exist.
await app.Services.GetRequiredService<JsonFileStore>().RecoverInterruptedTasksAsync();

app.UseDefaultFiles();
// Local desktop assets change frequently between owner-installed builds.
// Do not let a previous release's JS stay active after a browser refresh.
// This has no bearing on the user's separately persisted Data folder.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        context.Context.Response.Headers.CacheControl = "no-store, max-age=0";
    }
});

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", application = "Archer", version = "1.13.0" }));

app.MapGet("/api/config", (ArcherAiService ai) => Results.Ok(new
{
    configured = ai.IsConfigured,
    model = ai.Model,
    routing = ai.Routing,
    mode = "Local only · Guarded AI, approved code drafts, opt-in phone integrations",
    version = "1.13.0"
}));

app.MapGet("/api/state", async (JsonFileStore store, CancellationToken ct) =>
    Results.Ok(await store.ReadAsync(state => state, ct)));

// Read-only owner-local Windows microphone status. No commands or audio
// are accepted here, and this endpoint never starts microphone capture.
app.MapGet("/api/desktop-voice/status", () =>
{
    // Explicitly opted-out Windows SAPI is not a failed microphone. Ignore
    // old/stale tray status (including robotic voice errors) and expose
    // the established browser speech fallback instead.
    if (Environment.GetEnvironmentVariable("ARCHER_ENABLE_LEGACY_VOICE") != "1")
        return Results.Ok(new ArcherDesktopVoiceStatus.Snapshot(
            false, "disabled",
            "Experimental Windows speech is disabled; browser voice is available.",
            null));
    var directory = Environment.GetEnvironmentVariable("ARCHER_DATA_DIR");
    if (string.IsNullOrWhiteSpace(directory))
        directory = Path.Combine(app.Environment.ContentRootPath, "Data");
    return Results.Ok(ArcherDesktopVoiceStatus.Read(directory));
});

// Reading this preference never opens the microphone. Only owner-local JSON
// requests may change the Windows tray listener's silence threshold.
app.MapGet("/api/desktop-voice/preferences", () =>
{
    var directory = Environment.GetEnvironmentVariable("ARCHER_DATA_DIR");
    if (string.IsNullOrWhiteSpace(directory))
        directory = Path.Combine(app.Environment.ContentRootPath, "Data");
    return Results.Ok(new { pauseSeconds = ArcherDesktopVoicePreferences.Read(directory) });
});
app.MapPost("/api/desktop-voice/preferences", (HttpContext context, DesktopVoicePauseRequest request) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    if (!ArcherDesktopVoicePreferences.Valid(request.PauseSeconds))
        return Results.BadRequest(new { error = "Choose 0.5–30 seconds in half-second steps." });
    var directory = Environment.GetEnvironmentVariable("ARCHER_DATA_DIR");
    if (string.IsNullOrWhiteSpace(directory))
        directory = Path.Combine(app.Environment.ContentRootPath, "Data");
    try
    {
        ArcherDesktopVoicePreferences.Write(directory, request.PauseSeconds);
        return Results.Ok(new { pauseSeconds = request.PauseSeconds });
    }
    catch (IOException)
    {
        return Results.Problem("Could not save the local voice preference.", statusCode: 500);
    }
    catch (UnauthorizedAccessException)
    {
        return Results.Problem("Could not access the local voice preference.", statusCode: 500);
    }
});

// Only Archer's local, API-reported usage. This is not an OpenAI billing endpoint.
app.MapGet("/api/usage", async (ApiUsageLedger ledger, CancellationToken ct) =>
    Results.Ok(await ledger.SummaryAsync(ct)));

// Local, conservative budget preflight control. Not a provider-wide spending cap.
app.MapGet("/api/spending", async (ApiUsageLedger ledger, CancellationToken ct) =>
    Results.Ok(await ledger.SpendingAsync(ct)));

app.MapPost("/api/spending/settings", async Task<IResult> (
    HttpContext context, ApiUsageLedger.SpendSettingsRequest request, ApiUsageLedger ledger, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try
    {
        var settings = await ledger.UpdateSpendSettingsAsync(request, ct);
        return Results.Ok(new
        {
            settings,
            message = "Local budget settings saved. Limits are estimates, not a provider billing cap."
        });
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

app.MapPost("/api/spending/funding", async Task<IResult> (HttpContext context,
    FundingPlanRequest request, ApiUsageLedger ledger, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await ledger.ConfirmFundingAsync(request, ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

// A deterministic local briefing preview. No AI call, SMS, phone call or scheduled delivery.
app.MapGet("/api/briefing", async (BusinessBriefingComposer composer, CancellationToken ct) =>
    Results.Ok(await composer.BuildAsync(ct)));

app.MapGet("/api/briefing/preferences", async (JsonFileStore store, CancellationToken ct) =>
{
    var preferences = await store.ReadAsync(state => state.BriefingPreferences, ct);
    return Results.Ok(new
    {
        preferences,
        timeZones = BusinessBriefingComposer.SupportedTimeZones,
        deliveryEnabled = false,
        disclaimer = "Saved preferences only influence the briefing and alert-preview routing. No SMS or phone provider is connected."
    });
});

app.MapPost("/api/briefing/preferences", async Task<IResult> (
    UpdateBriefingPreferencesRequest request, JsonFileStore store, CancellationToken ct) =>
{
    var next = new BriefingPreferences
    {
        TimeZoneId = request.TimeZoneId ?? "",
        DailyHourLocal = request.DailyHourLocal,
        QuietStartHourLocal = request.QuietStartHourLocal,
        QuietEndHourLocal = request.QuietEndHourLocal,
        CriticalOverrideQuietHours = request.CriticalOverrideQuietHours
    };
    try
    {
        BusinessBriefingComposer.ValidatePreferences(next);
        // Supported IDs are valid in .NET; this confirms the actual running OS knows them.
        _ = TimeZoneInfo.FindSystemTimeZoneById(next.TimeZoneId);
    }
    catch (ArgumentException error)
    {
        return Results.BadRequest(new { error = error.Message });
    }
    catch (TimeZoneNotFoundException)
    {
        return Results.BadRequest(new { error = "Timezone unavailable on this operating system." });
    }

    await store.UpdateAsync(state =>
    {
        state.BriefingPreferences = next;
        return true;
    }, ct);
    return Results.Ok(new
    {
        message = "Briefing preferences saved locally. Delivery remains disabled.",
        preferences = next
    });
});

// Explicit consent and stable deduplication required for any SMS/call.
app.MapGet("/api/communications", async (CommunicationCoordinator coordinator, CancellationToken ct) =>
    Results.Ok(await coordinator.GetStatusAsync(ct)));

app.MapPost("/api/communications/preferences", async Task<IResult> (
    UpdateCommunicationPreferencesRequest request, CommunicationCoordinator coordinator, CancellationToken ct) =>
{
    try { return Results.Ok(await coordinator.SavePreferencesAsync(request, ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (InvalidOperationException error) { return Results.BadRequest(new { error = error.Message }); }
});

app.MapPost("/api/communications/test-sms", async Task<IResult> (
    ConfirmCommunicationRequest request, CommunicationCoordinator coordinator, CancellationToken ct) =>
{
    if (!request.Confirm)
        return Results.BadRequest(new { error = "Confirm that you want one SMS sent to your configured number." });
    try
    {
        var sid = await coordinator.ManualSmsTestAsync(ct);
        return Results.Ok(new
        {
            status = "submitted",
            providerId = sid,
            message = "Twilio accepted the SMS request. Delivery to your phone is not yet confirmed."
        });
    }
    catch (Exception error)
    {
        return Results.Problem(title: "SMS test could not be submitted",
            detail: error.Message, statusCode: 502);
    }
});

app.MapPost("/api/communications/test-call", async Task<IResult> (
    ConfirmCommunicationRequest request, CommunicationCoordinator coordinator, CancellationToken ct) =>
{
    if (!request.Confirm)
        return Results.BadRequest(new { error = "Confirm that you authorize one billable test call." });
    try
    {
        var sid = await coordinator.ManualCallTestAsync(ct);
        return Results.Ok(new
        {
            status = "submitted",
            providerId = sid,
            message = "Twilio accepted the test call request. It is not proof your phone rang or answered."
        });
    }
    catch (Exception error)
    {
        return Results.Problem(title: "Voice call test could not be submitted",
            detail: error.Message, statusCode: 502);
    }
});

// Optional mobile-presence ingress is token-gated and disabled by default.
// Never open the entire Archer local dashboard to the Internet or LAN.
// Read-only, opt-in, LOCAL preview of phone-authored gateway drafts.
// Never send these to a model without a separate user click on Send.
app.MapGet("/api/mobile/conversation-preview", async (
    GatewayConversationBridge bridge, CancellationToken ct) =>
    Results.Ok(await bridge.PreviewAsync(ct)));

// Explicitly opted-in read-only session inspection. Neither route invokes
// the model or changes the encrypted gateway state.
app.MapGet("/api/mobile/sessions", async (
    GatewayConversationBridge bridge, CancellationToken ct) =>
    Results.Ok(await bridge.SessionsAsync(ct)));

app.MapGet("/api/mobile/session-history", async Task<IResult> (
    Guid? sessionId, long? after, int? limit,
    GatewayConversationBridge bridge, CancellationToken ct) =>
{
    if (sessionId is null)
        return Results.BadRequest(new { error = "Choose a valid local conversation session." });
    try { return Results.Ok(await bridge.SessionHistoryAsync(sessionId.Value,
            after ?? 0, limit ?? 20, ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});


// Explicit owner action AFTER desktop Archer has already generated/saved a
// response. Never runs an AI model; only syncs the most recent matching pair
// to an existing encrypted gateway draft using a separate localhost key.
app.MapPost("/api/mobile/reply-publish", async Task<IResult> (
    GatewayConversationBridge.PublishReplyRequest request,
    GatewayConversationBridge bridge, CancellationToken ct) =>
{
    var result = await bridge.PublishLastReplyAsync(request, ct);
    return Results.Json(new { shared = result.Shared, message = result.Message },
        statusCode: result.StatusCode);
});

app.MapGet("/api/mobile/capabilities", () => Results.Ok(new
{
    enabled = MobilePresenceIngress.Enabled,
    locationTracking = false,
    requiresHttpsGateway = true,
    note = "A mobile phone cannot reach Archer on 127.0.0.1. Use a future authenticated HTTPS companion; do not expose port 5087."
}));

app.MapPost("/api/mobile/presence", async Task<IResult> (
    MobilePresenceRequest request, HttpRequest httpRequest, JsonFileStore store, CancellationToken ct) =>
{
    var header = httpRequest.Headers.Authorization.ToString();
    if (!MobilePresenceIngress.Authorized(header))
        return Results.StatusCode(403);

    OwnerPresence snapshot;
    try { snapshot = MobilePresenceIngress.Convert(request); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    await store.UpdateAsync(state =>
    {
        state.Presence = snapshot;
        return true;
    }, ct);
    return Results.Ok(new
    {
        status = "accepted",
        expiresAtUtc = snapshot.ExpiresAtUtc,
        detail = "Single activity snapshot saved without coordinates or history."
    });
});

// Local operator inbox for future mobile notification surfaces.
// Do not expose the localhost admin/API to the Internet.
app.MapGet("/api/inbox", async (OperatorInboxService inbox, CancellationToken ct) =>
    Results.Ok(await inbox.GetAsync(ct)));

app.MapPost("/api/inbox/{id:guid}/read", async Task<IResult> (
    Guid id, OperatorInboxService inbox, CancellationToken ct) =>
    await inbox.MarkAsync(id, false, ct)
        ? Results.Ok(new { message = "Inbox item marked read. Nothing was sent." })
        : Results.NotFound(new { error = "Inbox item not found." }));

app.MapPost("/api/inbox/{id:guid}/acknowledge", async Task<IResult> (
    Guid id, OperatorInboxService inbox, CancellationToken ct) =>
    await inbox.MarkAsync(id, true, ct)
        ? Results.Ok(new { message = "Inbox item acknowledged. This does not resolve or change its underlying mission or website issue." })
        : Results.NotFound(new { error = "Inbox item not found." }));

// Owner presence is opt-in, expiring and LOCAL ONLY. Never infer activity from coordinates.
app.MapGet("/api/presence", async (JsonFileStore store, CancellationToken ct) =>
{
    var presence = await store.ReadAsync(state => state.Presence, ct);
    return Results.Ok(new
    {
        active = presence is not null && presence.ExpiresAtUtc > DateTimeOffset.UtcNow,
        presence = presence is not null && presence.ExpiresAtUtc > DateTimeOffset.UtcNow ? presence : null,
        note = "One-time approximate location only, with an explicit expiry. No background phone tracking."
    });
});

app.MapPost("/api/presence", async Task<IResult> (
    UpdatePresenceRequest request, JsonFileStore store, CancellationToken ct) =>
{
    var permitted = new[] { "Available", "Driving", "Working", "Shopping", "Busy", "Other" };
    var activity = request.Activity?.Trim() ?? "";
    var label = request.PlaceLabel?.Trim() ?? "";
    if (!permitted.Contains(activity, StringComparer.Ordinal) ||
        label.Length > 60 || request.DurationMinutes is not (15 or 60 or 240 or 480))
        return Results.BadRequest(new { error = "Choose a known activity, place label of at most 60 characters, and a 15, 60, 240, or 480 minute expiry." });
    if (request.Latitude.HasValue != request.Longitude.HasValue ||
        request.Latitude is { } lat && (!double.IsFinite(lat) || lat < -90 || lat > 90) ||
        request.Longitude is { } lon && (!double.IsFinite(lon) || lon < -180 || lon > 180))
        return Results.BadRequest(new { error = "Location coordinates must be both present, finite and valid." });

    await store.UpdateAsync(state =>
    {
        var now = DateTimeOffset.UtcNow;
        state.Presence = new OwnerPresence
        {
            Activity = activity,
            PlaceLabel = label,
            // Round before saving. Never retain an exact GPS fix or movement history.
            ApproxLatitude = request.Latitude is { } latitude ? Math.Round(latitude, 2) : null,
            ApproxLongitude = request.Longitude is { } longitude ? Math.Round(longitude, 2) : null,
            ShareWithAi = request.ShareWithAi,
            UpdatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(request.DurationMinutes)
        };
        return true;
    }, ct);
    return Results.Ok(new { message = "Presence updated until its selected expiry." });
});

app.MapDelete("/api/presence", async (JsonFileStore store, CancellationToken ct) =>
{
    await store.UpdateAsync(state => { state.Presence = null; return true; }, ct);
    return Results.Ok(new { message = "Presence cleared. Location and activity context deleted." });
});

// Website availability monitoring is opt-in and restricted to public HTTPS
// hosts explicitly listed in ARCHER_MONITOR_HOSTS. No AI, SMS or phone calls.
app.MapGet("/api/operations", async (JsonFileStore store, TwilioGateway gateway, CancellationToken ct) =>
{
    return Results.Ok(await store.ReadAsync(state => new
    {
        monitors = state.WebsiteMonitors,
        incidents = state.WebsiteIncidents.Take(40).ToArray(),
        channels = new { sms = gateway.IsConfigured ? "Configured; opt-in required" : "Not connected", phone = gateway.IsConfigured ? "Configured; opt-in required" : "Not connected" },
        monitorIntervalMinutes = 5,
        message = "This checks public HTTPS availability, not purchases, revenue, customer support, or payment processing. Phone notifications require separate explicit opt-in and only run while Archer is open."
    }, ct));
});

app.MapPost("/api/operations/monitors", async Task<IResult> (
    CreateWebsiteMonitorRequest request, JsonFileStore store, CancellationToken ct) =>
{
    var name = request.Name?.Trim() ?? "";
    if (name.Length is < 2 or > 80)
        return Results.BadRequest(new { error = "Website name must be 2–80 characters." });
    Uri url;
    try { url = WebsiteMonitorWorker.ValidateMonitorUrl(request.Url?.Trim() ?? ""); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }

    var result = await store.UpdateAsync(state =>
    {
        if (state.WebsiteMonitors.Count >= 10) return "limit";
        if (state.WebsiteMonitors.Any(m => m.Url.Equals(url.ToString(), StringComparison.OrdinalIgnoreCase)))
            return "duplicate";
        // Not enabled until the owner explicitly chooses Start monitoring.
        state.WebsiteMonitors.Add(new WebsiteMonitor { Name = name, Url = url.ToString() });
        return "created";
    }, ct);
    return result switch
    {
        "created" => Results.Ok(new { message = "Website added. Select Start monitoring to activate checks." }),
        "duplicate" => Results.Conflict(new { error = "This website is already registered." }),
        _ => Results.Conflict(new { error = "Archer supports up to ten website monitors." })
    };
});

app.MapPost("/api/operations/monitors/{id:guid}/enabled", async Task<IResult> (
    Guid id, SetWebsiteMonitorEnabledRequest request, JsonFileStore store, CancellationToken ct) =>
{
    // Re-validate environment approval when switching monitoring on.
    var site = await store.ReadAsync(state => state.WebsiteMonitors.FirstOrDefault(x => x.Id == id), ct);
    if (site is null) return Results.NotFound(new { error = "Website not found." });
    if (request.Enabled)
    {
        try { WebsiteMonitorWorker.ValidateMonitorUrl(site.Url); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    }

    await store.UpdateAsync(state =>
    {
        var monitor = state.WebsiteMonitors.First(x => x.Id == id);
        monitor.Enabled = request.Enabled;
        monitor.ConsecutiveFailures = 0;
        monitor.Status = request.Enabled ? "Checking" : "Not monitored";
        return true;
    }, ct);
    return Results.Ok(new
    {
        message = request.Enabled
            ? "Public HTTPS checks authorized every five minutes while Archer is running."
            : "Website monitoring stopped. No further checks will be started."
    });
});

app.MapPost("/api/operations/incidents/{id:guid}/acknowledge", async Task<IResult> (
    Guid id, JsonFileStore store, CancellationToken ct) =>
{
    var found = await store.UpdateAsync(state =>
    {
        var incident = state.WebsiteIncidents.FirstOrDefault(x => x.Id == id);
        if (incident is null) return false;
        incident.AcknowledgedAtUtc ??= DateTimeOffset.UtcNow;
        return true;
    }, ct);
    return found ? Results.Ok(new { message = "Incident acknowledged." }) :
        Results.NotFound(new { error = "Incident not found." });
});

// Free, read-only diagnostic: verifies actual repository access without using any AI tokens.
app.MapGet("/api/github/check", async Task<IResult> (string repository, GitHubRepositoryReader reader, CancellationToken ct) =>
{
    try
    {
        var snapshot = await reader.TryReadMissionRepositoryAsync(repository, ct);
        if (snapshot is null)
            return Results.BadRequest(new { error = "Provide a GitHub repository URL, such as https://github.com/GravyBets/GeoShift." });
        var files = snapshot.Split('\n')
            .Where(line => line.StartsWith("--- FILE ", StringComparison.Ordinal))
            .Select(line => line["--- FILE ".Length..].Replace(" ---", "").Trim())
            .ToArray();
        return Results.Ok(new { repository, status = "readable", filesRead = files.Length, files });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error) { return Results.Problem(title: "GitHub source could not be read", detail: error.Message, statusCode: 502); }
});


// Read-only Developer Workspace. No AI requests and no GitHub write permissions.
// Each URL is checked against Archer's explicit repository allowlist.
app.MapGet("/api/development/repository", async Task<IResult> (
    string url, GitHubRepositoryReader reader, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await reader.ListReviewableFilesAsync(url, ct));
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error)
    {
        return Results.Problem(title: "Repository inspection unavailable",
            detail: error.Message, statusCode: 502);
    }
});


// Code-generation phase: ONLY makes a local reviewable draft. Never writes to GitHub.
app.MapGet("/api/development/code-proposals", async (JsonFileStore store, GitHubDraftPrPublisher publisher,
    CancellationToken ct) =>
{
    var proposals = await store.ReadAsync(state => state.CodeProposals
        .OrderByDescending(x => x.CreatedAtUtc).Take(8).ToArray(), ct);
    return Results.Ok(new
    {
        proposals,
        publishingEnabled = publisher.IsEnabled,
        note = "Generated source is untrusted until reviewed. Drafts cannot merge or deploy."
    });
});

app.MapPost("/api/development/code-proposals", async Task<IResult> (
    DraftCodeRequest request, GitHubRepositoryReader reader, ArcherAiService ai,
    JsonFileStore store, CancellationToken ct) =>
{
    if (!ai.IsConfigured) return MissingApiKey();
    var repo = request.Repository?.Trim() ?? "";
    var paths = request.Paths ?? [];
    var instruction = request.Instruction?.Trim() ?? "";
    // Empty selections may be resolved automatically for an explicit GeoShift
    // task. This is a bounded proposal only, not permission to publish.
    GitHubRepositoryReader.RepositoryInventory? selectedInventory = null;
    if (paths.Count == 0 && instruction.Length is >= 15 and <= 1200 &&
        repo.TrimEnd('/').Equals("https://github.com/GravyBets/GeoShift", StringComparison.OrdinalIgnoreCase))
    {
        try
        {
            selectedInventory = await reader.ListReviewableFilesAsync(repo, ct);
            if (selectedInventory.Truncated)
                return Results.BadRequest(new { error = "Automatic selection requires a complete reviewable inventory." });
            paths = GeoShiftSourceSelection.Select(selectedInventory.Files, instruction).ToList();
        }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Results.Problem(title: "GeoShift source selection unavailable", statusCode: 502);
        }
    }
    if (paths.Count is < 1 or > 2 || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count ||
        paths.Any(p => !(p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
                         p.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))) ||
        instruction.Length is < 15 or > 1200)
        return Results.BadRequest(new { error = "Select one or two existing .cs/.razor files and give an instruction of 15–1200 characters." });

    try
    {
        var preview = await reader.PreviewFilesAsync(repo, paths, ct);
        if (preview.Partial || preview.Files.Count != paths.Count ||
            preview.Files.Any(x => x.Content.Length > 9000))
            return Results.BadRequest(new { error = "Source is truncated or too large to edit safely. Choose smaller files." });

        var inventory = await reader.ListReviewableFilesAsync(repo, ct);
        if ((selectedInventory is not null && selectedInventory.TreeSha != inventory.TreeSha) ||
            !string.Equals(preview.TreeSha, inventory.TreeSha, StringComparison.Ordinal) ||
            !string.Equals(preview.Branch, inventory.Branch, StringComparison.Ordinal))
            return Results.Conflict(new { error = "Repository changed during source review. Refresh and try again." });
        var originals = inventory.Files.ToDictionary(x => x.Path, StringComparer.Ordinal);
        var generated = await ai.GenerateCodeDraftAsync(inventory.Repository, instruction,
            preview.Files, ct);
        var previewByPath = preview.Files.ToDictionary(x => x.Path, StringComparer.Ordinal);
        var changes = generated.Files.Select(x => new CodeProposalFile
        {
            Path = x.Path,
            OriginalContent = previewByPath[x.Path].Content,
            ExpectedBlobSha = originals[x.Path].Sha,
            ProposedContent = x.Content
        }).Where(x => !string.Equals(x.OriginalContent, x.ProposedContent, StringComparison.Ordinal))
            .ToList();
        if (changes.Count == 0)
            return Results.BadRequest(new { error = "Archer proposed no file changes. Nothing was saved." });

        var draft = new CodeProposal
        {
            Repository = inventory.Repository,
            BaseBranch = inventory.Branch,
            Request = instruction,
            Title = generated.Title,
            Summary = generated.Summary,
            TestRecommendations = generated.TestRecommendations,
            Files = changes
        };
        await store.UpdateAsync(state =>
        {
            state.CodeProposals.Insert(0, draft);
            if (state.CodeProposals.Count > 8)
                state.CodeProposals.RemoveRange(8, state.CodeProposals.Count - 8);
            return true;
        }, ct);
        return Results.Ok(new
        {
            message = "Local code proposal saved. Review every file before approving a draft PR.",
            proposal = draft
        });
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error)
    {
        return Results.Problem(title: "Could not prepare the code proposal",
            detail: error.Message, statusCode: 502);
    }
});

// Explicit human approval is required before writing a branch or creating a draft PR.
app.MapPost("/api/development/code-proposals/{id:guid}/publish", async Task<IResult> (
    Guid id, PublishCodeRequest request, JsonFileStore store,
    GitHubDraftPrPublisher publisher, CancellationToken ct) =>
{
    if (!request.Confirm)
        return Results.BadRequest(new { error = "Explicit approval of publishing a draft PR is required." });
    if (!publisher.IsEnabled)
        return Results.BadRequest(new
        {
            error = "Draft PR publishing is disabled. Configure ARCHER_CODING_ENABLED and a repo-scoped write token."
        });

    var proposal = await store.UpdateAsync<CodeProposal?>(state =>
    {
        var draft = state.CodeProposals.FirstOrDefault(x => x.Id == id && x.Status == "Draft");
        if (draft is null) return null;
        draft.Status = "Publishing";
        return draft;
    }, ct);
    if (proposal is null)
        return Results.Conflict(new { error = "Proposal not found or already published/attempted." });

    try
    {
        var (url, branch) = await publisher.PublishAsync(proposal, ct);
        await store.UpdateAsync(state =>
        {
            var draft = state.CodeProposals.First(x => x.Id == id);
            draft.Status = "Draft PR";
            draft.PullRequestUrl = url;
            draft.BranchName = branch;
            return true;
        }, CancellationToken.None);
        return Results.Ok(new
        {
            pullRequestUrl = url,
            branch,
            message = "Draft PR opened. You still need to review tests and approve any merge separately."
        });
    }
    catch (Exception error)
    {
        await store.UpdateAsync(state =>
        {
            var draft = state.CodeProposals.First(x => x.Id == id);
            draft.Status = "Publish failed";
            return true;
        }, CancellationToken.None);
        return Results.Problem(title: "GitHub draft PR could not be published",
            detail: error.Message, statusCode: 502);
    }
});

app.MapPost("/api/development/preview", async Task<IResult> (
    ReadSourceFilesRequest request, GitHubRepositoryReader reader, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await reader.PreviewFilesAsync(
            request.Repository ?? "", request.Paths ?? [], ct));
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error)
    {
        return Results.Problem(title: "Source preview unavailable",
            detail: error.Message, statusCode: 502);
    }
});

app.MapPost("/api/missions", async Task<IResult> (CreateMissionRequest request, JsonFileStore store, CancellationToken ct) =>
{
    var title = request.Title?.Trim() ?? "";
    var objective = request.Objective?.Trim() ?? "";
    if (title.Length is < 3 or > 100 || objective.Length is < 10 or > 3000)
        return Results.BadRequest(new { error = "Title must be 3–100 characters and objective must be 10–3000 characters." });

    var mission = await store.UpdateAsync(state =>
    {
        var item = new Mission { Title = title, Objective = objective };
        state.Missions.Insert(0, item);
        Log(state, item.Id, $"Created mission: {item.Title}");
        return item;
    }, ct);
    return Results.Created($"/api/missions/{mission.Id}", mission);
});

app.MapPost("/api/missions/{id:guid}/plan", async Task<IResult> (Guid id, JsonFileStore store, ArcherAiService ai, CancellationToken ct) =>
{
    if (!ai.IsConfigured) return MissingApiKey();
    var original = await store.ReadAsync(state => state.Missions.FirstOrDefault(m => m.Id == id), ct);
    if (original is null) return Results.NotFound(new { error = "Mission not found." });
    if (original.Tasks.Count > 0) return Results.Conflict(new { error = "This mission already has a plan. Create another mission to start fresh." });
    if (original.Status == "Archived") return Results.Conflict(new { error = "Archived missions cannot be planned." });

    try
    {
        var plan = await ai.CreatePlanAsync(original, ct);
        var saved = await store.UpdateAsync(state =>
        {
            var mission = state.Missions.FirstOrDefault(m => m.Id == id);
            if (mission is null || mission.Tasks.Count != 0) return false;
            mission.Summary = plan.Summary.Trim();
            mission.Tasks = plan.Tasks.Select(t => new MissionTask
            {
                Title = t.Title.Trim(), Description = t.Description.Trim(),
                Kind = t.Kind == "analysis" ? "analysis" : "research"
            }).ToList();
            mission.Status = "Ready";
            mission.UpdatedAtUtc = DateTimeOffset.UtcNow;
            Log(state, id, $"Created a {mission.Tasks.Count}-step mission plan.");
            return true;
        }, ct);
        return saved ? Results.Ok(new { message = "Mission plan created." }) : Results.Conflict(new { error = "Mission was already planned in another request." });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error) { return Results.Problem(title: "Could not create plan", detail: error.Message, statusCode: 502); }
});

app.MapPost("/api/missions/{id:guid}/autorun", async Task<IResult> (Guid id, SetAutoRunRequest request, JsonFileStore store, ArcherAiService ai, CancellationToken ct) =>
{
    if (request.Enabled && !ai.IsConfigured) return MissingApiKey();

    var result = await store.UpdateAsync(state =>
    {
        var mission = state.Missions.FirstOrDefault(m => m.Id == id);
        if (mission is null) return "notfound";
        if (mission.ResearchScheduleId is not null) return "scheduled";
        if (!request.Enabled)
        {
            mission.AutoRunEnabled = false;
            mission.AutoRunTasksRemaining = 0;
            mission.UpdatedAtUtc = DateTimeOffset.UtcNow;
            Log(state, id, "Automatic execution paused. The current API request may still finish.");
            return "paused";
        }
        if (mission.Status is "Running" or "Archived" or "Completed" ||
            mission.Tasks.Count == 0 || !mission.Tasks.Any(t => t.Status == "Pending") ||
            mission.Tasks.Any(t => t.Status == "Failed"))
            return "ineligible";

        // Explicit opt-in authorizes no more than three task attempts, without auto-retries.
        // This does NOT implement a hard monetary spending limit.
        mission.AutoRunEnabled = true;
        mission.AutoRunTasksRemaining = Math.Min(3, mission.Tasks.Count(t => t.Status == "Pending"));
        mission.Status = "Ready";
        mission.UpdatedAtUtc = DateTimeOffset.UtcNow;
        Log(state, id, $"Authorized automatic execution of up to {mission.AutoRunTasksRemaining} pending tasks.");
        return "armed";
    }, ct);

    return result switch
    {
        "notfound" => Results.NotFound(new { error = "Mission not found." }),
        "scheduled" => Results.Conflict(new { error = "Manage scheduled missions from Operations." }),
        "ineligible" => Results.Conflict(new { error = "Create a plan with pending tasks first. Retry failed tasks before enabling automatic execution." }),
        "armed" => Results.Ok(new { message = "Automatic research enabled for up to three tasks. Keep Archer running." }),
        _ => Results.Ok(new { message = "Automatic research paused. Any currently running task may finish." })
    };
});

app.MapPost("/api/missions/{id:guid}/run", async Task<IResult> (Guid id, RunMissionRequest request, JsonFileStore store, ArcherAiService ai, CancellationToken ct) =>
{
    if (!ai.IsConfigured) return MissingApiKey();
    if (request.MaxSteps is < 1 or > 3)
        return Results.BadRequest(new { error = "You can run 1–3 steps per request." });

    var started = await store.UpdateAsync(state =>
    {
        var mission = state.Missions.FirstOrDefault(m => m.Id == id);
        if (mission is null) return "notfound";
        if (mission.ResearchScheduleId is not null) return "scheduled";
        if (mission.Status is "Running" or "Archived" || mission.AutoRunEnabled) return "busy";
        if (mission.Tasks.Count == 0) return "unplanned";
        if (!mission.Tasks.Any(t => t.Status == "Pending")) return "nothing";
        mission.Status = "Running";
        mission.UpdatedAtUtc = DateTimeOffset.UtcNow;
        Log(state, id, $"Started a bounded mission run (up to {request.MaxSteps} tasks).");
        return "ok";
    }, ct);
    if (started != "ok")
        return started == "notfound" ? Results.NotFound(new { error = "Mission not found." }) :
            Results.Conflict(new { error = started switch
            {
                "scheduled" => "Manage scheduled missions from Operations.",
                "busy" => "Mission is already running, archived, or automatic execution is armed.",
                "unplanned" => "Create a mission plan first.",
                _ => "No pending tasks. Retry a failed task or create a new mission."
            } });

    var finished = 0;
    string? failure = null;
    try
    {
        for (var step = 0; step < request.MaxSteps; step++)
        {
            ct.ThrowIfCancellationRequested();
            var assignment = await store.UpdateAsync<(Mission mission, MissionTask task)?>(state =>
            {
                var mission = state.Missions.Single(m => m.Id == id);
                var task = mission.Tasks.FirstOrDefault(t => t.Status == "Pending");
                if (task is null) return null;
                task.Status = "Running";
                task.LastError = null;
                Log(state, id, $"Working: {task.Title}");
                return (mission, task);
            }, ct);
            if (assignment is null) break;

            try
            {
                var report = await ai.ExecuteTaskAsync(assignment.Value.mission, assignment.Value.task, ct);
                await store.UpdateAsync(state =>
                {
                    var mission = state.Missions.Single(m => m.Id == id);
                    var task = mission.Tasks.Single(t => t.Id == assignment.Value.task.Id);
                    task.Status = "Completed";
                    task.CompletedAtUtc = DateTimeOffset.UtcNow;
                    mission.Artifacts.Add(new MissionArtifact { TaskId = task.Id, Title = task.Title, Content = report });
                    mission.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    Log(state, id, $"Completed: {task.Title}", "Success");
                    return true;
                }, ct);
                finished++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                failure = error.Message;
                await store.UpdateAsync(state =>
                {
                    var mission = state.Missions.Single(m => m.Id == id);
                    var task = mission.Tasks.Single(t => t.Id == assignment.Value.task.Id);
                    task.Status = "Failed";
                    task.LastError = error.Message;
                    Log(state, id, $"Task failed: {task.Title}", "Warning");
                    return true;
                }, CancellationToken.None);
                break;
            }
        }
    }
    finally
    {
        await store.UpdateAsync(state =>
        {
            var mission = state.Missions.Single(m => m.Id == id);
            foreach (var task in mission.Tasks.Where(t => t.Status == "Running"))
            {
                task.Status = "Pending";
                task.LastError = "Execution stopped before completion; task returned to pending.";
            }
            mission.Status = mission.Tasks.All(t => t.Status == "Completed") ? "Completed" : "Paused";
            mission.UpdatedAtUtc = DateTimeOffset.UtcNow;
            return true;
        }, CancellationToken.None);
    }
    return Results.Ok(new { stepsCompleted = finished, error = failure });
});

app.MapPost("/api/missions/{id:guid}/tasks/{taskId:guid}/retry", async Task<IResult> (Guid id, Guid taskId, JsonFileStore store, CancellationToken ct) =>
{
    var updated = await store.UpdateAsync(state =>
    {
        var mission = state.Missions.FirstOrDefault(m => m.Id == id);
        if (mission is null || mission.ResearchScheduleId is not null || mission.Status == "Running" || mission.Status == "Archived") return false;
        var task = mission.Tasks.FirstOrDefault(t => t.Id == taskId && t.Status == "Failed");
        if (task is null) return false;
        task.Status = "Pending";
        task.LastError = null;
        Log(state, id, $"Queued retry: {task.Title}");
        return true;
    }, ct);
    return updated ? Results.Ok(new { message = "Task queued for retry." }) : Results.Conflict(new { error = "Task cannot be retried." });
});

// Optional billable, no-tools, low-latency WebRTC voice trial.
// This API remains bound ONLY to 127.0.0.1 by app.Run below; never publish
// MissionControl as a remote or cloud endpoint.
app.MapGet("/api/realtime-voice/status",
    (RealtimeVoiceCoordinator voice) => Results.Ok(voice.Status()));
app.MapPost("/api/realtime-voice/call",
    async (HttpContext context, RealtimeVoiceCoordinator voice, CancellationToken ct) =>
        await voice.StartAsync(context, ct));

// Owner-initiated local spoken mission status. This is a read-only mission
// command with a local transcript record: no model call, provider bill,
// mission mutation or client-supplied assistant response is involved.
app.MapPost("/api/voice/mission-list", async Task<IResult> (
    HttpContext context, JsonFileStore store, CancellationToken ct) =>
{
    // Require a non-simple JSON request from the local UI so a third-party
    // web page cannot submit an ordinary cross-origin HTML form to mutate
    // the owner's conversation journal.
    if (!context.Request.HasJsonContentType() ||
        context.Request.ContentLength is > 0)
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    var origin = context.Request.Headers.Origin.ToString();
    if (origin.Length > 0 &&
        origin != "http://127.0.0.1:5087" &&
        origin != "http://localhost:5087")
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(await store.UpdateAsync(
        ArcherVoiceMissionJournal.RecordStatus, ct));
});

app.MapPost("/api/chat", async Task<IResult> (HttpContext context, ChatRequest request, JsonFileStore store, ArcherAiService ai, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    var message = request.Message?.Trim() ?? "";
    if (message.Length is < 1 or > 3000) return Results.BadRequest(new { error = "Message must be 1–3000 characters." });
    try
    {
        var homeLayoutHandled = ConversationHomeLayout.IsLocallyHandled(message);
        var operatorHandled = ConversationOperatorControls.IsRequest(message);
        var draftReviewHandled = ConversationDraftReviewStatus.IsRequest(message);
        var socialMediaHandled = ConversationSocialMedia.IsRequest(message);
        var scheduleHandled = ResearchSchedulePolicy.IsCommand(message);
        if (request.DirectOwnerInput && LocalDevelopmentRequest(context) &&
            (scheduleHandled || socialMediaHandled || homeLayoutHandled || operatorHandled || draftReviewHandled ||
             ConversationAssignments.LooksLikeAssignment(message) ||
             ConversationAssignments.IsStatusRequest(message) ||
             ConversationResearch.LooksLikeResearch(message) || ConversationResearchResults.IsRequest(message)))
        {
            var localAnswer = await store.UpdateAsync(state =>
            {
                var result = scheduleHandled
                    ? ResearchSchedulePolicy.Answer(state, message, DateTimeOffset.UtcNow)
                    : socialMediaHandled
                    ? ConversationSocialMedia.Answer(state, message, ai.IsConfigured, DateTimeOffset.UtcNow)
                    : homeLayoutHandled
                    ? ConversationHomeLayout.Answer(state, message)
                    : operatorHandled
                    ? ConversationOperatorControls.Answer(state, message, ai.IsConfigured, DateTimeOffset.UtcNow)
                    : draftReviewHandled
                    ? ConversationDraftReviewStatus.Answer(state, message)
                    : ConversationResearchResults.IsRequest(message)
                    ? ConversationResearchResults.Answer(state, message, request.VoiceMode)
                    : ConversationAssignments.IsStatusRequest(message)
                    ? ConversationAssignments.Status(state)
                    : ConversationResearch.LooksLikeResearch(message)
                        ? ConversationResearch.Queue(state, message, DateTimeOffset.UtcNow).Answer
                        : ConversationAssignments.Assign(state, message, worker.CanArm, DateTimeOffset.UtcNow).Answer;
                state.Conversation.Add(new ConversationEntry { Role = "user", Content = message });
                state.Conversation.Add(new ConversationEntry { Role = "assistant", Content = result });
                if (state.Conversation.Count > 100) state.Conversation.RemoveRange(0, state.Conversation.Count - 100);
                return result;
            }, ct);
            return Results.Ok(new { answer = localAnswer });
        }
        if (!ai.IsConfigured) return MissingApiKey();
        var snapshot = await store.ReadAsync(state => state, ct);
        var answer = await ai.ChatAsync(message, snapshot, ct, request.VoiceMode);
        await store.UpdateAsync(state =>
        {
            state.Conversation.Add(new ConversationEntry { Role = "user", Content = message });
            state.Conversation.Add(new ConversationEntry { Role = "assistant", Content = answer });
            if (state.Conversation.Count > 100) state.Conversation.RemoveRange(0, state.Conversation.Count - 100);
            return true;
        }, ct);
        return Results.Ok(new { answer });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error) { return Results.Problem(title: "Archer could not respond", detail: error.Message, statusCode: 502); }
});

// Dedicated local companion bridge. Public gateway can reach only this
// narrow, separately keyed contract, never /api/state or admin operations.
app.MapGet("/api/companion/health", (HttpContext context) =>
    CompanionBridge.Authorized(context) ? Results.Ok(new { status = "ok" }) : Results.NotFound());
app.MapGet("/api/companion/overview", async Task<IResult> (HttpContext context, JsonFileStore store, ApiUsageLedger ledger, CancellationToken ct) =>
{
    if (!CompanionBridge.Authorized(context)) return Results.StatusCode(403);
    var now = DateTimeOffset.UtcNow;
    var costs = await TodayCosts(ledger, now, ct);
    return Results.Ok(await store.ReadAsync(s => CompanionBridge.Overview(s,
        OwnerToday.Build(s, now, costs?.EstimatedCostLast24HoursUsd, costs?.UnpricedRequestsLast24Hours)), ct));
});
// Desktop-only read snapshot. The private gateway forwards its authenticated
// overview, never this separate desktop path.
app.MapGet("/api/today", async Task<IResult> (HttpContext context, JsonFileStore store, ApiUsageLedger ledger, CancellationToken ct) =>
{
    if (context.Connection.RemoteIpAddress is not { } peer || !System.Net.IPAddress.IsLoopback(peer) ||
        context.Request.Headers.ContainsKey("Forwarded") || context.Request.Headers.ContainsKey("X-Forwarded-For"))
        return Results.StatusCode(403);
    var now = DateTimeOffset.UtcNow;
    var costs = await TodayCosts(ledger, now, ct);
    return Results.Ok(await store.ReadAsync(s => OwnerToday.Build(s, now,
        costs?.EstimatedCostLast24HoursUsd, costs?.UnpricedRequestsLast24Hours), ct));
});
app.MapPost("/api/companion/review", async Task<IResult> (HttpContext context, CompanionBridge.ReviewRequest request,
    JsonFileStore store, ProjectCiVerifier ci, CancellationToken ct) =>
{
    if (!CompanionBridge.Authorized(context) || !CompanionBridge.ReviewsEnabled || !context.Request.HasJsonContentType() || !request.Confirm)
        return Results.StatusCode(403);
    var snapshot = await store.ReadAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == request.ProjectId);
        var o = p?.Objectives.SingleOrDefault(o => o.Id == request.ObjectiveId);
        var b = s.DevelopmentBatches.SingleOrDefault(b => b.Id == request.BatchId);
        return (Project: p, Batch: b, Candidate: p is null || o is null ? null : CompanionBridge.Reviewable(s, p, o));
    }, ct);
    if (snapshot.Project is not { } project || snapshot.Batch is not { } batch ||
        !CompanionBridge.Matches(snapshot.Candidate, request) || !ProjectGitHubCredentials.IsConfigured(project.Repository))
        return Results.Conflict();
    try
    {
        if (!await ci.ReadyAsync(project, ct) ||
            (await ci.InspectAsync(project, batch.Tasks.Last().Proposal!, ct, requireDraft: true)).Status != "Verified")
            return Results.Conflict();
        SelfDevelopmentReview.Candidate? self = null;
        if (SelfDevelopmentPolicy.IsSelf(project.Repository))
        {
            self = SelfDevelopmentReview.TryCandidate(project, batch);
            if (self is null || self.HeadSha != request.ExpectedHeadSha ||
                !await ci.VerifySelfDiffAsync(project, self, ct)) return Results.Conflict();
        }
        var accepted = await store.UpdateAsync(s => CompanionBridge.ReviewsEnabled &&
            CompanionBridge.AcceptReview(s, project, request, DateTimeOffset.UtcNow, self), ct);
        return accepted ? Results.Ok(new { status = "Accepted" }) : Results.Conflict();
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception) { return Results.Conflict(); }
});
app.MapPost("/api/companion/acknowledge", async Task<IResult> (HttpContext context, CompanionBridge.AcknowledgeRequest request,
    OperatorInboxService inbox, CancellationToken ct) =>
{
    if (!CompanionBridge.Authorized(context) || !context.Request.HasJsonContentType() || !request.Confirm)
        return Results.StatusCode(403);
    if (request.NotificationId == Guid.Empty) return Results.BadRequest();
    // Acknowledge only the recorded alert. Does not resolve its source, accept
    // an objective, incur spending, or grant permission to retry any work.
    return await inbox.MarkAsync(request.NotificationId, true, ct)
        ? Results.Ok(new { status = "Acknowledged" }) : Results.NotFound();
});
app.MapPost("/api/companion/receipt", async Task<IResult> (HttpContext context, CompanionBridge.ReceiptRequest request,
    JsonFileStore store, CancellationToken ct) =>
{
    if (!CompanionBridge.Authorized(context) || !context.Request.HasJsonContentType()) return Results.StatusCode(403);
    if (request.RequestId == Guid.Empty) return Results.BadRequest();
    return Results.Ok(await store.ReadAsync(s => CompanionBridge.Receipt(s, request.RequestId), ct));
});
app.MapPost("/api/companion/message", async Task<IResult> (HttpContext context, CompanionBridge.MessageRequest request,
    JsonFileStore store, ArcherAiService ai, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!CompanionBridge.Authorized(context) || !context.Request.HasJsonContentType()) return Results.StatusCode(403);
    var message = request.Message?.Trim() ?? "";
    if (request.RequestId == Guid.Empty || message.Length is < 1 or > 3000)
        return Results.BadRequest(new { error = "Invalid message." });
    request = request with { Message = message };
    var claim = await store.UpdateAsync(s => CompanionBridge.Reserve(s, request, DateTimeOffset.UtcNow), ct);
    if (!claim.Begin) return Results.Ok(claim.Result);
    try
    {
        // Phone input is authorized by a separately authenticated, enrolled
        // owner gateway. Only the same explicit assignment parser may write.
        var homeLayoutHandled = ConversationHomeLayout.IsLocallyHandled(message);
        var operatorHandled = ConversationOperatorControls.IsRequest(message);
        var draftReviewHandled = ConversationDraftReviewStatus.IsRequest(message);
        var socialMediaHandled = ConversationSocialMedia.IsRequest(message);
        var scheduleHandled = ResearchSchedulePolicy.IsCommand(message);
        if (scheduleHandled || socialMediaHandled || homeLayoutHandled || operatorHandled || draftReviewHandled ||
            ConversationAssignments.LooksLikeAssignment(message) ||
            ConversationAssignments.IsStatusRequest(message) ||
            ConversationResearch.LooksLikeResearch(message) || ConversationResearchResults.IsRequest(message))
        {
            var result = await store.UpdateAsync(s =>
            {
                var answer = scheduleHandled
                    ? ResearchSchedulePolicy.Answer(s, message, DateTimeOffset.UtcNow)
                    : socialMediaHandled
                    ? ConversationSocialMedia.Answer(s, message, ai.IsConfigured, DateTimeOffset.UtcNow)
                    : homeLayoutHandled
                    ? ConversationHomeLayout.Answer(s, message)
                    : operatorHandled
                    ? ConversationOperatorControls.Answer(s, message, ai.IsConfigured, DateTimeOffset.UtcNow)
                    : draftReviewHandled
                    ? ConversationDraftReviewStatus.Answer(s, message)
                    : ConversationResearchResults.IsRequest(message)
                    ? ConversationResearchResults.Answer(s, message, request.VoiceMode)
                    : ConversationAssignments.IsStatusRequest(message)
                    ? ConversationAssignments.Status(s)
                    : ConversationResearch.LooksLikeResearch(message)
                        ? ConversationResearch.Queue(s, message, DateTimeOffset.UtcNow).Answer
                        : ConversationAssignments.Assign(s, message, worker.CanArm, DateTimeOffset.UtcNow).Answer;
                return CompanionBridge.Complete(s, request, answer);
            }, CancellationToken.None);
            return Results.Ok(result);
        }
        if (!ai.IsConfigured) throw new InvalidOperationException("AI unavailable.");
        var snapshot = await store.ReadAsync(s => s, ct);
        var reply = await ai.ChatAsync(message, snapshot, ct, request.VoiceMode);
        return Results.Ok(await store.UpdateAsync(s => CompanionBridge.Complete(s, request, reply), CancellationToken.None));
    }
    catch (Exception)
    {
        // Paid operations might have reached the provider even when the phone
        // disconnects. Record an explicit terminal receipt, never auto-retry.
        await store.UpdateAsync(s =>
        {
            var receipt = s.CompanionReceipts.Single(x => x.Id == request.RequestId);
            if (receipt.Status == "Pending") receipt.Status = "Interrupted";
            return true;
        }, CancellationToken.None);
        return Results.Ok(new CompanionBridge.MessageResult("Interrupted", null));
    }
});

// Owner-local project management and development mission control.
app.MapGet("/api/projects", async (JsonFileStore store, ProjectDevelopmentWorker worker, ArcherAiService ai, CancellationToken ct) =>
    Results.Ok(await store.ReadAsync(s => s.Projects.Select(p => new
    {
        p.Id, p.Name, p.Repository, p.Technology, p.SourceRoots, p.WorkflowFile, p.VerificationJob,
        p.RequiredSteps, p.Priority, p.DailyAttemptLimit, p.Paused, p.AllowNewSourceFiles, p.CumulativeWorkspaces, p.RegressionTestRoots, p.RequireSandbox, selfProject = SelfDevelopmentPolicy.IsSelf(p.Repository), sandboxConfigured = SandboxPolicy.Configured(p), p.Objectives, p.Memory,
        enabled = worker.CanArm(p), setup = ProjectSetupReadiness.Evaluate(p, ai.IsConfigured),
        credentialPrefix = ProjectGitHubCredentials.Prefix(p.Repository),
        attemptsToday = ProjectPolicy.AttemptsToday(s, p.Id, DateTimeOffset.UtcNow)
    }).ToArray(), ct)));

// Owner-local, read-only preflight for the actual default-branch sources.
// This never runs a model, executes repository content, writes to GitHub, or
// enables work. A successful result is not proof that a PR build will pass.
app.MapGet("/api/projects/{id:guid}/verify-source", async Task<IResult> (
    HttpContext context, Guid id, JsonFileStore store, GitHubRepositoryReader reader,
    ProjectCiVerifier ci, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var project = await store.ReadAsync(s => s.Projects.SingleOrDefault(p => p.Id == id), ct);
    if (project is null) return Results.NotFound();
    if (!ProjectPolicy.ValidRepository(project.Repository))
        return Results.BadRequest(new { error = "Invalid registered repository." });
    try
    {
        var snapshot = await reader.ListReviewableFilesAsync(
            "https://github.com/" + project.Repository, ct, fresh: true);
        var eligible = snapshot.Files.Count(file => ProjectPolicy.Eligible(project, file.Path, file.Size));
        var workflowActive = await ci.ReadyAsync(project, ct);
        var ready = !snapshot.Truncated && eligible > 0 && workflowActive;
        return Results.Ok(new {
            status = ready ? "source-readable" : "needs-attention",
            repository = project.Repository,
            branch = snapshot.Branch,
            commitSha = snapshot.SnapshotCommitSha,
            eligibleSourceFiles = eligible,
            sourceTruncated = snapshot.Truncated,
            workflowActive,
            detail = !workflowActive ? "The registered independent CI workflow is not active." :
                snapshot.Truncated ? "GitHub source inventory is truncated." :
                eligible == 0 ? "No editable application files were found within approved roots." :
                "The default-branch source and workflow are reachable. No source was run, coding started, or PR CI verified."
        });
    }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or
                               ArgumentException or System.Text.Json.JsonException)
    {
        // Never include provider errors or credential-bearing request details.
        return Results.Ok(new {
            status = "unavailable",
            detail = "GitHub source could not be verified. Check read permissions, repository allowlist and API limits. No work started."
        });
    }
});

// Owner-local review inbox. Confirms exact registered draft and owner
// GitHub comment identity; no model calls, coding or GitHub writes.
app.MapGet("/api/projects/{id:guid}/batches/{batchId:guid}/owner-feedback", async Task<IResult> (
    HttpContext context, Guid id, Guid batchId, JsonFileStore store,
    ProjectReviewFeedbackReader reader, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var snapshot = await store.ReadAsync(s => (
        Project: s.Projects.SingleOrDefault(p => p.Id == id),
        Batch: s.DevelopmentBatches.SingleOrDefault(b => b.Id == batchId && b.ProjectId == id)), ct);
    if (snapshot.Project is not { } project || snapshot.Batch is not { } batch)
        return Results.NotFound();
    try { return Results.Ok(await reader.LatestAsync(project, batch, ct)); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or
                               ArgumentException or System.Text.Json.JsonException)
    {
        return Results.Ok(new ProjectReviewFeedbackReader.ReviewFeedback(
            "unavailable", null, null, null, null, null,
            "Owner review could not be checked. Verify scoped GitHub read access. No work was started."));
    }
});

// A GitHub comment is never an executable instruction on its own. The local
// owner separately confirms one finite, CI-checked revision of a recorded PR.
app.MapPost("/api/projects/{id:guid}/batches/{batchId:guid}/authorize-owner-revision", async Task<IResult> (
    HttpContext context, Guid id, Guid batchId, OwnerReviewRevisionRequest request,
    JsonFileStore store, ProjectReviewFeedbackReader feedback,
    ProjectCiVerifier ci, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    if (!request.Confirm || !request.AllowAdditiveRegressionTest ||
        request.CommentId <= 0 || !SandboxPolicy.IsHead(request.ExpectedHeadSha))
        return Results.BadRequest(new { error = "Confirm one bounded revision, the matching PR head, and explicit new regression-test authorization." });
    var snapshot = await store.ReadAsync(s => (
        Project: s.Projects.SingleOrDefault(p => p.Id == id),
        Batch: s.DevelopmentBatches.SingleOrDefault(b => b.Id == batchId && b.ProjectId == id)), ct);
    if (snapshot.Project is not { } project || snapshot.Batch is not { } batch)
        return Results.NotFound();
    if (!worker.CanArm(project) || project.Paused)
        return Results.Conflict(new { error = "Project coding prerequisites are no longer authorized." });
    try
    {
        // Fetch and validate the actual GitHub owner comment, not the text
        // supplied by a browser or generated by the model.
        var latest = await feedback.LatestAsync(project, batch, ct);
        if (latest.Status != "review-requested" || latest.CommentId != request.CommentId ||
            latest.HeadSha != request.ExpectedHeadSha || latest.Body is null ||
            batch.Tasks.Last().Proposal is not { } published)
            return Results.Conflict(new { error = "Owner feedback or immutable draft head changed. Refresh review comments." });
        if (!await ci.ReadyAsync(project, ct) ||
            (await ci.InspectAsync(project, published, ct, requireDraft: true)).Status != "Verified")
            return Results.Conflict(new { error = "Independent CI no longer verifies this exact draft head." });
        var saved = await store.UpdateAsync(s => OwnerDraftRevisionPolicy.TryAuthorize(
            s, id, batchId, request.CommentId, latest.Body, request.ExpectedHeadSha,
            request.AllowAdditiveRegressionTest, DateTimeOffset.UtcNow, worker.CanArm), ct);
        return saved
            ? Results.Ok(new { message = "One owner-approved review revision queued for planning on the same draft. Additive regression-test scope approved. No merge or deployment authorized." })
            : Results.Conflict(new { error = "Revision not authorized. Check project quota, owner approval, original PR status and whether this comment was already processed." });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or
                               ArgumentException or System.Text.Json.JsonException)
    {
        return Results.Conflict(new { error = "Owner PR review or exact-head CI check unavailable. No revision authorized." });
    }
});

app.MapPost("/api/projects", async Task<IResult> (HttpContext context, RegisterProjectRequest request,
    JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try
    {
        var project = ProjectPolicy.Register(request);
        var saved = await store.UpdateAsync(s =>
        {
            if (s.Projects.Count >= 20 || s.Projects.Any(p =>
                p.Repository.Equals(project.Repository, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase))) return false;
            s.Projects.Add(project);
            return true;
        }, ct);
        return saved ? Results.Ok(new { id = project.Id, message = "Project registered. Configure scoped credentials and allowlists separately." }) :
            Results.Conflict(new { error = "Duplicate project or project registry full." });
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

// Owner-local self-development status and a protected preset; no paid requests or writes to GitHub.
app.MapGet("/api/self-development", async (JsonFileStore store, CancellationToken ct) =>
    Results.Ok(await store.ReadAsync(s => new
    {
        registered = s.Projects.Any(p => SelfDevelopmentPolicy.IsSelf(p.Repository)),
        enabled = SelfDevelopmentPolicy.Enabled,
        pilotPaths = SelfDevelopmentPolicy.PilotPaths,
        approvedPaths = SelfDevelopmentPolicy.ApprovedPaths,
        findings = SelfDevelopmentReview.Audit(s)
    }, ct)));

app.MapPost("/api/self-development/register", async Task<IResult> (HttpContext context,
    AcceptObjectiveRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context) || !request.Confirm) return Results.StatusCode(403);
    var project = ProjectPolicy.Register(SelfDevelopmentPolicy.Profile());
    var saved = await store.UpdateAsync(s =>
    {
        if (s.Projects.Count >= 20 || s.Projects.Any(p => SelfDevelopmentPolicy.IsSelf(p.Repository) ||
            p.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase))) return false;
        s.Projects.Add(project);
        return true;
    }, ct);
    return saved ? Results.Ok(new { id = project.Id, message = "Protected Archer workspace registered. External opt-in and scoped credentials still required." }) : Results.Conflict();
});

app.MapGet("/api/self-development/candidates/{id:guid}", async Task<IResult> (Guid id,
    JsonFileStore store, ProjectCiVerifier ci, CancellationToken ct) =>
{
    var snapshot = await store.ReadAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => SelfDevelopmentPolicy.IsSelf(p.Repository));
        var b = s.DevelopmentBatches.SingleOrDefault(b => b.Id == id);
        var candidate = p is null || b is null ? null : SelfDevelopmentReview.TryCandidate(p, b);
        return (Project: p, Batch: b, Candidate: candidate);
    }, ct);
    if (snapshot.Project is not { } project || snapshot.Batch is not { } batch || snapshot.Candidate is not { } candidate)
        return Results.Conflict(new { error = "No completed, authorized, immutable self-development candidate is available." });
    if (!ProjectGitHubCredentials.IsConfigured(project.Repository))
        return Results.Conflict(new { error = "Scoped credentials are not configured." });
    try
    {
        if (!await ci.ReadyAsync(project, ct) || (await ci.InspectAsync(project, batch.Tasks.Last().Proposal!, ct, requireDraft: true)).Status != "Verified" ||
            !await ci.VerifySelfDiffAsync(project, candidate, ct))
            return Results.Conflict(new { error = "The exact draft is no longer independently verified." });
        var unchanged = await store.ReadAsync(s =>
        {
            var p = s.Projects.SingleOrDefault(p => p.Id == project.Id);
            var b = s.DevelopmentBatches.SingleOrDefault(b => b.Id == id);
            return p is not null && b is not null &&
                SelfDevelopmentReview.TryCandidate(p, b)?.HeadSha == candidate.HeadSha;
        }, ct);
        if (!unchanged) return Results.Conflict(new { error = "Local candidate changed during verification." });
        return Results.Ok(candidate with { Status = "Draft CI rechecked — owner review required" });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception) { return Results.Conflict(new { error = "Live verification unavailable. No release authorization issued." }); }
});

app.MapPost("/api/projects/{id:guid}/pause", async Task<IResult> (HttpContext context, Guid id,
    ProjectPauseRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var saved = await store.UpdateAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == id);
        if (p is null) return false;
        ConversationOperatorControls.SetPaused(s, p, request.Paused);
        return true;
    }, ct);
    return saved ? Results.Ok(new { message = request.Paused ? "Project paused. In-flight operations may finish." : "Project available; batches remain disarmed." }) : Results.NotFound();
});

app.MapPost("/api/projects/{id:guid}/objectives", async Task<IResult> (HttpContext context, Guid id,
    ProjectObjectiveRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var description = request.Description?.Trim() ?? "";
    var deps = request.DependsOn ?? [];
    if (description.Length is < 15 or > 1000 || deps.Count > 8 || deps.Distinct().Count() != deps.Count)
        return Results.BadRequest(new { error = "Give a bounded objective and up to eight distinct dependencies." });
    var objective = new ProjectObjective { Description = description, DependsOn = deps };
    var saved = await store.UpdateAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == id);
        if (p is null || p.Objectives.Count >= 50 || deps.Any(d => !p.Objectives.Any(o => o.Id == d))) return false;
        p.Objectives.Add(objective);
        return true;
    }, ct);
    return saved ? Results.Ok(new { id = objective.Id, message = "Objective saved; dependencies must be accepted before planning." }) :
        Results.Conflict(new { error = "Invalid project, cross-project dependency, or objective limit." });
});
app.MapPost("/api/projects/{id:guid}/objectives/{objectiveId:guid}/accept", async Task<IResult> (
    HttpContext context, Guid id, Guid objectiveId, AcceptObjectiveRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context) || !request.Confirm) return Results.StatusCode(403);
    var saved = await store.UpdateAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == id);
        var objective = p?.Objectives.SingleOrDefault(o => o.Id == objectiveId);
        if (p is null || objective is null || !ProjectPolicy.ObjectiveReady(p, objective)) return false;
        // Explicit owner acceptance is not evidence of a production deployment.
        // Prevent accepting completed objectives while external writes are underway.
        if (s.DevelopmentBatches.Any(b => b.ProjectId == id && b.ObjectiveId == objectiveId &&
            (b.Armed || b.Tasks.Any(t => t.Status is "Editing" or "Publishing")))) return false;
        if (objective.PlanningState == "Planning") return false;
        objective.DelegatedUntilUtc = null;
        if (objective.Continuous) objective.PlanningState = "Owner accepted";
        objective.AcceptedAtUtc = DateTimeOffset.UtcNow;
        ProjectPolicy.AddMemory(p, "Owner acceptance", objective.Description + " — accepted by owner, not independently verified as deployed.", true);
        return true;
    }, ct);
    return saved ? Results.Ok(new { message = "Objective accepted; dependent objectives may now be planned." }) : Results.Conflict();
});
app.MapPost("/api/projects/{id:guid}/queue-saved", async Task<IResult> (
    HttpContext context, Guid id, QueueObjectivesRequest request, JsonFileStore store, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context) || !request.Confirm) return Results.StatusCode(403);
    if (request.ObjectiveIds is not { Length: >= 1 and <= 3 }) return Results.BadRequest();
    var saved = await store.UpdateAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == id);
        return p is not null && worker.CanArm(p) &&
            ProjectPolicy.QueueSavedObjectives(s, p, request.ObjectiveIds, request.ResumeAfterRestart, DateTimeOffset.UtcNow);
    }, ct);
    return saved ? Results.Ok(new { message = "Saved objectives queued for 24 hours. Each has one planning call and at most two coding attempts; all existing limits apply." }) :
        Results.Conflict(new { error = "Queue not changed. Review selected saved assignments, setup and existing authorizations." });
});
app.MapPost("/api/projects/{id:guid}/objectives/{objectiveId:guid}/delegate", async Task<IResult> (
    HttpContext context, Guid id, Guid objectiveId, DelegateObjectiveRequest request,
    JsonFileStore store, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context) || !request.Confirm) return Results.StatusCode(403);
    if (request.MaxPlanningCycles is < 1 or > ContinuousObjectivePolicy.MaximumCycles ||
        request.MaxCodingAttempts is < 1 or > ContinuousObjectivePolicy.MaximumCodingAttempts ||
        (request.MaxPlanningCycles == 1 && request.MaxCodingAttempts > 6))
        return Results.BadRequest(new { error = "Authorize 1–4 planning cycles and 1–12 total coding attempts (one cycle allows at most six)." });
    var saved = await store.UpdateAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == id);
        var o = p?.Objectives.SingleOrDefault(o => o.Id == objectiveId);
        if (p is null || o is null || !worker.CanArm(p) || o.AcceptedAtUtc is not null ||
            (request.MaxPlanningCycles > 1 && !p.CumulativeWorkspaces) ||
            o.PlanningAttempted || o.PlanningState == "Delegated" && o.DelegatedUntilUtc > DateTimeOffset.UtcNow ||
            s.DevelopmentBatches.Any(b => b.ProjectId == id && b.ObjectiveId == objectiveId))
            return false;
        o.Continuous = request.MaxPlanningCycles > 1;
        o.MaxPlanningCycles = request.MaxPlanningCycles;
        o.MaxCodingAttempts = request.MaxCodingAttempts;
        o.PlanningCyclesUsed = 0;
        o.DelegatedUntilUtc = DateTimeOffset.UtcNow.AddHours(24);
        o.ResumeDelegationAfterRestart = request.ResumeAfterRestart;
        o.PlanningState = "Delegated";
        o.PlanningDetail = $"Owner authorized {o.MaxPlanningCycles} planning calls and at most {o.MaxCodingAttempts} total coding attempts within 24 hours.";
        return true;
    }, ct);
    return saved ? Results.Ok(new { message = "Objective delegated for 24 hours. Archer will plan, draft and reassess within the selected cycle and coding limits." }) :
        Results.Conflict(new { error = "Cannot delegate this objective: check project setup, prior attempts and existing batches." });
});
app.MapPost("/api/projects/{id:guid}/objectives/{objectiveId:guid}/cancel-delegation", async Task<IResult> (
    HttpContext context, Guid id, Guid objectiveId, AcceptObjectiveRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context) || !request.Confirm) return Results.StatusCode(403);
    var saved = await store.UpdateAsync(s =>
    {
        var o = s.Projects.SingleOrDefault(p => p.Id == id)?.Objectives.SingleOrDefault(o => o.Id == objectiveId);
        if (o is null || !(o.PlanningState is "Delegated" or "Planning" or "Reassessment queued" || (o.Continuous && o.PlanningState == "Batch created"))) return false;
        foreach (var b in s.DevelopmentBatches.Where(b => b.ProjectId == id && b.ObjectiveId == objectiveId)) b.Armed = false;
        o.DelegatedUntilUtc = null;
        o.PlanningState = o.PlanningAttempted ? "Blocked" : "Not delegated";
        o.PlanningDetail = "Delegation canceled by owner. Already-started external work may finish, but no subsequent cycle is authorized.";
        return true;
    }, ct);
    return saved ? Results.Ok(new { message = "Delegation canceled." }) : Results.Conflict();
});

app.MapPost("/api/projects/{id:guid}/memory", async Task<IResult> (HttpContext context, Guid id,
    ProjectMemoryRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var content = request.Content?.Trim() ?? "";
    var kind = request.Kind?.Trim() ?? "";
    if (content.Length is < 1 or > 1200 || kind is not ("Owner note" or "Decision" or "Preference" or "Architecture" or "Lesson"))
        return Results.BadRequest(new { error = "Choose a supported memory type and text up to 1200 characters. Never store secrets." });
    var saved = await store.UpdateAsync(s =>
    {
        var p = s.Projects.SingleOrDefault(p => p.Id == id);
        if (p is null) return false;
        ProjectPolicy.AddMemory(p, kind, content, request.ShareWithAi);
        return true;
    }, ct);
    return saved ? Results.Ok(new { message = "Project memory saved." }) : Results.NotFound();
});
app.MapDelete("/api/projects/{id:guid}/memory/{entryId:guid}", async Task<IResult> (
    HttpContext context, Guid id, Guid entryId, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var removed = await store.UpdateAsync(s => s.Projects.SingleOrDefault(p => p.Id == id)?.Memory.RemoveAll(m => m.Id == entryId) > 0, ct);
    return removed ? Results.Ok(new { message = "Local memory entry removed." }) : Results.NotFound();
});

app.MapGet("/api/development/batches", async (JsonFileStore store, ProjectDevelopmentWorker worker, CancellationToken ct) =>
    Results.Ok(await store.ReadAsync(s => new
    {
        enabled = s.Projects.Any(worker.CanArm),
        batches = s.DevelopmentBatches.Select(b => new
        {
            b.Id, b.ProjectId, b.ObjectiveId, b.Cumulative, b.Continuous, b.PlanningCycles, b.WorkspaceHeadSha, b.WorkspaceBranch, b.WorkspacePullRequestNumber, b.Objective, b.Armed, b.ResumeAfterRestart, b.ExpiresAtUtc, b.AttemptsRemaining,
            projectName = s.Projects.SingleOrDefault(p => p.Id == b.ProjectId)?.Name ?? "Unassigned",
            repository = s.Projects.SingleOrDefault(p => p.Id == b.ProjectId)?.Repository ?? "",
            tasks = b.Tasks.Select(t => new { t.Id, t.Instruction, t.Paths, t.NewPaths, t.ContextPaths, t.Status, t.Attempts, t.Detail,
                pullRequestUrl = t.Proposal == null ? null : t.Proposal.PullRequestUrl, t.PriorPullRequests, t.PriorHeadShas, t.Sandbox }).ToArray()
        }).ToArray()
    }, ct)));

app.MapPost("/api/development/batches", async Task<IResult> (HttpContext context,
    DevelopmentPlanRequest request, ProjectDevelopmentWorker worker, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var project = await store.ReadAsync(s => s.Projects.SingleOrDefault(p => p.Id == request.ProjectId), ct);
    if (project is null || !worker.CanArm(project))
        return Results.BadRequest(new { error = "Choose a registered, available project with scoped credentials and allowlists." });
    var objective = request.Objective?.Trim() ?? "";
    if (request.ObjectiveId is { } objectiveId)
    {
        var existing = project.Objectives.SingleOrDefault(o => o.Id == objectiveId);
        if (existing is null || !ProjectPolicy.ObjectiveReady(project, existing) || existing.PlanningState is "Delegated" or "Planning" or "Reassessment queued" || existing.Continuous)
            return Results.Conflict(new { error = "Objective missing, accepted, or dependencies unresolved." });
        objective = existing.Description;
        if (await store.ReadAsync(s => s.DevelopmentBatches.Any(b => b.ProjectId == project.Id &&
            b.ObjectiveId == objectiveId && (b.Armed || b.Tasks.Any(t => t.Status != "Blocked"))), ct))
            return Results.Conflict(new { error = "A batch already exists for this objective." });
    }
    if (!request.Confirm || objective.Length is < 15 or > 1000)
        return Results.BadRequest(new { error = "Confirm one billed planning call with a concrete objective (15–1000 characters)." });
    try
    {
        var batch = await worker.PlanAsync(project, objective, request.ObjectiveId, ct);
        if (!await worker.SavePlanAsync(batch, ct))
            return Results.Conflict(new { error = "Batch could not be saved; check project and objective state." });
        return Results.Ok(new { id = batch.Id, message = "Plan saved, unarmed. Review all proposed tasks before authorizing." });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapPost("/api/development/batches/{id:guid}/arm", async Task<IResult> (HttpContext context,
    Guid id, DevelopmentArmRequest request, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    if (!request.Confirm) return Results.BadRequest(new { error = "Explicit batch authorization required." });
    try
    {
        return await worker.ArmAsync(id, request.ResumeAfterRestart, ct) ? Results.Ok(new { message = "Armed within remaining attempt and time limits." }) :
            Results.Conflict(new { error = "Cannot arm. Check configuration, independent CI, expiration, and other active or blocked batches." });
    }
    catch (Exception) when (!ct.IsCancellationRequested)
    { return Results.Conflict(new { error = "Independent project CI could not be verified. No coding authorized." }); }
});
app.MapPost("/api/development/batches/{id:guid}/pause", async Task<IResult> (HttpContext context,
    Guid id, DevelopmentArmRequest request, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    return await worker.PauseAsync(id, ct) ? Results.Ok(new { message = "Paused; an in-flight operation may finish." }) :
        Results.NotFound();
});

// First-sale handoff: deterministic, inert setup. Explicit delegation and
// research authorization remain separate, including the normal funding guard.
app.MapPost("/api/business/revenue-sprint", async Task<IResult> (HttpContext context,
    PrepareRevenueSprintRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => FirstRevenueSprintPolicy.Prepare(s, request, DateTimeOffset.UtcNow), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

app.MapGet("/api/business/revenue-sprint/readiness", async Task<IResult> (HttpContext context,
    JsonFileStore store, ApiUsageLedger usage, ArcherAiService ai, ProjectDevelopmentWorker worker, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var snapshot = await store.ReadAsync(s =>
    {
        var plan = s.BusinessWorkspace.RevenueSprints.FirstOrDefault();
        var project = plan is null ? s.Projects.FirstOrDefault(GeoShiftConversationSetup.IsGeoShift) :
            s.Projects.FirstOrDefault(p => p.Id == plan.ProjectId && GeoShiftConversationSetup.IsGeoShift(p));
        var objective = project?.Objectives.FirstOrDefault(o => o.Id == plan?.ObjectiveId);
        var mission = s.Missions.FirstOrDefault(m => m.Id == plan?.ResearchMissionId);
        return new
        {
            plan, registered = project is not null,
            setup = project is null ? null : ProjectSetupReadiness.Evaluate(project, ai.IsConfigured),
            workerConfigured = project is not null && worker.CanArm(project),
            objectiveState = objective?.PlanningState,
            researchState = mission?.Status,
            recordedRevenueUsd = plan is null ? null : FirstRevenueSprintPolicy.RecordedRevenue(s, plan, DateTimeOffset.UtcNow)
        };
    }, ct);
    var funding = await usage.FundingStatusAsync(ct);
    return Results.Ok(new { snapshot, funding, note = "Local prerequisites only. Verify live GitHub source and independent CI separately. Recorded revenue is owner-entered, not verified payment settlement. Nothing was authorized." });
});

// Owner-only business configuration; no payment or social provider calls.
app.MapPost("/api/business/cash", async Task<IResult> (HttpContext context, CashEntryRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => BusinessWorkspacePolicy.AddCash(s, request), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapDelete("/api/business/cash/{id:guid}", async Task<IResult> (HttpContext context, Guid id, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    return await store.UpdateAsync(s => s.BusinessWorkspace.CashEntries.RemoveAll(e => e.Id == id) > 0, ct)
        ? Results.Ok(new { removed = true }) : Results.NotFound();
});
app.MapPost("/api/business/development", async Task<IResult> (HttpContext context, DevelopmentRuleRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => BusinessWorkspacePolicy.SaveDevelopment(s, request), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapPost("/api/business/social/budget", async Task<IResult> (HttpContext context, SocialBudgetRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(new { monthlyBudgetUsd = await store.UpdateAsync(s => BusinessWorkspacePolicy.SaveSocialBudget(s, request), ct) }); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapPost("/api/business/social/accounts", async Task<IResult> (HttpContext context, SocialAccountRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => BusinessWorkspacePolicy.SaveSocial(s, request), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapDelete("/api/business/social/accounts/{id:guid}", async Task<IResult> (HttpContext context, Guid id, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try
    {
        return await store.UpdateAsync(s =>
        {
            if (s.ResearchSchedules.Any(x => x.SocialAccountId == id))
                throw new ArgumentException("Remove the account's paused research schedule before deleting the plan.");
            return s.BusinessWorkspace.SocialAccounts.RemoveAll(a => a.Id == id) > 0;
        }, ct) ? Results.Ok(new { removed = true }) : Results.NotFound();
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

app.MapPost("/api/business/social/schedule", async Task<IResult> (HttpContext context,
    MediaScheduleRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => MediaProductionPolicy.Prepare(s, request), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

app.MapPost("/api/business/social/review", async Task<IResult> (HttpContext context,
    MediaReviewRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => MediaProductionPolicy.Review(s, request, DateTimeOffset.UtcNow), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});

// Owner-only recurring public research. Planning a schedule does not arm it.
app.MapPost("/api/research-schedules", async Task<IResult> (HttpContext context, CreateResearchScheduleRequest request, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    try { return Results.Ok(await store.UpdateAsync(s => ResearchSchedulePolicy.Create(s, request), ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapPost("/api/research-schedules/{id:guid}/arm", async Task<IResult> (HttpContext context, Guid id,
    ArmResearchScheduleRequest request, JsonFileStore store, ArcherAiService ai, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    if (!ai.IsConfigured) return MissingApiKey();
    try
    {
        var saved = await store.UpdateAsync(s =>
        {
            var schedule = s.ResearchSchedules.SingleOrDefault(x => x.Id == id);
            if (schedule is null) return false;
            ResearchSchedulePolicy.Arm(s, schedule, request, DateTimeOffset.UtcNow);
            return true;
        }, ct);
        return saved ? Results.Ok(new { message = "Bounded research authorized." }) : Results.NotFound();
    }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapPost("/api/research-schedules/{id:guid}/pause", async Task<IResult> (HttpContext context, Guid id, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var saved = await store.UpdateAsync(s =>
    {
        var schedule = s.ResearchSchedules.SingleOrDefault(x => x.Id == id);
        if (schedule is null) return false;
        ResearchSchedulePolicy.Pause(s, schedule, "Paused by owner", DateTimeOffset.UtcNow);
        return true;
    }, ct);
    return saved ? Results.Ok(new { message = "Paused; an in-flight request may finish." }) : Results.NotFound();
});
app.MapDelete("/api/research-schedules/{id:guid}", async Task<IResult> (HttpContext context, Guid id, JsonFileStore store, CancellationToken ct) =>
{
    if (!LocalDevelopmentRequest(context)) return Results.StatusCode(403);
    var removed = await store.UpdateAsync(s =>
    {
        var schedule = s.ResearchSchedules.SingleOrDefault(x => x.Id == id);
        if (schedule is null || schedule.Enabled || s.Missions.Any(m => m.ResearchScheduleId == id && (m.Status == "Running" || m.AutoRunEnabled))) return false;
        s.ResearchSchedules.Remove(schedule);
        return true;
    }, ct);
    return removed ? Results.Ok(new { message = "Schedule removed; reports retained." }) : Results.Conflict(new { error = "Pause the schedule and let the current run finish first." });
});

app.MapFallbackToFile("index.html");

Console.WriteLine("ARCHER Mission Control V1.13.0 — http://127.0.0.1:5087");
app.Run("http://127.0.0.1:5087");

static IResult MissingApiKey() => Results.BadRequest(new
{
    error = "No API key configured. Set OPENAI_API_KEY in your Windows user environment and restart Archer."
});

static async Task<ApiUsageLedger.BriefingUsage?> TodayCosts(ApiUsageLedger ledger, DateTimeOffset now, CancellationToken ct)
{
    try { return await ledger.BriefingTotalsAsync(now, ct); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception) { return null; } // Unknown is not a fabricated zero; preserve companion access.
}

static void Log(ArcherState state, Guid? missionId, string message, string level = "Info")
{
    state.Activity.Insert(0, new ActivityEntry { MissionId = missionId, Message = message, Level = level });
    if (state.Activity.Count > 250) state.Activity.RemoveRange(250, state.Activity.Count - 250);
}


static bool LocalDevelopmentRequest(HttpContext context)
{
    if (!context.Request.HasJsonContentType() ||
        context.Connection.RemoteIpAddress is not { } peer ||
        !System.Net.IPAddress.IsLoopback(peer)) return false;
    // Never treat forwarded network requests or host headers as authority
    // for mutating owner-only developer operations.
    if (context.Request.Headers.ContainsKey("Forwarded") ||
        context.Request.Headers.ContainsKey("X-Forwarded-For")) return false;
    var origin = context.Request.Headers.Origin.ToString();
    return origin.Length == 0 || origin == "http://127.0.0.1:5087" || origin == "http://localhost:5087";
}

record DesktopVoicePauseRequest(double PauseSeconds);
record OwnerReviewRevisionRequest(bool Confirm, long CommentId, string ExpectedHeadSha, bool AllowAdditiveRegressionTest);


