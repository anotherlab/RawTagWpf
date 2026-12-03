namespace RawTagWpf.Models;

public static class MatchWindow
{
    public const int DefaultMinutes = 60;
    public static IReadOnlyList<int> MinuteOptions { get; } =
        [15, 30, 45, 60, 75, 90, 105, 120, 180, 240, 300, 360, 420, 480];

    public static bool IsValid(int minutes) => MinuteOptions.Contains(minutes);
}
