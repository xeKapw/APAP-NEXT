using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.Farm;

// One visit covers the anchor and all of its expanded sweep points.
internal sealed class BossCamp(Waypoint anchor, WorldPoint site, string subject, int end)
{
    public Waypoint Anchor => anchor;
    public FarmStation Area => anchor.Station!;
    public WorldPoint Site => site;
    public string Subject => subject;
    public int End => end;
    public bool Reached { get; set; }
    public int Kills;
    public int Turns;
    public long NextProbe;
    public long Due;
    public bool Waiting => Due != 0;
    public long Interval => (long)Math.Round(Area.BossRespawnS * 1000);
    public long ObserveAfter => Waiting ? Due - Interval + Math.Min(20000, Interval / 2) : 0;
    public bool Expired(long now) => Waiting && now >= Due + 10000;
    public bool DailyFull(int today) => Area.BossDailyLimit > 0 && today >= Area.BossDailyLimit;
    public bool Done(int today) => Kills >= Area.BossCampKills || DailyFull(today);

    public void ResumeWait(long now, long elapsed)
    {
        Due = elapsed >= 0 && elapsed < Interval ? now + Interval - elapsed : 0;
        Turns = 0;
        NextProbe = 0;
    }

    public bool OutsideSoft(WorldPoint here) =>
        FarmStation.Outside(Area.Inner, Area.Soft, anchor.Position, here);

    public Waypoint ReturnPoint()
    {
        bool inside = !OutsideSoft(site) && !FarmStation.Outside(Area.Outer, Area.Hard, anchor.Position, site);
        return inside ? new(site.X, site.Y, Radius: 6, Layer: anchor.Layer)
            : new(anchor.X, anchor.Y, Radius: anchor.Radius, Layer: anchor.Layer);
    }
}
