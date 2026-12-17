using System.Text.Json;
using Archer.MissionControl.Domain;
using Archer.MissionControl.Services;

static void Check(bool condition, string label)
{
    if (!condition) throw new Exception("FAILED: " + label);
    Console.WriteLine("PASS: " + label);
}

var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
var state = new ArcherState();
var existing = new Mission { Title = "Existing mission", Status = "Ready" };
state.Missions.Add(existing);
state.Conversation.Add(new ConversationEntry { Role = "user", Content = "Existing conversation" });

Check(ConversationSocialMedia.IsRequest("Hey Archer, prepare social media business."), "owner command recognized");
Check(!ConversationSocialMedia.IsRequest("Should I start social media research?"), "questions not treated as authorization");
Check(!ConversationSocialMedia.IsRequest("Don't start social media research"), "negative wording not authorization");
Check(!ConversationSocialMedia.IsRequest("Start social media research and publish a post"), "extra actions rejected");
Check(!ConversationSocialMedia.IsRequest("Pause GeoShift development"), "other project commands untouched");
ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(state.Missions.Count == 1, "cannot start missing mission");

ConversationSocialMedia.Answer(state, "prepare social media business", false, now);
var mission = state.Missions[0];
Check(state.Missions.Count == 2 && state.Missions[1] == existing, "existing mission preserved");
Check(state.Conversation.Count == 1, "existing conversation preserved");
Check(mission.Tasks.Count == 3 && mission.Tasks.All(t => t.Status == "Pending"), "three pending launch tasks");
Check(mission.Tasks.Count(t => t.Kind == "research") == 2 && mission.Tasks.Count(t => t.Kind == "analysis") == 1, "research and analysis only");
Check(!mission.AutoRunEnabled && mission.AutoRunTasksRemaining == 0, "preparation is unarmed");
ConversationSocialMedia.Answer(state, "prepare social media business", true, now);
Check(state.Missions.Count == 2, "duplicate preparation harmless");
ConversationSocialMedia.Answer(state, "start social media research", false, now);
Check(!mission.AutoRunEnabled, "missing AI configuration blocks authorization");

ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(mission.AutoRunEnabled && mission.AutoRunTasksRemaining == 3, "explicit bounded authorization");
mission.AutoRunTasksRemaining = 2;
ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(mission.AutoRunTasksRemaining == 2, "duplicate start cannot replenish attempts");
var snapshot = JsonSerializer.Serialize(state);
var status = ConversationSocialMedia.Answer(state, "social media status", true, now);
Check(status.Contains("0 of 3") && status.Contains("not integrated"), "status reports actual progress and limitations");
Check(JsonSerializer.Serialize(state) == snapshot, "status does not change state");

mission.Status = "Running";
ConversationSocialMedia.Answer(state, "pause social media research", true, now);
Check(!mission.AutoRunEnabled && mission.AutoRunTasksRemaining == 0 && mission.Status == "Running", "pause disarms without claiming cancellation");
ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(!mission.AutoRunEnabled, "running request blocks re-arm");
mission.Status = "Paused";
mission.Tasks[0].Status = "Failed";
ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(!mission.AutoRunEnabled, "failed task requires explicit retry");
mission.Tasks[0].Status = "Completed";
ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(mission.AutoRunTasksRemaining == 2, "re-arm limited to remaining tasks");

var restored = JsonSerializer.Deserialize<ArcherState>(JsonSerializer.Serialize(state))!;
Check(restored.Missions.Count == 2 && restored.Missions[0].Id == mission.Id && restored.Conversation.Count == 1, "state round trip preserves existing data");
ConversationSocialMedia.Answer(restored, "prepare social media business", true, now);
Check(restored.Missions.Count == 2, "deduplication survives serialization");
mission.Status = "Completed";
mission.AutoRunEnabled = false;
mission.AutoRunTasksRemaining = 0;
ConversationSocialMedia.Answer(state, "start social media research", true, now);
Check(!mission.AutoRunEnabled, "completed mission cannot restart");

Console.WriteLine("All social media regression checks passed.");


static void Reject(Action action, string label)
{
    try { action(); }
    catch (ArgumentException) { Console.WriteLine("PASS: " + label); return; }
    throw new Exception("FAILED: " + label);
}

