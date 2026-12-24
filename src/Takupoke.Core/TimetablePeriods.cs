namespace Takupoke.Core;

/// <summary>The timetable shows at least 8 periods and grows when the shown data has later ones.</summary>
public static class TimetablePeriods
{
    public const int Minimum = 8;
    // Guards against abnormal input only. A later period stays in the list as a row that is not applied.
    public const int Limit = 12;
    public static bool Contains(int period) => period is >= 1 and <= Limit;
    public static int Shown(IEnumerable<int> lastPeriods) => Math.Min(Limit, Math.Max(Minimum, lastPeriods.DefaultIfEmpty(Minimum).Max()));
}
