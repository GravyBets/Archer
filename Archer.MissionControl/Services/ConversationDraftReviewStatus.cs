using System.Text.RegularExpressions;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>
/// A read-only answer for direct owner questions about an existing draft PR.
/// Never treat a chat request as GitHub review approval or a paid coding command.
/// Answer from recorded worker state rather than hallucinating tool limitations.
/// </summary>
public static class ConversationDraftReviewStatus
{
    private static readonly Regex DraftTerms = new(
        @"\b(?:pr|pull\s+request)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex IntentTerms = new(
        @"\b(?:revis\w*|review\w*|chang\w*|fix\w*|edit\w*|updat\w*|progress|status|test\w*|check\w*|work\w*|merg\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex NumberTerms = new(
        @"\b(?:pr|pull\s+request)\s*#?\s*([0-9]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static int? RecordedNumber(DevelopmentBatch batch, ManagedProject project)
    {
        var proposal = batch.Tasks.LastOrDefault(t => t.Proposal?.PullRequestNumber is > 0)?.Proposal;
        if (proposal is null ||
            !string.Equals(proposal.Repository, project.Repository, StringComparison.OrdinalIgnoreCase))
            return null;
        if (batch.WorkspacePullRequestNumber is > 0 &&
            batch.WorkspacePullRequestNumber != proposal.PullRequestNumber)
            return null; // inconsistent saved identities must not select a different PR
        return proposal.PullRequestNumber;
    }

    public static bool IsRequest(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > 3000) return false;
        return DraftTerms.IsMatch(message) && IntentTerms.IsMatch(message);
    }

    public static string Answer(ArcherState state, string message)
    {
        var candidates = state.DevelopmentBatches
            .Select(batch => (Batch: batch, Project: state.Projects.SingleOrDefault(p => p.Id == batch.ProjectId)))
            .Where(x => x.Project is not null && ProjectPolicy.ValidRepository(x.Project.Repository) &&
                RecordedNumber(x.Batch, x.Project) is > 0)
            .ToArray();
        var requested = state.Projects
            .Where(p => message.Contains(p.Name, StringComparison.OrdinalIgnoreCase) ||
                (p.Name.Equals("GeoShift", StringComparison.OrdinalIgnoreCase) &&
                 message.Contains("Geo Shift", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (requested.Length == 1)
            candidates = candidates.Where(x => x.Project!.Id == requested[0].Id).ToArray();
        else if (requested.Length > 1)
            return "Please name one project so I can identify the correct recorded draft. Nothing was authorized.";

        var numberMatch = NumberTerms.Match(message);
        if (numberMatch.Success)
        {
            if (!int.TryParse(numberMatch.Groups[1].Value, out var requestedNumber) || requestedNumber <= 0)
                return "That is not a valid pull request number. Nothing was authorized.";
            candidates = candidates.Where(x => RecordedNumber(x.Batch, x.Project!) == requestedNumber).ToArray();
            if (candidates.Select(x => x.Project!.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                return "More than one registered repository has that PR number. Name the project so I can identify it. Nothing was authorized.";
        }

        var found = candidates
            .OrderByDescending(x => x.Batch.Tasks.Any(t => t.Status is "Editing" or "Publishing" or "Testing"))
            .ThenByDescending(x => x.Batch.CreatedAtUtc)
            .FirstOrDefault();
        if (found.Project is null)
            return "I don't have a recorded draft PR for that project in my current development state. " +
                   "I haven't authorized any coding or changed a repository from this question.";

        var project = found.Project;
        var batch = found.Batch;
        var number = RecordedNumber(batch, project);
        var url = number is > 0
            ? "https://github.com/" + project.Repository + "/pull/" + number
            : null;
        var completed = batch.Tasks.Count(t => t.Status == "Verified");
        var total = batch.Tasks.Count;
        var progress = completed + " of " + total + " coding tasks verified";
        var reviewed = batch.ReviewCommentIds.Count > 0;
        string detail;
        if (batch.DeliverableStatus == "Missing evidence")
            detail = "The requested deliverable checklist needs attention: " +
                     (batch.DeliverableDetail ?? "Review the recorded evidence.") + " " + progress + ".";
        else if (batch.Tasks.Any(t => t.Status == "Blocked"))
            detail = "Work is blocked and needs owner attention. Please inspect the Development status and the GitHub draft before another attempt.";
        else if (batch.Tasks.Any(t => t.Status == "Testing"))
            detail = "I have published the latest draft changes and am checking independent CI. " +
                     progress + " so far.";
        else if (batch.Tasks.Any(t => t.Status is "Editing" or "Publishing"))
            detail = "My authorized coding worker is updating the draft. " + progress + " so far.";
        else if (total > 0 && completed == total)
            detail = batch.DeliverableStatus == "Metadata pending"
                ? "CI passed for " + progress + ", but the PR description update is still pending."
                : batch.DeliverableStatus == "Evidence checked"
                ? "The draft is ready for owner review: the development worker checked its requested artifacts and CI for " +
                  progress + ". This still needs your functional review before merging."
                : "CI passed for " + progress +
                  ", but the requested deliverables have not all been audited. Review the PR before merging.";
        else if (batch.Armed)
            detail = "The authorized development batch is queued. " + progress + " so far.";
        else
            detail = "The draft is recorded, but its development batch is not currently running. " +
                     progress + " so far.";

        var approval = reviewed
            ? "Your earlier review authorization is recorded; you don't need to submit it again. "
            : "Review feedback in chat alone does not authorize another coding attempt. " +
              "Use the owner review controls to approve a bounded revision. ";
        return project.Name + " draft PR" + (number is > 0 ? " #" + number : "") + ": " +
               detail + " " + approval +
               "I have not merged or deployed anything. " +
               (url is null ? "" : "Review the actual code and CI at " + url + ".");
    }
}
