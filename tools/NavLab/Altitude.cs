using Apap.Games.AzurPromilia;

namespace Apap.NavLab;

internal static class LaunchTiming
{
    public static (double Ground,double Hover) Timings(int speed,double seconds)
    {
        var model=new FlightSpeed(new(speed,null,false,DateTimeOffset.UtcNow));
        return (model.SurveyDuration(seconds,AltitudeMode.Stop,0),model.SurveyDuration(seconds,AltitudeMode.Stop,0,3));
    }
    public static object Launch(int speed,double seconds)
    {
        var (ground,hover)=Timings(speed,seconds);
        return new {ground,hover};
    }
}
