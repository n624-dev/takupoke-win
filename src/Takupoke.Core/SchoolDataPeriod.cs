namespace Takupoke.Core;

/// <summary>The school-data retention period, determined from the actual instant in Japan.</summary>
public readonly record struct SchoolDataPeriod
{
    private SchoolDataPeriod(int schoolYear, int half)
    {
        SchoolYear = schoolYear;
        Half = half;
    }

    public int SchoolYear { get; }
    public int Half { get; }

    /// <summary>The instant the stored school data expires: 1 October or 1 April in Japan.</summary>
    public DateTimeOffset EndsAt => (Half == 1 ? new DateOnly(SchoolYear, 10, 1) : new DateOnly(SchoolYear + 1, 4, 1)).AtJapanTime();

    public static SchoolDataPeriod FromInstant(DateTimeOffset instant)
    {
        var japanDate = instant.ToOffset(TimeSpan.FromHours(9));
        var schoolYear = japanDate.Month < 4 ? japanDate.Year - 1 : japanDate.Year;
        var half = japanDate.Month is >= 4 and <= 9 ? 1 : 2;
        return new SchoolDataPeriod(schoolYear, half);
    }
}
