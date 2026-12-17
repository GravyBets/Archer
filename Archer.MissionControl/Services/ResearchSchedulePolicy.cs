using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

public sealed record CreateResearchScheduleRequest(string? Name, string? Objective, int IntervalHours, int Priority);
public sealed record ArmResearchScheduleRequest(bool Confirm, int Runs, int AuthorizationDays, bool ResumeAfterRestart);

/// <summary>
/// Single-process durable, owner-authorized research dispatch. Each run is
/// one existing budget-checked mission task. No model-generated authorization,
/// automatic retry, catch-up burst, posting, development or external actions.
/// </summary>
public static class ResearchSchedulePolicy
{
    public static ResearchSchedule Create(ArcherState state, CreateResearchScheduleRequest request)
    {
        var name = (request.Name ?? "").Trim();
        var objective = (request.Objective ?? "").Trim();
        if (name.Length is < 3 or > 80 || objective.Length is < 15 or > 1000 ||
            name.Any(char.IsControl) || objective.Any(char.IsControl) ||
            request.IntervalHours is not (1 or 6 or 12 or 24) || request.Priority is < 1 or > 5)
            throw new ArgumentException("Enter a name, a public research objective, a supported interval and priority 1–5.");
        if (state.ResearchSchedules.Count >= 20 || state.ResearchSchedules.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Schedule name already exists or the 20-schedule limit was reached.");
        var schedule = new ResearchSchedule { Name = name, Objective = objective, IntervalHours = request.IntervalHours, Priority = request.Priority };
        state.ResearchSchedules.Add(schedule);
        return schedule;
    }

    public static void Arm(ArcherState state, ResearchSchedule schedule, ArmResearchScheduleRequest request, DateTimeOffset now)
    {
        if (!HasValidAccount(state, schedule)) throw new ArgumentException("Media account plan no longer exists.");
        if (!request.Confirm || request.Runs is < 1 or > 28 || request.AuthorizationDays is < 1 or > 7)
            throw new ArgumentException("Explicitly authorize 1–28 attempts over 1–7 days.");
        if (schedule.Enabled || state.Missions.Any(m => m.ResearchScheduleId == schedule.Id && (m.Status == "Running" || m.AutoRunEnabled)))
            throw new ArgumentException("Pause the existing authorization and let any running request finish first.");
        schedule.Enabled = true;
        schedule.ResumeAfterRestart = request.ResumeAfterRestart;
        schedule.RunsRemaining = request.Runs;
        schedule.AuthorizedUntilUtc = now.AddDays(request.AuthorizationDays);
        schedule.NextDueUtc = now;
        schedule.LastMissionId = null; // new explicit authorization; old missions remain history
        schedule.Status = "Ready";
        Record(state, null, "Authorized recurring research: " + schedule.Name, now);
    }

    public static void Pause(ArcherState state, ResearchSchedule schedule, string reason, DateTimeOffset now)
    {
        schedule.Enabled = false;
        schedule.RunsRemaining = 0;
        schedule.NextDueUtc = null;
        schedule.Status = reason;
        foreach (var mission in state.Missions.Where(m => m.ResearchScheduleId == schedule.Id))
        {
            mission.AutoRunEnabled = false;
            mission.AutoRunTasksRemaining = 0;
            if (mission.Status == "Ready") mission.Status = "Paused";
        }
        Record(state, schedule.LastMissionId, schedule.Name + ": " + reason, now);
    }

    private static Mission? Last(ArcherState state, ResearchSchedule schedule) =>
        state.Missions.FirstOrDefault(m => m.Id == schedule.LastMissionId && m.ResearchScheduleId == schedule.Id);

    public static bool CanClaim(ArcherState state, Mission mission, DateTimeOffset now)
    {
        if (mission.ResearchScheduleId is null) return true;
        var schedule = state.ResearchSchedules.FirstOrDefault(s => s.Id == mission.ResearchScheduleId);
        return schedule is { Enabled: true } && HasValidAccount(state, schedule) && schedule.AuthorizedUntilUtc > now &&
            schedule.LastMissionId == mission.Id && mission.AutoRunTasksRemaining == 1 && mission.Tasks.Count == 1 &&
            mission.Tasks[0].Kind == "research" && mission.Tasks[0].Status == "Pending";
    }

    private static bool HasValidAccount(ArcherState state, ResearchSchedule schedule) =>
        schedule.SocialAccountId is null || state.BusinessWorkspace.SocialAccounts.Any(a => a.Id == schedule.SocialAccountId);

    public static bool NeedsTick(ArcherState state, DateTimeOffset now, bool allowDispatch = true) =>
        state.ResearchSchedules.Any(s =>
        {
            if (!s.Enabled) return false;
            if (!HasValidAccount(state, s)) return true;
            if (s.AuthorizedUntilUtc is null || s.AuthorizedUntilUtc <= now) return true;
            var last = Last(state, s);
            if (s.LastMissionId is not null && last is null) return true;
            if (last is not null && (last.Status is "Paused" or "Archived" ||
                last.Tasks.Any(t => t.Status == "Failed") || (last.Status == "Ready" && !last.AutoRunEnabled))) return true;
            return (last is null || last.Status == "Completed") &&
                (s.RunsRemaining <= 0 || (allowDispatch && s.NextDueUtc <= now));
        });

    // Called under the same store lock as the existing mission claim.
    public static void Tick(ArcherState state, DateTimeOffset now, bool allowDispatch = true)
    {
        foreach (var schedule in state.ResearchSchedules.Where(s => s.Enabled).ToArray())
        {
            if (!HasValidAccount(state, schedule))
            { Pause(state, schedule, "Account plan missing; review required", now); continue; }
            if (schedule.AuthorizedUntilUtc <= now || schedule.AuthorizedUntilUtc is null)
            { Pause(state, schedule, "Authorization expired", now); continue; }
            var last = Last(state, schedule);
            if (schedule.LastMissionId is not null && last is null)
            { Pause(state, schedule, "Missing run history; review required", now); continue; }
            if (last is not null && (last.Tasks.Any(t => t.Status == "Failed") || last.Status is "Paused" or "Archived" || (last.Status == "Ready" && !last.AutoRunEnabled)))
            { Pause(state, schedule, "Run stopped; review required", now); continue; }
            if (last is not null && last.Status != "Completed") continue;
            if (schedule.RunsRemaining <= 0)
            { Pause(state, schedule, "Authorized attempts exhausted", now); }
        }
        if (!allowDispatch) return; // keep expiry/recovery checks, defer new attempts until funding is available
        // At most one queued scheduled task globally, even after prolonged downtime.
        if (state.Missions.Any(m => m.ResearchScheduleId != null && (m.AutoRunEnabled || m.Status == "Running"))) return;
        var due = state.ResearchSchedules.Where(s => s.Enabled && s.RunsRemaining > 0 && s.NextDueUtc <= now &&
                (s.LastMissionId is null || Last(state, s)?.Status == "Completed"))
            .OrderByDescending(s => s.Priority).ThenBy(s => s.NextDueUtc).ThenBy(s => s.Id).FirstOrDefault();
        if (due is null) return;
        if (state.Missions.Count >= 200)
        { Pause(state, due, "Mission history at capacity; review required", now); return; }

        var mission = new Mission
        {
            ResearchScheduleId = due.Id,
            SocialAccountId = due.SocialAccountId,
            Title = "Scheduled: " + due.Name,
            Objective = due.Objective,
            Summary = "Owner-authorized recurring public research",
            Status = "Ready", CreatedAtUtc = now, UpdatedAtUtc = now,
            AutoRunEnabled = true, AutoRunTasksRemaining = 1,
            Tasks = [new MissionTask { Title = "Research and report", Kind = "research",
                Description = "Research the owner-defined objective using public sources. Cite dated evidence, distinguish uncertainty, and provide recommendations only. Do not publish, contact, purchase, modify code or authorize work." }]
        };
        due.RunsRemaining--; // reserve attempt before dispatch; no refund on failure
        due.LastMissionId = mission.Id;
        due.NextDueUtc = now.AddHours(due.IntervalHours); // no backlog replay
        due.Status = "Run queued";
        state.Missions.Insert(0, mission);
        Record(state, mission.Id, "Scheduled research queued: " + due.Name, now);
    }

    // Runs before ordinary startup recovery. Never replay an uncertain request.
    public static void Recover(ArcherState state, DateTimeOffset now)
    {
        foreach (var schedule in state.ResearchSchedules)
        {
            var last = Last(state, schedule);
            if (last is not null && (last.Status == "Running" || last.Tasks.Any(t => t.Status == "Running")))
            {
                foreach (var task in last.Tasks.Where(t => t.Status == "Running"))
                { task.Status = "Failed"; task.LastError = "Interrupted scheduled request; no automatic retry."; }
                last.Status = "Paused";
                Pause(state, schedule, "Interrupted run; review required", now);
            }
            else if (schedule.Enabled && (!schedule.ResumeAfterRestart || schedule.AuthorizedUntilUtc <= now || schedule.AuthorizedUntilUtc is null))
                Pause(state, schedule, "Restart or expiry; new authorization required", now);
            else if (schedule.Enabled && last is not null && last.Status != "Completed" &&
                (last.Status != "Ready" || !last.AutoRunEnabled || !CanClaim(state, last, now)))
                Pause(state, schedule, "Uncertain queued run; review required", now);
        }
        // Orphaned or superseded scheduled missions never retain automatic authority.
        foreach (var mission in state.Missions.Where(m => m.ResearchScheduleId != null && !CanClaim(state, m, now)))
        {
            mission.AutoRunEnabled = false;
            mission.AutoRunTasksRemaining = 0;
            foreach (var task in mission.Tasks.Where(t => t.Status == "Running"))
            { task.Status = "Failed"; task.LastError = "Interrupted or orphaned scheduled request; no automatic retry."; }
            if (mission.Status is "Ready" or "Running") mission.Status = "Paused";
        }
    }

    private static string Command(string input) =>
        System.Text.RegularExpressions.Regex.Replace(input.Trim(), @"^(?:hey\s+)?archer[,!:]?\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .TrimEnd('.', '!', '?').ToLowerInvariant();

    public static bool IsCommand(string input) => Command(input) is "scheduled research status" or "pause all scheduled research";

    public static string Answer(ArcherState state, string input, DateTimeOffset now)
    {
        if (Command(input) == "pause all scheduled research")
        {
            var enabled = state.ResearchSchedules.Where(s => s.Enabled).ToArray();
            foreach (var schedule in enabled) Pause(state, schedule, "Paused by owner", now);
            return $"Paused {enabled.Length} research schedule(s). A request already running may finish. No further automatic runs are authorized.";
        }
        if (Command(input) != "scheduled research status") return "No recognized schedule command.";
        if (state.ResearchSchedules.Count == 0) return "No recurring research schedules have been prepared. Configure one in Operations.";
        return string.Join("\n", state.ResearchSchedules.Select(s => $"{s.Name}: {s.Status}, {s.RunsRemaining} attempts left.")) +
            "\nThese are saved local records; no posting or external actions are authorized.";
    }

    private static void Record(ArcherState state, Guid? missionId, string message, DateTimeOffset now)
    {
        state.Activity.Insert(0, new ActivityEntry { MissionId = missionId, Message = message, CreatedAtUtc = now });
        if (state.Activity.Count > 250) state.Activity.RemoveRange(250, state.Activity.Count - 250);
    }
}