var businessState = new ArcherState();
var existingProject = new ManagedProject { Name = "Existing project" };
businessState.Projects.Add(existingProject);
BusinessWorkspacePolicy.SaveDevelopment(businessState,
    new DevelopmentRuleRequest(existingProject.Id, "Monthly", 25m, 5, 3));
Check(existingProject.Priority == 5 && existingProject.DailyAttemptLimit == 3, "development workload changes actual project policy");
Check(businessState.BusinessWorkspace.DevelopmentRules.Single().PriceUsd == 25m, "commercial pricing saved");
Reject(() => BusinessWorkspacePolicy.SaveDevelopment(businessState,
    new DevelopmentRuleRequest(existingProject.Id, "Monthly", 25m, 6, 3)), "invalid priority rejected");
Check(existingProject.Priority == 5, "rejected rule did not change project");
BusinessWorkspacePolicy.AddCash(businessState, new CashEntryRequest("2026-12-17", "Existing project", "Revenue", 100m, "Recorded receipt"));
BusinessWorkspacePolicy.AddCash(businessState, new CashEntryRequest("2026-12-17", "Existing project", "Expense", 20m, "Recorded invoice"));
Check(businessState.BusinessWorkspace.CashEntries.Count == 2, "cash records saved separately");
Reject(() => BusinessWorkspacePolicy.AddCash(businessState,
    new CashEntryRequest("2026-02-30", "Existing project", "Revenue", 100m, "Invalid date")), "invalid date rejected");
Reject(() => BusinessWorkspacePolicy.AddCash(businessState,
    new CashEntryRequest("2026-12-17", "Existing project", "Revenue", -1m, "Invalid amount")), "negative cash entry rejected");
BusinessWorkspacePolicy.SaveSocialBudget(businessState, new SocialBudgetRequest(50m));
var account = BusinessWorkspacePolicy.SaveSocial(businessState, new SocialAccountRequest(null, "Brand A", "YouTube", "", "Engineering", 30m));
Reject(() => BusinessWorkspacePolicy.SaveSocial(businessState,
    new SocialAccountRequest(null, "Brand A", "Instagram", "", "Engineering", 21m)), "combined allocation cannot exceed overall plan");
BusinessWorkspacePolicy.SaveSocial(businessState,
    new SocialAccountRequest(account.Id, "Brand A", "YouTube", "", "Engineering", 20m));
Check(businessState.BusinessWorkspace.SocialAccounts.Count == 1 && businessState.BusinessWorkspace.SocialAccounts[0].MonthlyBudgetUsd == 20m, "account edits replace prior allocation");
Reject(() => BusinessWorkspacePolicy.SaveSocialBudget(businessState, new SocialBudgetRequest(19m)), "cannot lower limit below allocations");
var oldState = JsonSerializer.Deserialize<ArcherState>("{}")!;
Check(oldState.BusinessWorkspace.CashEntries.Count == 0, "older state defaults to empty business records");
var savedBusiness = JsonSerializer.Deserialize<ArcherState>(JsonSerializer.Serialize(businessState))!;
Check(savedBusiness.BusinessWorkspace.SocialAccounts.Single().Id == account.Id && savedBusiness.BusinessWorkspace.CashEntries.Count == 2,
    "business workspace survives serialization");
Console.WriteLine("All business workspace regression checks passed.");

