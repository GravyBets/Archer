using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

// Owner-managed USD cash records and business rules. No external billing or
// publishing authority is granted by saving a planning value.
public sealed class BusinessWorkspace
{
    public List<BusinessCashEntry> CashEntries { get; set; } = [];
    public List<DevelopmentCommercialRule> DevelopmentRules { get; set; } = [];
    public List<SocialAccountPlan> SocialAccounts { get; set; } = [];
    public decimal SocialMonthlyBudgetUsd { get; set; }
}

public sealed record BusinessCashEntry(Guid Id, string Date, string Business, string Kind, decimal AmountUsd, string Note);
public sealed record DevelopmentCommercialRule(Guid ProjectId, string PricingModel, decimal PriceUsd);
public sealed record SocialAccountPlan(Guid Id, string Brand, string Platform, string Handle, string Niche, decimal MonthlyBudgetUsd);
public sealed record CashEntryRequest(string? Date, string? Business, string? Kind, decimal AmountUsd, string? Note);
public sealed record DevelopmentRuleRequest(Guid ProjectId, string? PricingModel, decimal PriceUsd, int Priority, int DailyAttemptLimit);
public sealed record SocialAccountRequest(Guid? Id, string? Brand, string? Platform, string? Handle, string? Niche, decimal MonthlyBudgetUsd);
public sealed record SocialBudgetRequest(decimal MonthlyBudgetUsd);

public static class BusinessWorkspacePolicy
{
    public static BusinessCashEntry AddCash(ArcherState state, CashEntryRequest input)
    {
        var date = input.Date ?? "";
        var business = Text(input.Business, 80, "Business");
        var note = Text(input.Note, 250, "Source or note");
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _) || input.Kind is not ("Revenue" or "Expense") ||
            input.AmountUsd <= 0 || input.AmountUsd > 1000000 || decimal.Round(input.AmountUsd, 2) != input.AmountUsd)
            throw new ArgumentException("Enter a valid date, revenue or expense, and positive USD amount with at most two decimals.");
        if (state.BusinessWorkspace.CashEntries.Count >= 5000)
            throw new ArgumentException("Cash record capacity reached.");
        var entry = new BusinessCashEntry(Guid.NewGuid(), date, business, input.Kind, input.AmountUsd, note);
        state.BusinessWorkspace.CashEntries.Add(entry);
        return entry;
    }

    public static DevelopmentCommercialRule SaveDevelopment(ArcherState state, DevelopmentRuleRequest input)
    {
        var project = state.Projects.SingleOrDefault(p => p.Id == input.ProjectId)
            ?? throw new ArgumentException("Select a registered project.");
        if (input.PricingModel is not ("Unpriced" or "One-time" or "Monthly" or "Annual" or "Hourly" or "Custom") ||
            !Money(input.PriceUsd) || input.Priority is < 1 or > 5 || input.DailyAttemptLimit is < 1 or > 12)
            throw new ArgumentException("Check pricing, priority (1–5) and daily coding attempts (1–12).");
        var rule = new DevelopmentCommercialRule(project.Id, input.PricingModel, input.PriceUsd);
        state.BusinessWorkspace.DevelopmentRules.RemoveAll(r => r.ProjectId == project.Id);
        state.BusinessWorkspace.DevelopmentRules.Add(rule);
        // Existing worker uses these registered project settings. No batch is armed.
        project.Priority = input.Priority;
        project.DailyAttemptLimit = input.DailyAttemptLimit;
        return rule;
    }

    public static SocialAccountPlan SaveSocial(ArcherState state, SocialAccountRequest input)
    {
        var brand = Text(input.Brand, 80, "Brand");
        var niche = Text(input.Niche, 120, "Niche");
        var handle = (input.Handle ?? "").Trim();
        if (handle.Length > 100 || handle.Any(char.IsControl) ||
            input.Platform is not ("YouTube" or "Instagram" or "TikTok" or "Facebook" or "Other") || !Money(input.MonthlyBudgetUsd))
            throw new ArgumentException("Check platform, handle and monthly planning limit.");
        var accounts = state.BusinessWorkspace.SocialAccounts;
        if (input.Id is { } id && !accounts.Any(a => a.Id == id))
            throw new ArgumentException("Account plan not found.");
        if (input.Id is null && accounts.Count >= 100)
            throw new ArgumentException("Account plan capacity reached.");
        if (accounts.Where(a => a.Id != input.Id).Sum(a => a.MonthlyBudgetUsd) + input.MonthlyBudgetUsd >
            state.BusinessWorkspace.SocialMonthlyBudgetUsd)
            throw new ArgumentException("Account allocations exceed the social media monthly planning limit.");
        var account = new SocialAccountPlan(input.Id ?? Guid.NewGuid(), brand, input.Platform, handle, niche, input.MonthlyBudgetUsd);
        accounts.RemoveAll(a => a.Id == account.Id);
        accounts.Add(account);
        return account;
    }

    public static decimal SaveSocialBudget(ArcherState state, SocialBudgetRequest input)
    {
        if (!Money(input.MonthlyBudgetUsd) || input.MonthlyBudgetUsd < state.BusinessWorkspace.SocialAccounts.Sum(a => a.MonthlyBudgetUsd))
            throw new ArgumentException("Limit must cover existing account allocations.");
        return state.BusinessWorkspace.SocialMonthlyBudgetUsd = input.MonthlyBudgetUsd;
    }

    private static bool Money(decimal value) => value >= 0 && value <= 1000000 && decimal.Round(value, 2) == value;
    private static string Text(string? value, int max, string label)
    {
        var text = (value ?? "").Trim();
        if (text.Length < 1 || text.Length > max || text.Any(char.IsControl))
            throw new ArgumentException(label + " is required (maximum " + max + " characters).");
        return text;
    }
}
