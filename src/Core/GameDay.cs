namespace Apap.Core;

/// <summary>Game days start at 04:00 Beijing time, independent of the Windows time zone.</summary>
public static class GameDay
{
    private static readonly TimeSpan Beijing = TimeSpan.FromHours(8);
    public static DateOnly Of(DateTimeOffset instant) =>
        DateOnly.FromDateTime(instant.ToOffset(Beijing).AddHours(-4).DateTime);
    public static DateOnly Today => Of(DateTimeOffset.UtcNow);
    public static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(new TimeOnly(4, 0)), Beijing);
}