Console.WriteLine("Checking owner-controlled business operations...");
var fundingMonth = RevenueFundingPolicy.Month(now);
var legacyFunding = RevenueFundingPolicy.Evaluate(null, now, 10m, 8m, false, false);
Check(legacyFunding.AvailableUsd == 2m && BusinessOperationsPolicy.BudgetBand(legacyFunding) == "near", "existing owner ceiling preserved; 80% warning");
Check(BusinessOperationsPolicy.RecordBudgetAlert(businessState, legacyFunding, now), "near-limit notice saved");
Check(!BusinessOperationsPolicy.RecordBudgetAlert(businessState, legacyFunding, now), "duplicate notice suppressed");
var blockedFunding = RevenueFundingPolicy.Evaluate(null, now, 10m, 10m, false, false);
Check(blockedFunding.AvailableUsd == 0m && BusinessOperationsPolicy.RecordBudgetAlert(businessState, blockedFunding, now), "exhausted notice distinct from warning");
Check(!BusinessOperationsPolicy.RecordBudgetAlert(businessState, blockedFunding, now), "exhausted notice deduplicated");
Check(RevenueFundingPolicy.Evaluate(null, now, 10m, 0m, true, false).AvailableUsd == 0m, "owner pause overrides allowance");
Reject(() => RevenueFundingPolicy.Confirm(new(fundingMonth, 0, 0, 10, 0, false), now), "funding requires explicit confirmation");
Reject(() => RevenueFundingPolicy.Confirm(new(fundingMonth, 0, 0, 251, 0, true), now), "startup financing capped");
var startupPlan = RevenueFundingPolicy.Confirm(new(fundingMonth, 0, 5, 15, 0, true), now);
Check(RevenueFundingPolicy.Evaluate(startupPlan, now, 20, 2, false, false).AvailableUsd == 8, "startup allowance covers non-AI commitments before AI");
Check(RevenueFundingPolicy.Evaluate(startupPlan, now.AddMonths(1), 20, 0, false, false).AvailableUsd == 0, "confirmed startup authorization never renews silently");
var selfFunded = RevenueFundingPolicy.Confirm(new(fundingMonth, 20, 5, 0, 3, true), now);
Check(RevenueFundingPolicy.Evaluate(selfFunded, now, 100, 0, false, false).AvailableUsd == 11.99m, "revenue-funded mode retains explicit reserve and positive cent");
Check(RevenueFundingPolicy.Evaluate(selfFunded, now, 100, 0, false, true).AvailableUsd == 0, "unknown usage fails closed");
Check(!RevenueFundingPolicy.AllowsUnmeteredExternalSpending, "unmetered provider paths disabled");

// The business-wide ceiling is independent of the API budget and startup financing.
var overallPlan = RevenueFundingPolicy.Confirm(new(fundingMonth, 1000m, 395m, 0m, 0m, true, 500m), now);
var overallNear = RevenueFundingPolicy.Evaluate(overallPlan, now, 200m, 5m, false, false);
Check(overallNear.EffectiveCapUsd == 105m && overallNear.AvailableUsd == 100m &&
    overallNear.OverallCommittedUsd == 400m && overallNear.OverallRemainingUsd == 100m,
    "overall exposure includes non-AI bills and counted AI without treating revenue as extra authorization");
Check(BusinessOperationsPolicy.BudgetBand(overallNear) is null && BusinessOperationsPolicy.OverallBudgetBand(overallNear) == "near",
    "overall 80% alert independent of AI-only warning");
Check(BusinessOperationsPolicy.HasNewBudgetAlert(businessState, overallNear) &&
    BusinessOperationsPolicy.RecordBudgetAlert(businessState, overallNear, now) &&
    !BusinessOperationsPolicy.HasNewBudgetAlert(businessState, overallNear) &&
    !BusinessOperationsPolicy.RecordBudgetAlert(businessState, overallNear, now), "overall warning saved exactly once");
var overallReached = RevenueFundingPolicy.Evaluate(overallPlan, now, 250m, 105m, false, false);
Check(overallReached.AvailableUsd == 0m && overallReached.OverallRemainingUsd == 0m &&
    overallReached.Status == "Overall cost ceiling exhausted", "higher AI ceiling cannot override overall cost ceiling");
Check(BusinessOperationsPolicy.RecordBudgetAlert(businessState, overallReached, now) &&
    businessState.Notifications.Count(n => n.SourceKey.StartsWith("budget:" + fundingMonth + ":overall:")) == 2,
    "overall exhausted alert is distinct from the 80% warning");
var fullStartup = RevenueFundingPolicy.Confirm(new(fundingMonth, 0m, 30m, 500m, 250m, true, 500m), now);
Check(RevenueFundingPolicy.Evaluate(fullStartup, now, 100m, 0m, false, false).AvailableUsd == 100m,
    "explicit overall ceiling permits owner-funded startup up to 500; AI-only ceiling remains smaller");
