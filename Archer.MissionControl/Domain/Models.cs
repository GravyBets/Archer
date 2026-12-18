namespace Archer.MissionControl.Domain;

public sealed class ArcherState
{
    public BusinessWorkspace BusinessWorkspace { get; set; } = new();
    public List<Mission> Missions { get; set; } = [];
    public List<ResearchSchedule> ResearchSchedules { get; set; } = [];
    public List<ActivityEntry> Activity { get; set; } = [];
    public List<ConversationEntry> Conversation { get; set; } = [];
    // Owner-chosen, reversible home presentation. No code or microphone permissions.
    public string HomeLayout { get; set; } = "centered";
    public List<CompanionReceipt> CompanionReceipts { get; set; } = [];
    // A single, optional presence snapshot; no location/activity history.
    public OwnerPresence? Presence { get; set; }
    public List<WebsiteMonitor> WebsiteMonitors { get; set; } = [];
    public List<WebsiteIncident> WebsiteIncidents { get; set; } = [];
    // Reviewable coding drafts are local until explicitly approved for publication.
    public List<CodeProposal> CodeProposals { get; set; } = [];
    public List<DevelopmentBatch> DevelopmentBatches { get; set; } = [];
    public List<ManagedProject> Projects { get; set; } = [];
    public CommunicationPreferences CommunicationPreferences { get; set; } = new();
    public List<CommunicationAttempt> CommunicationAttempts { get; set; } = [];
    // Persistent source-grounded local inbox. Not phone notifications or an APNs delivery queue.
    public List<OperatorNotification> Notifications { get; set; } = [];
    // Notification routing preferences are preview-only until real delivery is explicitly configured.
    public BriefingPreferences BriefingPreferences { get; set; } = new();
}

// Owner-managed USD cash records and business rules. No external billing or
// publishing authority is granted by saving a planning value.
public sealed class BusinessWorkspace
{
    public List<BusinessCashEntry> CashEntries { get; set; } = [];
    public List<DevelopmentCommercialRule> DevelopmentRules { get; set; } = [];
    public List<SocialAccountPlan> SocialAccounts { get; set; } = [];
    public List<MediaDraftReview> MediaReviews { get; set; } = [];
    public List<DailyBusinessReport> DailyReports { get; set; } = [];
    public List<RevenueSprintPlan> RevenueSprints { get; set; } = [];
    public List<string> BudgetAlertKeys { get; set; } = [];
    public decimal SocialMonthlyBudgetUsd { get; set; }
}

public sealed record RevenueSprintPlan(string Deadline, DateTimeOffset PreparedAtUtc, Guid ProjectId,
    Guid ObjectiveId, Guid ResearchMissionId);

public sealed record BusinessCashEntry(Guid Id, string Date, string Business, string Kind, decimal AmountUsd, string Note);
public sealed record DevelopmentCommercialRule(Guid ProjectId, string PricingModel, decimal PriceUsd);
public sealed record SocialAccountPlan(Guid Id, string Brand, string Platform, string Handle, string Niche, decimal MonthlyBudgetUsd);

public sealed record MediaDraftReview(Guid AccountId, Guid MissionId, Guid ArtifactId, string Decision, DateTimeOffset ReviewedAtUtc);
public sealed record DailyBusinessReport(string LocalDay, DateTimeOffset GeneratedAtUtc, string Text);

public sealed class ResearchSchedule
{
    public Guid? SocialAccountId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Objective { get; set; } = "";
    public int IntervalHours { get; set; } = 24;
    public int Priority { get; set; } = 3;
    public bool Enabled { get; set; }
    public bool ResumeAfterRestart { get; set; }
    public int RunsRemaining { get; set; }
    public DateTimeOffset? AuthorizedUntilUtc { get; set; }
    public DateTimeOffset? NextDueUtc { get; set; }
    public Guid? LastMissionId { get; set; }
    public string Status { get; set; } = "Not authorized";
}

