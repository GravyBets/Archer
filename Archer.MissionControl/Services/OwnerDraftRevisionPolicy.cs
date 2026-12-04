using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>
/// One owner-authorized, bounded continuation of an independently verified
/// draft in the same immutable-head GitHub workspace. This policy must only
/// be called after validating a fresh owner-only review comment and exact
/// head CI; it never grants unrestricted comment-triggered code execution.
/// </summary>
public static class OwnerDraftRevisionPolicy
{
    public static bool TryAuthorize(ArcherState state, Guid projectId, Guid batchId,
        long commentId, string commentBody, string expectedHead, bool approveRegression,
        DateTimeOffset now, Func<ManagedProject, bool> canArm)
    {
        var project = state.Projects.SingleOrDefault(p => p.Id == projectId);
        var batch = state.DevelopmentBatches.SingleOrDefault(b => b.Id == batchId &&
            b.ProjectId == projectId);
        var objective = project?.Objectives.SingleOrDefault(o => o.Id == batch?.ObjectiveId);
        if (project is null || batch is null || objective is null ||
            !GeoShiftConversationSetup.IsGeoShift(project) || !canArm(project) ||
            project.Paused || !project.CumulativeWorkspaces ||
            commentId <= 0 || string.IsNullOrWhiteSpace(commentBody) ||
            commentBody.Length > 1600 ||
            commentBody.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            batch.ReviewCommentIds.Count != 0 || batch.ReviewCommentIds.Contains(commentId) ||
            !batch.Cumulative || batch.Continuous || batch.Armed ||
            batch.Tasks.Count is < 1 or > 6 || batch.Tasks.Any(t => t.Status != "Verified") ||
            batch.WorkspacePullRequestNumber is not > 0 ||
            !SandboxPolicy.IsHead(expectedHead) || batch.WorkspaceHeadSha != expectedHead ||
            batch.WorkspaceBaseBranch is null || batch.WorkspaceBranch is null ||
            batch.Tasks.Last().Proposal?.PublishedHeadSha != expectedHead ||
            objective.AcceptedAtUtc is not null || objective.Continuous ||
            objective.PlanningCyclesUsed != 1 || objective.PlanningState != "Batch created" ||
            state.DevelopmentBatches.Any(b => b.Id != batch.Id && b.ProjectId == projectId &&
                (b.Armed || b.Tasks.Any(t => t.Status is "Editing" or "Publishing"))) ||
            project.DailyAttemptLimit - ProjectPolicy.AttemptsToday(state, projectId, now) < 2 ||
            !approveRegression)
            return false;

        var newDescription = objective.Description + "\n\nOwner review of existing draft PR #" +
            batch.WorkspacePullRequestNumber + ": " + commentBody.Trim();
        if (newDescription.Length > 1500) return false;
        // Explicit checkbox authorizes only additive, distinctly prefixed
        // .cs regression files under this one project test folder. Existing
        // test harness/CI workflow remains permanently outside write scope.
        if (!project.RegressionTestRoots.Contains("GeoShift.Tests", StringComparer.Ordinal))
            project.RegressionTestRoots.Add("GeoShift.Tests");

        var attemptsUsed = batch.Tasks.Sum(t => t.Attempts);
        var remaining = project.DailyAttemptLimit - ProjectPolicy.AttemptsToday(state, projectId, now);
        objective.Description = newDescription;
        objective.Continuous = true;
        objective.PlanningState = "Reassessment queued";
        objective.PlanningDetail = "Owner approved one review-driven revision on the same immutable-head draft.";
        objective.MaxPlanningCycles = 2;
        objective.MaxCodingAttempts = Math.Min(ContinuousObjectivePolicy.MaximumCodingAttempts,
            attemptsUsed + Math.Min(remaining, 4));
        objective.DelegatedUntilUtc = now.AddHours(24);
        objective.ResumeDelegationAfterRestart = false;
        batch.Continuous = true;
        batch.ExpiresAtUtc = objective.DelegatedUntilUtc;
        batch.ResumeAfterRestart = false;
        batch.AttemptsRemaining = 0; // the bounded planner assigns a fresh allowance
        batch.ReviewCommentIds.Add(commentId);
        batch.DeliverableStatus = "Not assessed";
        batch.DeliverableDetail = "Owner-authorized revision in progress; previous CI evidence does not prove these new deliverables.";
        return true;
    }
}