Reject(() => RevenueFundingPolicy.Confirm(new(fundingMonth, 0m, 0m, 501m, 0m, true, 1000m), now), "startup financing maximum retained");
Reject(() => RevenueFundingPolicy.Confirm(new(fundingMonth, 0m, 0m, 500m, 0m, true, 499m), now), "startup cannot exceed overall ceiling");
Reject(() => RevenueFundingPolicy.Confirm(new(fundingMonth, 0m, 0m, 0m, 0m, true, -1m), now), "negative overall ceiling rejected");
var alreadyOver = RevenueFundingPolicy.Confirm(new(fundingMonth, 1000m, 600m, 0m, 0m, true, 500m), now);
Check(RevenueFundingPolicy.Evaluate(alreadyOver, now, 100m, 0m, false, false).AvailableUsd == 0m, "already committed costs above limit block paid work");
Check(RevenueFundingPolicy.Evaluate(overallPlan, now.AddMonths(1), 250m, 0m, false, false).AvailableUsd == 0m, "overall funding expires at UTC rollover");
var persistedOverall = JsonSerializer.Deserialize<FundingPlan>(JsonSerializer.Serialize(overallPlan))!;
Check(persistedOverall.OverallCostCeilingUsd == 500m, "overall ceiling persisted with plan");
var oldFunding = JsonSerializer.Deserialize<FundingPlan>("{\"Month\":\"2026-12\",\"CollectedRevenueUsd\":0,\"OtherObligationsUsd\":0,\"StartupAllowanceUsd\":10,\"RetainedReserveUsd\":0}")!;
Check(oldFunding.OverallCostCeilingUsd is null, "existing funding files deserialize without additional ceiling");

var mediaSchedule = MediaProductionPolicy.Prepare(businessState, new(account.Id, 24, 4));
Check(mediaSchedule.SocialAccountId == account.Id && !mediaSchedule.Enabled && businessState.Missions.Count == 0, "media preparation is inactive");
Reject(() => MediaProductionPolicy.Prepare(businessState, new(account.Id, 24, 4)), "duplicate account schedule blocked");
Reject(() => BusinessWorkspacePolicy.SaveSocial(businessState, new SocialAccountRequest(account.Id, "Edited brand", "YouTube", "", "Engineering", 20m)), "linked account cannot silently change authorization");
ResearchSchedulePolicy.Arm(businessState, mediaSchedule, new(true, 2, 2, true), now);
ResearchSchedulePolicy.Tick(businessState, now);
var mediaMission = businessState.Missions.Single();
Check(mediaMission.SocialAccountId == account.Id && mediaMission.Tasks.Single().Kind == "research", "scheduled work linked to account, research only");
Reject(() => MediaProductionPolicy.Review(businessState, new(mediaMission.Id, Guid.NewGuid(), "Approved draft"), now), "cannot approve nonexistent or incomplete packet");
mediaMission.Tasks.Single().Status = "Completed";
mediaMission.Status = "Completed";
mediaMission.AutoRunEnabled = false;
var mediaArtifact = new MissionArtifact { TaskId = mediaMission.Tasks.Single().Id, Content = "Synthetic draft only." };
mediaMission.Artifacts.Add(mediaArtifact);
MediaProductionPolicy.Review(businessState, new(mediaMission.Id, mediaArtifact.Id, "Approved draft"), now);
Check(businessState.BusinessWorkspace.MediaReviews.Count == 1 && mediaMission.Artifacts.Count == 1, "editorial review does not publish or alter report");
MediaProductionPolicy.Review(businessState, new(mediaMission.Id, mediaArtifact.Id, "Needs revision"), now);
Check(businessState.BusinessWorkspace.MediaReviews.Single().Decision == "Needs revision", "review revision replaces decision without duplication");
businessState.BriefingPreferences.TimeZoneId = "UTC";
businessState.BriefingPreferences.DailyHourLocal = 8;
Check(BusinessOperationsPolicy.DueDay(businessState, now.AddHours(-5)) is null, "no briefing before selected hour");
var day = BusinessOperationsPolicy.DueDay(businessState, now)!;
Check(BusinessOperationsPolicy.SaveDaily(businessState, day, now, "Synthetic local report"), "daily briefing stored");
Check(!BusinessOperationsPolicy.SaveDaily(businessState, day, now, "Duplicate"), "daily briefing deduplicated");
var restart = JsonSerializer.Deserialize<ArcherState>(JsonSerializer.Serialize(businessState))!;
Check(BusinessOperationsPolicy.DueDay(restart, now) is null &&
    !BusinessOperationsPolicy.RecordBudgetAlert(restart, legacyFunding, now) &&
    restart.BusinessWorkspace.MediaReviews.Count == 1, "briefing, alert dedup and editorial review survive restart");

