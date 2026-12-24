using Apap.Games.AzurPromilia;

namespace Apap.NavLab;

internal static class LaunchTiming
{
    public static (double Ground,double Hover) Timings(int speed,double seconds)
    {
        var model=new FlightSpeed(new(speed,null,false,DateTimeOffset.UtcNow));
        return (model.Duration(seconds,AltitudeMode.Stop,0),
            model.Duration(seconds,AltitudeMode.Stop,0,FlightSpeed.HoverLift));
    }
    public static object Launch(int speed,double seconds)
    {
        var (ground,hover)=Timings(speed,seconds);
        return new {ground,hover};
    }
}
