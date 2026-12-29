using System.Globalization;
using System.Text.RegularExpressions;

namespace Stackroot.App.Scheduling;

public static class CronParser
{
    private static readonly Regex AlphanumericTokenRegex = new(@"[A-Za-z0-9]+", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> MonthNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JAN"] = "1",
        ["FEB"] = "2",
        ["MAR"] = "3",
        ["APR"] = "4",
        ["MAY"] = "5",
        ["JUN"] = "6",
        ["JUL"] = "7",
        ["AUG"] = "8",
        ["SEP"] = "9",
        ["OCT"] = "10",
        ["NOV"] = "11",
        ["DEC"] = "12"
    };

    private static readonly Dictionary<string, string> DayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUN"] = "0",
        ["MON"] = "1",
        ["TUE"] = "2",
        ["WED"] = "3",
        ["THU"] = "4",
        ["FRI"] = "5",
        ["SAT"] = "6"
    };

    public static bool IsValid(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron))
        {
            return false;
        }

        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
        {
            return false;
        }

        return IsFieldValid(parts[0], 0, 59)
            && IsFieldValid(parts[1], 0, 23)
            && IsFieldValid(parts[2], 1, 31)
            && IsFieldValid(NormalizeMonthNames(parts[3]), 1, 12)
            && IsFieldValid(NormalizeDayNames(parts[4]), 0, 7);
    }

    public static bool MatchesDateTime(string cron, DateTime candidate)
    {
        if (string.IsNullOrWhiteSpace(cron))
        {
            return false;
        }

        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5 || !IsValid(cron))
        {
            return false;
        }

        var normalizedMonth = NormalizeMonthNames(parts[3]);
        var normalizedDow = NormalizeDayNames(parts[4]);

        return MatchesField(candidate.Minute, parts[0], 0, 59)
            && MatchesField(candidate.Hour, parts[1], 0, 23)
            && MatchesField(candidate.Month, normalizedMonth, 1, 12)
            && MatchesDay(candidate, parts[2], parts[4], normalizedDow);
    }

    /// <summary>Returns the next DateTime after 'after' that matches the cron expression.</summary>
    public static DateTime? GetNextRun(string cron, DateTime? after = null)
    {
        if (!IsValid(cron))
        {
            return null;
        }

        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var normalizedMonth = NormalizeMonthNames(parts[3]);
        var normalizedDow = NormalizeDayNames(parts[4]);
        var now = after ?? DateTime.Now;
        var candidate = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Kind).AddMinutes(1);

        var limit = candidate.AddYears(2);
        while (candidate <= limit)
        {
            if (!MatchesField(candidate.Month, normalizedMonth, 1, 12))
            {
                candidate = new DateTime(candidate.Year, candidate.Month, 1, 0, 0, 0, candidate.Kind).AddMonths(1);
                continue;
            }

            if (!MatchesDay(candidate, parts[2], parts[4], normalizedDow))
            {
                candidate = new DateTime(candidate.Year, candidate.Month, candidate.Day, 0, 0, 0, candidate.Kind).AddDays(1);
                continue;
            }

            if (!MatchesField(candidate.Hour, parts[1], 0, 23))
            {
                candidate = new DateTime(candidate.Year, candidate.Month, candidate.Day, candidate.Hour, 0, 0, candidate.Kind).AddHours(1);
                continue;
            }

            if (MatchesField(candidate.Minute, parts[0], 0, 59))
            {
                return candidate;
            }

            candidate = candidate.AddMinutes(1);
        }

        return null;
    }

    private static string NormalizeMonthNames(string field) =>
        NormalizeFieldNames(field, MonthNames);

    private static string NormalizeDayNames(string field) =>
        NormalizeFieldNames(field, DayNames);

    private static string NormalizeFieldNames(string field, IReadOnlyDictionary<string, string> map) =>
        AlphanumericTokenRegex.Replace(
            field,
            match => map.TryGetValue(match.Value, out var digit) ? digit : match.Value);

    private static bool MatchesDay(DateTime candidate, string domField, string rawDowField, string normalizedDowField)
    {
        var domWildcard = domField.Trim() == "*";
        var dowWildcard = rawDowField.Trim() == "*";

        if (domWildcard && dowWildcard)
        {
            return true;
        }

        if (domWildcard)
        {
            return MatchesDayOfWeekNormalized((int)candidate.DayOfWeek, normalizedDowField);
        }

        if (dowWildcard)
        {
            return MatchesField(candidate.Day, domField, 1, 31);
        }

        // Standard cron semantics: when both day-of-month and day-of-week are restricted (not '*'),
        // a date matches if EITHER field matches.
        return MatchesField(candidate.Day, domField, 1, 31)
            || MatchesDayOfWeekNormalized((int)candidate.DayOfWeek, normalizedDowField);
    }

    private static bool IsFieldValid(string field, int min, int max)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return false;
        }

        if (field == "*")
        {
            return true;
        }

        foreach (var rawPart in field.Split(','))
        {
            var trimmed = rawPart.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return false;
            }

            if (trimmed == "*")
            {
                continue;
            }

            if (trimmed.Contains('/'))
            {
                var stepParts = trimmed.Split('/');
                if (stepParts.Length != 2
                    || !int.TryParse(stepParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var step)
                    || step <= 0)
                {
                    return false;
                }

                var range = stepParts[0];
                if (range == "*")
                {
                    continue;
                }

                if (range.Contains('-'))
                {
                    if (!TryParseBounds(range, min, max, out _, out _))
                    {
                        return false;
                    }
                }
                else if (!int.TryParse(range, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                         || start < min || start > max)
                {
                    return false;
                }

                continue;
            }

            if (trimmed.Contains('-'))
            {
                if (!TryParseBounds(trimmed, min, max, out _, out _))
                {
                    return false;
                }

                continue;
            }

            if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var single)
                || single < min || single > max)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseBounds(string range, int min, int max, out int lo, out int hi)
    {
        lo = 0;
        hi = 0;
        var rp = range.Split('-');
        if (rp.Length != 2
            || !int.TryParse(rp[0], NumberStyles.None, CultureInfo.InvariantCulture, out lo)
            || !int.TryParse(rp[1], NumberStyles.None, CultureInfo.InvariantCulture, out hi))
        {
            return false;
        }

        return lo >= min && hi <= max && lo <= hi;
    }

    private static bool MatchesField(int value, string field, int min, int max)
    {
        if (field == "*")
        {
            return true;
        }

        foreach (var part in field.Split(','))
        {
            var trimmed = part.Trim();
            if (trimmed == "*")
            {
                return true;
            }

            if (trimmed.Contains('/'))
            {
                var stepParts = trimmed.Split('/');
                if (stepParts.Length != 2
                    || !int.TryParse(stepParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var step)
                    || step <= 0)
                {
                    continue;
                }

                int start = min, end = max;
                var range = stepParts[0];
                if (range != "*")
                {
                    if (range.Contains('-'))
                    {
                        if (!TryParseBounds(range, min, max, out start, out end))
                        {
                            continue;
                        }
                    }
                    else if (!int.TryParse(range, NumberStyles.None, CultureInfo.InvariantCulture, out start)
                             || start < min || start > max)
                    {
                        continue;
                    }
                }

                if (value >= start && value <= end && (value - start) % step == 0)
                {
                    return true;
                }

                continue;
            }

            if (trimmed.Contains('-'))
            {
                if (TryParseBounds(trimmed, min, max, out var lo, out var hi)
                    && value >= lo && value <= hi)
                {
                    return true;
                }

                continue;
            }

            if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var v)
                && v >= min && v <= max && v == value)
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesDayOfWeekNormalized(int dow, string normalizedField)
    {
        // 0 = Sunday in DateTime; cron accepts both 0 and 7 for Sunday.
        return MatchesField(dow, normalizedField, 0, 7)
            || (dow == 0 && MatchesField(7, normalizedField, 0, 7));
    }

    /// <summary>Human-readable description of a cron expression.</summary>
    public static string Describe(string cron)
    {
        if (!IsValid(cron))
        {
            return "Invalid";
        }

        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (cron == "* * * * *") return "Every minute";
        if (parts[0] != "*" && parts[1] == "*" && parts[2] == "*" && parts[3] == "*" && parts[4] == "*")
        {
            if (parts[0].Contains('/'))
                return $"Every {parts[0].Split('/')[1]} minutes";
            return $"At minute {parts[0]} of every hour";
        }
        if (parts[0] != "*" && parts[1] != "*" && parts[2] == "*" && parts[3] == "*" && parts[4] == "*")
            return $"Daily at {parts[1].PadLeft(2, '0')}:{parts[0].PadLeft(2, '0')}";

        return cron;
    }
}
