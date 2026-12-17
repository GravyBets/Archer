using Archer.MissionControl.Domain;
using Archer.MissionControl.Services;

internal static class ResearchScheduleChecks
{
    public static void Run()
    {
        var now = DateTimeOffset.Parse("2026-12-17T12:00:00Z");
        var state = new ArcherState();
        var low = ResearchSchedulePolicy.Create(state, new("Market watch", "Research public competitor pricing and demand.", 24, 2));
        var high = ResearchSchedulePolicy.Create(state, new("Trend watch", "Research current public social media trends.", 6, 5));
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Scheduler: " + label);
            Console.WriteLine("PASS: scheduler " + label);
        }
        ResearchSchedulePolicy.Tick(state, now);
        Check(state.Missions.Count == 0, "prepared schedules are inert");
        ResearchSchedulePolicy.Arm(state, low, new(true, 2, 7, false), now);
        ResearchSchedulePolicy.Arm(state, high, new(true, 3, 7, true), now);
        ResearchSchedulePolicy.Tick(state, now, allowDispatch: false);
        Check(state.Missions.Count == 0 && high.RunsRemaining == 3 && low.RunsRemaining == 2,
            "known funding block does not consume authorized runs");
        ResearchSchedulePolicy.Tick(state, now);
        var mission = state.Missions.Single();
        Check(mission.ResearchScheduleId == high.Id && high.RunsRemaining == 2, "priority and pre-dispatch reservation");
        ResearchSchedulePolicy.Tick(state, now);
        Check(state.Missions.Count == 1, "no duplicate queued run");
        state = System.Text.Json.JsonSerializer.Deserialize<ArcherState>(System.Text.Json.JsonSerializer.Serialize(state))!;
        high = state.ResearchSchedules.Single(s => s.Name == "Trend watch");
        low = state.ResearchSchedules.Single(s => s.Name == "Market watch");
        mission = state.Missions.Single();
        ResearchSchedulePolicy.Recover(state, now.AddMinutes(1));
        Check(high.Enabled && ResearchSchedulePolicy.CanClaim(state, mission, now), "safe queued restart preserves explicit authorization");
        Check(!low.Enabled, "no restart permission disarms schedule");
        mission.AutoRunTasksRemaining = 0;
        mission.AutoRunEnabled = false;
        mission.Status = "Completed";
        mission.Tasks[0].Status = "Completed";
        ResearchSchedulePolicy.Tick(state, now.AddHours(2));
        Check(state.Missions.Count == 1, "no early run");
        ResearchSchedulePolicy.Tick(state, now.AddHours(48));
        Check(state.Missions.Count == 2 && high.RunsRemaining == 1 && high.NextDueUtc == now.AddHours(54), "missed intervals do not replay backlog");
        var current = state.Missions[0];
        current.Status = "Running";
        current.Tasks[0].Status = "Running";
        current.AutoRunTasksRemaining = 0;
        ResearchSchedulePolicy.Recover(state, now.AddHours(49));
        Check(!high.Enabled && current.Tasks[0].Status == "Failed", "uncertain interrupted request stops without retry");
        ResearchSchedulePolicy.Tick(state, now.AddHours(50));
        Check(state.Missions.Count == 2, "interrupted request never replays");
        ResearchSchedulePolicy.Arm(state, high, new(true, 1, 1, true), now.AddHours(51));
        ResearchSchedulePolicy.Tick(state, now.AddHours(51));
        current = state.Missions[0];
        Check(ResearchSchedulePolicy.CanClaim(state, current, now.AddHours(51)), "fresh explicit authorization");
        Check(!ResearchSchedulePolicy.CanClaim(state, current, now.AddHours(75)), "expiry checked at claim");
        ResearchSchedulePolicy.Answer(state, "pause all scheduled research", now.AddHours(52));
        Check(!high.Enabled && !current.AutoRunEnabled && current.Status == "Paused", "owner pause revokes queued authorization");
        Check(!ResearchSchedulePolicy.IsCommand("Should I pause all scheduled research?"), "questions do not mutate schedules");
        Check(!ResearchSchedulePolicy.CanClaim(state, current, now.AddHours(52)), "paused run cannot be claimed");
        ResearchSchedulePolicy.Arm(state, high, new(true, 1, 1, true), now.AddHours(53));
        ResearchSchedulePolicy.Tick(state, now.AddHours(53));
        current = state.Missions[0];
        current.Status = "Completed"; current.Tasks[0].Status = "Completed";
        current.AutoRunEnabled = false; current.AutoRunTasksRemaining = 0;
        ResearchSchedulePolicy.Tick(state, now.AddHours(53).AddMinutes(1));
        Check(!high.Enabled && high.Status == "Authorized attempts exhausted", "attempt exhaustion ends authorization");
    }
}
