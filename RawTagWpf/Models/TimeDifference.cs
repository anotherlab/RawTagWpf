using System.Globalization;

namespace RawTagWpf.Models;

public static class TimeDifference
{
    public const double DefaultHours = 6;
    public static IReadOnlyList<double> HourOptions { get; } = Enumerable.Range(-96, 193)
        .Select(quarterHours => quarterHours / 4d).ToArray();

    public static bool IsValid(double hours) => double.IsFinite(hours) && hours is >= -24 and <= 24
        && hours * 4 == Math.Truncate(hours * 4);

    public static string Format(double hours) => hours.ToString("+0.##;-0.##;0", CultureInfo.CurrentCulture) + " hours";
}