// Exercise the actual reservation code and its durable file, with no network calls.
var tempData = Path.Combine(Path.GetTempPath(), "archer-cost-test-" + Guid.NewGuid().ToString("N"));
var previousData = Environment.GetEnvironmentVariable("ARCHER_DATA_DIR");
try
{
    Environment.SetEnvironmentVariable("ARCHER_DATA_DIR", tempData);
    var env = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder().Environment;
    var ledger = new ApiUsageLedger(env);
    var currentMonth = RevenueFundingPolicy.Month(DateTimeOffset.UtcNow);
    await ledger.ConfirmFundingAsync(new(currentMonth, 0, 0, 0.01m, 0, true), CancellationToken.None);
    async Task<ApiUsageLedger.SpendReservation?> Reserve()
    {
        try { return await ledger.ReserveAsync("gpt-5-mini", "synthetic", "{}", CancellationToken.None); }
        catch (InvalidOperationException) { return null; }
    }
    var reservations = await Task.WhenAll(Reserve(), Reserve(), Reserve());
    Check(reservations.Count(x => x is not null) == 2, "concurrent reservations cannot exceed owner allowance");
    var reserved = reservations.First(x => x is not null)!;
    await ledger.MarkUnobservedAsync(reserved.Id);
    var afterRestart = new ApiUsageLedger(env);
    var durable = await afterRestart.FundingStatusAsync(CancellationToken.None);
    Check(durable.CountedUsd == 0.01m && durable.AvailableUsd == 0, "ambiguous charge and in-flight reserves survive restart");
    Check(!await afterRestart.CanDispatchPaidWorkAsync(CancellationToken.None), "exhausted allowance prevents worker dispatch");
    await afterRestart.ConfirmFundingAsync(new(currentMonth, 0, 0, 0.02m, 0, true), CancellationToken.None);
    Check((await afterRestart.FundingStatusAsync(CancellationToken.None)).AvailableUsd == 0.01m, "explicit owner extension increases remaining allowance only");
    Check(await afterRestart.CanDispatchPaidWorkAsync(CancellationToken.None), "explicit extension makes dispatch eligible, still subject to real reservation");
    await afterRestart.ConfirmFundingAsync(new(currentMonth, 1000m, 499.98m, 0m, 0m, true, 500m), CancellationToken.None);
    var bounded = new ApiUsageLedger(env);
    var combined = await bounded.FundingStatusAsync(CancellationToken.None);
    Check(combined.OverallCostCeilingUsd == 500m && combined.OverallRemainingUsd == 0.01m && combined.AvailableUsd == 0.01m,
        "persisted ceiling includes old ambiguous and in-flight charges");
    async Task<bool> ReserveCombined()
    {
        try { await bounded.ReserveAsync("gpt-5-mini", "synthetic overall", "{}", CancellationToken.None); return true; }
        catch (InvalidOperationException) { return false; }
    }
    var combinedReservations = await Task.WhenAll(ReserveCombined(), ReserveCombined(), ReserveCombined());
    Check(combinedReservations.Count(x => x) == 2 && !await bounded.CanDispatchPaidWorkAsync(CancellationToken.None),
        "atomic reservation cannot exceed combined cost headroom");
    try
    {
        await bounded.ConfirmFundingAsync(new(currentMonth, 1000m, 0m, 0m, 0m, true), CancellationToken.None);
        throw new Exception("missing overall field should not remove saved ceiling");
    }
    catch (ArgumentException) { }
    Check((await bounded.FundingStatusAsync(CancellationToken.None)).OverallRemainingUsd == 0m, "invalid confirmation leaves committed ceiling intact");
}
finally
{
    Environment.SetEnvironmentVariable("ARCHER_DATA_DIR", previousData);
    if (Directory.Exists(tempData)) Directory.Delete(tempData, true);
}
Console.WriteLine("All owner-controlled operations regression checks passed.");

var sprintState = new ArcherState();
var sprintDeadline = now.AddDays(14).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
Reject(() => FirstRevenueSprintPolicy.Prepare(sprintState, new(sprintDeadline, false), now), "first-sale preparation requires explicit confirmation");
Check(sprintState.Projects.Count == 0 && sprintState.Missions.Count == 0, "rejected sprint is inert");
var sprintPlan = FirstRevenueSprintPolicy.Prepare(sprintState, new(sprintDeadline, true), now);
var sprintProject = sprintState.Projects.Single();
var sprintObjective = sprintProject.Objectives.Single();
var sprintMission = sprintState.Missions.Single();
Check(sprintProject.Repository == GeoShiftConversationSetup.Repository && sprintProject.CumulativeWorkspaces &&
    !sprintProject.AllowNewSourceFiles && sprintProject.RegressionTestRoots.Count == 0,
    "first-sale preset registers exact existing conservative project profile");