public sealed class Mission
{
    public Guid? ResearchScheduleId { get; set; }
    public Guid? SocialAccountId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Objective { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Status { get; set; } = "New";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    // Explicitly authorized, limited to three attempts at a time; reset on restart.
    public bool AutoRunEnabled { get; set; } = false;
    public int AutoRunTasksRemaining { get; set; } = 0;
    public List<MissionTask> Tasks { get; set; } = [];
    public List<MissionArtifact> Artifacts { get; set; } = [];
}

public sealed class MissionTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "research";
    public string Status { get; set; } = "Pending";
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class MissionArtifact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskId { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ActivityEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? MissionId { get; set; }
    public string Message { get; set; } = "";
    public string Level { get; set; } = "Info";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ConversationEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CompanionReceipt
{
    public Guid Id { get; set; }
    public string Digest { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public string? Answer { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed record CreateMissionRequest(string? Title, string? Objective);
public sealed record ChatRequest(string? Message, bool VoiceMode = false, bool DirectOwnerInput = false);
public sealed record RunMissionRequest(int MaxSteps = 1);

public sealed class PlanDraft
{
    public string Summary { get; set; } = "";
    public List<PlanTaskDraft> Tasks { get; set; } = [];
}

public sealed class PlanTaskDraft
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "research";
}

public sealed record SetAutoRunRequest(bool Enabled);

// Explicit source selections for read-only Developer Workspace previews.
public sealed record ReadSourceFilesRequest(string? Repository, List<string>? Paths);

public sealed class OwnerPresence
{
    public string Activity { get; set; } = "Available";
    public string PlaceLabel { get; set; } = "";
    // One-time, approximate location only (~1 km, no route history).
    public double? ApproxLatitude { get; set; }
    public double? ApproxLongitude { get; set; }
    public bool ShareWithAi { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAtUtc { get; set; } = DateTimeOffset.UtcNow.AddHours(1);
}

public sealed record UpdatePresenceRequest(
    string? Activity, string? PlaceLabel, int DurationMinutes, bool ShareWithAi,
    double? Latitude, double? Longitude);

public sealed class WebsiteMonitor
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = false;
    public string Status { get; set; } = "Not monitored";
    public int ConsecutiveFailures { get; set; }
    public int? LastHttpStatus { get; set; }
    public long? LastLatencyMs { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? LastCheckedAtUtc { get; set; }
}

public sealed class WebsiteIncident
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WebsiteMonitorId { get; set; }
    public string WebsiteName { get; set; } = "";
    public string Kind { get; set; } = "Outage";
    public string Message { get; set; } = "";
    public DateTimeOffset OccurredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcknowledgedAtUtc { get; set; }
}

public sealed record CreateWebsiteMonitorRequest(string? Name, string? Url);
public sealed record SetWebsiteMonitorEnabledRequest(bool Enabled);

public sealed class BriefingPreferences
{
    // Local time for the eventual DAILY briefing. No scheduler or phone delivery yet.
    public string TimeZoneId { get; set; } = "America/Chicago";
    public int DailyHourLocal { get; set; } = 8;
    public int QuietStartHourLocal { get; set; } = 22;
    public int QuietEndHourLocal { get; set; } = 7;
    // Policy preview only; DOES NOT activate outbound calls.
    public bool CriticalOverrideQuietHours { get; set; } = false;
}

public sealed record UpdateBriefingPreferencesRequest(
    string? TimeZoneId, int DailyHourLocal, int QuietStartHourLocal,
    int QuietEndHourLocal, bool CriticalOverrideQuietHours);

public sealed class CodeProposal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Repository { get; set; } = "";
    public string BaseBranch { get; set; } = "";
    public string? BaseTreeSha { get; set; }
    public string? OriginalBaseCommitSha { get; set; }
    public bool WorkspaceDraft { get; set; }
    public string? WorkspaceParentSha { get; set; }
    public string? WorkspaceBranch { get; set; }
    public int? WorkspacePullRequestNumber { get; set; }
    public string Title { get; set; } = "";
    public string Request { get; set; } = "";
    public string Summary { get; set; } = "";
    public string TestRecommendations { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public string? PullRequestUrl { get; set; }
    public string? BranchName { get; set; }
    public string? PublishedHeadSha { get; set; }
    public int? PullRequestNumber { get; set; }
    public List<CodeProposalFile> Files { get; set; } = [];
}

public sealed class CodeProposalFile
{
    public string Path { get; set; } = "";
    public string ExpectedBlobSha { get; set; } = "";
    public bool IsNew { get; set; }
    public bool IsRegressionTest { get; set; }
    public string OriginalContent { get; set; } = "";
    public string ProposedContent { get; set; } = "";
}

public sealed record DraftCodeRequest(string? Repository, List<string>? Paths, string? Instruction);
public sealed record PublishCodeRequest(bool Confirm);

public sealed class CommunicationPreferences
{
    // Disabled by default. Opt in only after Twilio credentials and recipient are verified.
    public bool DailySmsEnabled { get; set; }
    public bool UrgentCallsEnabled { get; set; }
}

public sealed class CommunicationAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "";
    public string Channel { get; set; } = "";
    public string DeduplicationKey { get; set; } = "";
    public string Status { get; set; } = "Reserved";
    public string? ProviderReference { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record UpdateCommunicationPreferencesRequest(
    bool DailySmsEnabled, bool UrgentCallsEnabled, bool ConfirmCharges);
public sealed record ConfirmCommunicationRequest(bool Confirm);
public sealed record MobilePresenceRequest(
    string? Activity, string? PlaceLabel, int DurationMinutes, bool ShareWithAi);

public sealed class OperatorNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    // Stable dedup key comes from Archer-owned incident/task IDs, not user content.
    public string SourceKey { get; set; } = "";
    public string Category { get; set; } = "Mission";
    public string Priority { get; set; } = "Attention";
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public DateTimeOffset OccurredAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReadAtUtc { get; set; }
    public DateTimeOffset? AcknowledgedAtUtc { get; set; }
    public DateTimeOffset? ResolvedAtUtc { get; set; }
    public Guid? MissionId { get; set; }
    public Guid? WebsiteMonitorId { get; set; }
}

public sealed class DevelopmentBatch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid? ObjectiveId { get; set; }
    public bool Cumulative { get; set; }
    public bool Continuous { get; set; }
    public int PlanningCycles { get; set; } = 1;
    public string? WorkspaceBranch { get; set; }
    public string? WorkspaceHeadSha { get; set; }
    public int? WorkspacePullRequestNumber { get; set; }
    public string? WorkspaceBaseBranch { get; set; }
    public string? WorkspaceOriginalBaseCommitSha { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Objective { get; set; } = "";
    public bool Armed { get; set; }
    public bool ResumeAfterRestart { get; set; }
    public DateTimeOffset? ExpiresAtUtc { get; set; }
    public int AttemptsRemaining { get; set; }
    // Original, owner-verified GitHub comment identities used to authorize
    // bounded amendments. Never automatically replay the same review.
    public List<long> ReviewCommentIds { get; set; } = [];
    // CI status is NOT deliverable acceptance. Explicit structural evidence
    // must be checked on the exact recorded workspace before review-ready.
    // Older saved batches remain "Not assessed" instead of gaining false proof.
    public string DeliverableStatus { get; set; } = "Not assessed";
    public string? DeliverableDetail { get; set; }
    public List<DevelopmentTask> Tasks { get; set; } = [];
}
public sealed class DevelopmentTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Instruction { get; set; } = "";
    public List<string> Paths { get; set; } = [];
    public List<string> NewPaths { get; set; } = [];
    public List<string> ContextPaths { get; set; } = [];
    public string Status { get; set; } = "Queued";
    public int Attempts { get; set; }
    public List<DateTimeOffset> AttemptedAtUtc { get; set; } = [];
    public string? Detail { get; set; }
    public DateTimeOffset? SubmittedAtUtc { get; set; }
    public SandboxEvidence? Sandbox { get; set; }
    public CodeProposal? Proposal { get; set; }
    public List<string> PriorPullRequests { get; set; } = [];
    public List<string> PriorHeadShas { get; set; } = [];
}
public sealed record DevelopmentPlanRequest(string? Objective, bool Confirm, Guid ProjectId = default, Guid? ObjectiveId = null);
public sealed record DevelopmentArmRequest(bool Confirm, bool ResumeAfterRestart = false);

public sealed class ManagedProject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Repository { get; set; } = "";
    public string Technology { get; set; } = "";
    public List<string> SourceRoots { get; set; } = [];
    public string WorkflowFile { get; set; } = "";
    public string VerificationJob { get; set; } = "";
    public List<string> RequiredSteps { get; set; } = [];
    public int Priority { get; set; } = 3;
    public int DailyAttemptLimit { get; set; } = 6;
    public bool Paused { get; set; }
    public bool AllowNewSourceFiles { get; set; }
    public bool CumulativeWorkspaces { get; set; }
    public bool RequireSandbox { get; set; }
    public List<string> RegressionTestRoots { get; set; } = [];
    public List<ProjectObjective> Objectives { get; set; } = [];
    public List<ProjectMemoryEntry> Memory { get; set; } = [];
}
public sealed class ProjectObjective
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Description { get; set; } = "";
    public List<Guid> DependsOn { get; set; } = [];
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcceptedAtUtc { get; set; }
    public DateTimeOffset? DelegatedUntilUtc { get; set; }
    public bool ResumeDelegationAfterRestart { get; set; }
    public bool PlanningAttempted { get; set; }
    public int MaxPlanningCycles { get; set; } = 1;
    public int MaxCodingAttempts { get; set; } = 6;
    public int PlanningCyclesUsed { get; set; }
    public bool Continuous { get; set; }
    public string PlanningState { get; set; } = "Not delegated";
    public string? PlanningDetail { get; set; }
    // Last locally materialized review/blocker event; survives inbox pruning and restart.
    public string? LastOwnerNoticeKey { get; set; }
}
public sealed class ProjectMemoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Kind { get; set; } = "Owner note";
    public string Content { get; set; } = "";
    public bool ShareWithAi { get; set; }
}
public sealed record RegisterProjectRequest(string? Name, string? Repository, string? Technology,
    List<string>? SourceRoots, string? WorkflowFile, string? VerificationJob, List<string>? RequiredSteps,
    int Priority = 3, int DailyAttemptLimit = 6, bool AllowNewSourceFiles = false, bool CumulativeWorkspaces = false, List<string>? RegressionTestRoots = null, bool RequireSandbox = false);
