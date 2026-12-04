using System.Text.RegularExpressions;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>
/// Evidence checks for explicit owner deliverables. These are conservative,
/// structural checks, NOT a claim that code implements the requested behavior.
/// A passing CI job alone never proves that the owner received every artifact.
/// </summary>
public static class DevelopmentDeliverableGate
{
    public sealed record Audit(bool EvidencePresent, bool MetadataUpdateRequired, string Detail);

    private static readonly Regex NewRegression = new(
        @"\b(?:add|create|write|include)\s+(?:an?\s+)?(?:new\s+)?(?:(?:independent|focused|deterministic)\s+)?(?:regression|unit|integration)\s+tests?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    private static readonly Regex AnalyzePage = new(
        @"(?:/analyze\b|Analyze\.razor\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    private static readonly Regex DescriptionUpdate = new(
        @"\b(?:correct|fix|update|revise)\b.{0,65}\b(?:PR|pull\s+request)\s+description\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline,
        TimeSpan.FromMilliseconds(100));

    public static bool RequiresRegression(string objective) =>
        !string.IsNullOrWhiteSpace(objective) && NewRegression.IsMatch(objective);

    public static bool RequiresAnalyzePage(ManagedProject project, string objective) =>
        project.Repository.Equals("GravyBets/GeoShift", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(objective) && AnalyzePage.IsMatch(objective);

    public static bool RequiresDescriptionUpdate(string objective) =>
        !string.IsNullOrWhiteSpace(objective) && DescriptionUpdate.IsMatch(objective);

    public static void RequirePlannedEvidence(ManagedProject project, string objective, ProjectPlanDraft plan)
    {
        if (!RequiresRegression(objective)) return;
        if (!plan.Tasks.Any(task => task.NewPaths.Any(path =>
                ProjectPolicy.NewRegressionAllowed(project, path))))
            throw new InvalidOperationException(
                "The owner explicitly requested a new regression test, but the proposed plan contains no authorized new regression-test file. No coding batch was authorized.");
    }

    public static Audit Check(ManagedProject project, string objective, DevelopmentBatch batch)
    {
        var changed = batch.Tasks.SelectMany(t => t.Proposal?.Files ?? [])
            .Where(f => f.OriginalContent != f.ProposedContent)
            .ToArray();
        var missing = new List<string>();
        var positive = new List<string>();

        if (RequiresRegression(objective))
        {
            if (changed.Any(f => f.IsNew && f.IsRegressionTest &&
                    ProjectPolicy.NewRegressionAllowed(project, f.Path)))
                positive.Add("New authorized regression-test file recorded");
            else
                missing.Add("requested new regression test was not published");
        }

        if (RequiresAnalyzePage(project, objective))
        {
            const string path = "GeoShift.Web/Components/Pages/Analyze.razor";
            if (changed.Any(f => f.Path == path && !f.IsNew))
                positive.Add("GeoShift converter-page change recorded");
            else
                missing.Add("requested /analyze converter-page change was not published");
        }

        // Text content and CI evidence cannot prove that code meets the
        // behavioral request. Owner acceptance remains mandatory.
        if (missing.Count > 0)
            return new(false, RequiresDescriptionUpdate(objective),
                "Independent CI passed, but missing requested deliverable evidence: " +
                string.Join("; ", missing) + ". Owner review required; no automatic paid retry.");

        var descriptionRequired = RequiresDescriptionUpdate(objective);
        return new(true, descriptionRequired,
            (positive.Count == 0
                ? "Independent CI passed; no explicitly machine-checkable artifacts were identified."
                : "Independent CI passed; structural evidence: " + string.Join("; ", positive) + ".") +
            (descriptionRequired ? " PR description correction must also succeed." : "") +
            " Owner must still review functional correctness before merging.");
    }
}