Check(sprintPlan.ProjectId == sprintProject.Id && sprintPlan.ObjectiveId == sprintObjective.Id &&
    sprintPlan.ResearchMissionId == sprintMission.Id && sprintObjective.Description.Length <= 1000 &&
    sprintObjective.DelegatedUntilUtc is null && sprintObjective.PlanningState == "Not delegated",
    "coding objective prepared without authority");
Check(!sprintMission.AutoRunEnabled && sprintMission.AutoRunTasksRemaining == 0 && sprintMission.Tasks.Count == 2 &&
    sprintMission.Tasks.All(t => t.Status == "Pending"), "market research queued but not armed");
Check(FirstRevenueSprintPolicy.Prepare(sprintState,new(sprintDeadline,true),now) == sprintPlan &&
    sprintState.Projects.Count == 1 && sprintProject.Objectives.Count == 1 && sprintState.Missions.Count == 1,
    "repeat first-sale preparation is idempotent");
Reject(() => FirstRevenueSprintPolicy.Prepare(sprintState,new(now.AddDays(13).ToString("yyyy-MM-dd"),true),now),
    "overlapping revenue sprint rejected");
Check(FirstRevenueSprintPolicy.RecordedRevenue(sprintState, sprintPlan, now) is null, "missing receipts remain unknown");
BusinessWorkspacePolicy.AddCash(sprintState,new("2026-12-17","GeoShift","Revenue",1m,"Synthetic receipt"));
BusinessWorkspacePolicy.AddCash(sprintState,new("2026-12-18","GeoShift","Revenue",100m,"Synthetic future entry"));
BusinessWorkspacePolicy.AddCash(sprintState,new("2026-12-17","Other","Revenue",500m,"Synthetic unrelated receipt"));
Check(FirstRevenueSprintPolicy.RecordedRevenue(sprintState,sprintPlan,now) == 1m, "only dated GeoShift cash receipts counted");
var existingSprintState = new ArcherState();
var existingProfile = ProjectPolicy.Register(GeoShiftConversationSetup.Profile());
existingProfile.Paused = true;
existingProfile.AllowNewSourceFiles = true;
existingProfile.DailyAttemptLimit = 2;
existingSprintState.Projects.Add(existingProfile);
FirstRevenueSprintPolicy.Prepare(existingSprintState,new(sprintDeadline,true),now);
Check(existingSprintState.Projects.Single() == existingProfile && existingProfile.Paused &&
    existingProfile.AllowNewSourceFiles && existingProfile.DailyAttemptLimit == 2,
    "existing owner project policy preserved exactly");
var conflictSprintState = new ArcherState();
conflictSprintState.Projects.Add(new ManagedProject { Name = "GeoShift", Repository = "other/other" });
Reject(() => FirstRevenueSprintPolicy.Prepare(conflictSprintState,new(sprintDeadline,true),now), "conflicting project rejected");
Check(conflictSprintState.Missions.Count == 0 && conflictSprintState.BusinessWorkspace.RevenueSprints.Count == 0, "conflict creates no work");

var heldState = new ArcherState();
var heldSchedule = ResearchSchedulePolicy.Create(heldState,new("funding hold","Research public customer demand",24,3));
ResearchSchedulePolicy.Arm(heldState, heldSchedule, new(true,2,2,true),now);
Check(!ResearchSchedulePolicy.NeedsTick(heldState,now,allowDispatch:false), "no idle schedule dispatch while budget blocked");
ResearchSchedulePolicy.Tick(heldState,now,allowDispatch:false);
Check(heldState.Missions.Count == 0 && heldSchedule.RunsRemaining == 2, "budget hold does not consume queued research attempt");
ResearchSchedulePolicy.Tick(heldState,now,allowDispatch:true);
Check(heldState.Missions.Count == 1 && heldSchedule.RunsRemaining == 1, "funding restored resumes only authorized work");
ResearchSchedulePolicy.Tick(heldState,now.AddDays(3),allowDispatch:false);
Check(!heldSchedule.Enabled && heldSchedule.RunsRemaining == 0, "authorization still expires while budget blocked");
Console.WriteLine("PASS: first-sale handoff and funding-held scheduler");