public sealed record ProjectPauseRequest(bool Paused);
public sealed record ProjectObjectiveRequest(string? Description, List<Guid>? DependsOn);
public sealed record ProjectMemoryRequest(string? Kind, string? Content, bool ShareWithAi);
public sealed record AcceptObjectiveRequest(bool Confirm);

public sealed class ProjectPlanDraft
{
    public string Disposition { get; set; } = "continue";
    public string Summary { get; set; } = "";
    public List<ProjectPlanTaskDraft> Tasks { get; set; } = [];
}
public sealed class ProjectPlanTaskDraft
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Paths { get; set; } = [];
    public List<string> NewPaths { get; set; } = [];
    public List<string> ContextPaths { get; set; } = [];
}

public sealed record QueueObjectivesRequest(Guid[]? ObjectiveIds, bool Confirm, bool ResumeAfterRestart = false);
public sealed record DelegateObjectiveRequest(bool Confirm, bool ResumeAfterRestart = false, int MaxPlanningCycles = 1, int MaxCodingAttempts = 6);

public sealed class SandboxEvidence
{
    public string HeadSha { get; set; } = "";
    public string ImageId { get; set; } = "";
    public string Status { get; set; } = "Not run";
    public string Detail { get; set; } = "";
    public DateTimeOffset RecordedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

