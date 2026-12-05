using System.Globalization;

namespace LyraHR;

public sealed record WorkCalculation(TimeSpan CompletedWork, int WorkDays, int IncompleteEntries);

public sealed record AutomaticCheckoutCandidate(AttendanceEvent Entry, DateTime ExitAt);

/// <summary>
/// Pure attendance rules shared by the desktop application and automated tests.
/// An attendance day is evaluated independently; an unclosed entry is never
/// converted into elapsed work time merely because the clock moved forward.
/// </summary>
public static class AttendanceWorkflow
{
    public static string NextEventType(string? lastEventTypeForDay) =>
        string.Equals(lastEventTypeForDay, "ورود", StringComparison.Ordinal) ? "خروج" : "ورود";

    public static IReadOnlyList<AttendanceEvent> GetOpenEntries(IEnumerable<AttendanceEvent> events)
    {
        return events
            .GroupBy(x => new { x.EmployeeId, Date = x.Timestamp.Date })
            .Select(group => group
                .OrderBy(x => x.Timestamp)
                .ThenBy(x => x.Id)
                .Last())
            .Where(x => x.EventType == "ورود")
            .OrderByDescending(x => x.Timestamp)
            .ToList();
    }

    public static IReadOnlyList<AutomaticCheckoutCandidate> GetAutomaticCheckoutCandidates(
        IEnumerable<AttendanceEvent> events,
        bool enabled,
        TimeSpan checkoutTime,
        DateTime now,
        DateTime? enabledSince = null)
    {
        if (!enabled || checkoutTime < TimeSpan.Zero || checkoutTime >= TimeSpan.FromDays(1))
            return Array.Empty<AutomaticCheckoutCandidate>();

        var candidates = new List<AutomaticCheckoutCandidate>();
        foreach (var entry in GetOpenEntries(events))
        {
            if (enabledSince.HasValue && entry.Timestamp < enabledSince.Value)
                continue;

            var exitAt = DateTime.SpecifyKind(entry.Timestamp.Date.Add(checkoutTime), entry.Timestamp.Kind);
            if (entry.Timestamp >= exitAt || now < exitAt)
                continue;

            candidates.Add(new AutomaticCheckoutCandidate(entry, exitAt));
        }

        return candidates;
    }

    public static bool IsValidManualExit(AttendanceEvent openEntry, DateTime exitAt) =>
        openEntry.EventType == "ورود" &&
        exitAt.Date == openEntry.Timestamp.Date &&
        exitAt > openEntry.Timestamp;

    public static bool TryParseClockTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var normalized = NormalizeDigits(value.Trim()).Replace('٫', ':').Replace('：', ':');
        return TimeSpan.TryParseExact(
                   normalized,
                   new[] { @"hh\:mm", @"h\:mm" },
                   CultureInfo.InvariantCulture,
                   out time) &&
               time >= TimeSpan.Zero &&
               time < TimeSpan.FromDays(1);
    }

    public static WorkCalculation CalculateWork(IEnumerable<AttendanceEvent> events)
    {
        var total = TimeSpan.Zero;
        var workDays = new HashSet<DateTime>();
        var incomplete = 0;

        foreach (var day in events.GroupBy(x => new { x.EmployeeId, Date = x.Timestamp.Date }))
        {
            DateTime? openEntry = null;
            foreach (var item in day.OrderBy(x => x.Timestamp).ThenBy(x => x.Id))
            {
                if (item.EventType == "ورود")
                {
                    if (openEntry.HasValue)
                        incomplete++;

                    openEntry = item.Timestamp;
                }
                else if (item.EventType == "خروج" &&
                         openEntry.HasValue &&
                         item.Timestamp > openEntry.Value)
                {
                    total += item.Timestamp - openEntry.Value;
                    workDays.Add(openEntry.Value.Date);
                    openEntry = null;
                }
            }

            // An unmatched entry is intentionally excluded from CompletedWork.
            if (openEntry.HasValue)
                incomplete++;
        }

        return new WorkCalculation(total, workDays.Count, incomplete);
    }

    private static string NormalizeDigits(string value)
    {
        const string persian = "۰۱۲۳۴۵۶۷۸۹";
        const string arabic = "٠١٢٣٤٥٦٧٨٩";
        var chars = value.ToCharArray();

        for (var i = 0; i < chars.Length; i++)
        {
            var index = persian.IndexOf(chars[i]);
            if (index >= 0)
                chars[i] = (char)('0' + index);
            else
            {
                index = arabic.IndexOf(chars[i]);
                if (index >= 0)
                    chars[i] = (char)('0' + index);
            }
        }

        return new string(chars);
    }
}
