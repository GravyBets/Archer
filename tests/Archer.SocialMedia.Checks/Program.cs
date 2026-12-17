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
