namespace Apap.Core;

public static class GameDay
{
    public static DateOnly Of(DateTime local) => DateOnly.FromDateTime(local.AddHours(-4));
    public static DateOnly Today => Of(DateTime.Now);
    public static DateTime Start(DateOnly day) => day.ToDateTime(new TimeOnly(4, 0), DateTimeKind.Local);
}
