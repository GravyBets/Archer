using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>
/// Pure, deterministic scheduling and reservation rules. Recheck durable
/// owner preferences and incident evidence inside the reservation transaction.
/// A reservation is not proof of delivery and must never be replayed.
/// </summary>
public static class CommunicationDispatchPolicy
{
    public static bool IsQuietHour(BriefingPreferences p, int hour)
    {
        if (p.QuietStartHourLocal == p.QuietEndHourLocal) return false;
        return p.QuietStartHourLocal < p.QuietEndHourLocal
            ? hour >= p.QuietStartHourLocal && hour < p.QuietEndHourLocal
            : hour >= p.QuietStartHourLocal || hour < p.QuietEndHourLocal;
    }

    private static DateTimeOffset? Local(BriefingPreferences p, DateTimeOffset now)
    {
        try { return TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(p.TimeZoneId)); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
        catch (ArgumentException) { return null; }
    }

    // Catch a restart or delayed check during the scheduled local hour,
    // without sending a surprising late-day or next-day briefing.
    public static string? DailyKey(CommunicationPreferences consent, BriefingPreferences p, DateTimeOffset now)
    {
        var local = Local(p, now);
        if (!consent.DailySmsEnabled || local is null || local.Value.Hour != p.DailyHourLocal ||
            IsQuietHour(p, local.Value.Hour)) return null;
        return "daily:" + local.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ":" + p.TimeZoneId;
    }

    public static bool IsUrgentDue(CommunicationPreferences consent, BriefingPreferences p,
        WebsiteIncident incident, WebsiteMonitor? site, DateTimeOffset now)
    {
        var local = Local(p, now);
        return consent.UrgentCallsEnabled && local is not null &&
            (!IsQuietHour(p, local.Value.Hour) || p.CriticalOverrideQuietHours) &&
            incident.Kind == "Outage" && incident.AcknowledgedAtUtc is null &&
            incident.OccurredAtUtc <= now && site is not null && site.Id == incident.WebsiteMonitorId &&
            site.Enabled && site.Status == "Down" && site.ConsecutiveFailures >= 3 &&
            site.LastCheckedAtUtc is { } checkedAt && checkedAt >= now.AddMinutes(-20) && checkedAt <= now;
    }

    public static bool CanReserve(ArcherState state, string kind, string channel, string key, DateTimeOffset now)
    {
        if (channel is not ("SMS" or "Call") ||
            state.CommunicationAttempts.Any(a => a.DeduplicationKey == key) ||
            state.CommunicationAttempts.Count(a => a.Channel == channel &&
                a.CreatedAtUtc.UtcDateTime.Date == now.UtcDateTime.Date) >= (channel == "Call" ? 1 : 3))
            return false;

        if (kind == "Manual test")
            return key.StartsWith(channel == "SMS" ? "manual-sms:" : "manual-call:", StringComparison.Ordinal);
        if (kind == "Daily briefing" && channel == "SMS")
        {
            // Changing the configured time zone must not send a second
            // briefing during the same recent local-day cycle.
            if (state.CommunicationAttempts.Any(a => a.Kind == "Daily briefing" &&
                a.CreatedAtUtc > now.AddHours(-20))) return false;
            return DailyKey(state.CommunicationPreferences, state.BriefingPreferences, now) == key;
        }
        if (kind == "Verified monitoring threshold" && channel == "Call")
            return state.WebsiteIncidents.Any(i => key == "outage:" + i.Id.ToString("N") &&
                IsUrgentDue(state.CommunicationPreferences, state.BriefingPreferences, i,
                    state.WebsiteMonitors.FirstOrDefault(m => m.Id == i.WebsiteMonitorId), now));
        return false;
    }
}
