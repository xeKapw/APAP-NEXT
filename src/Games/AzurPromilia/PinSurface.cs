namespace Apap.Games.AzurPromilia;

// The map casts a marker down from a map-specific height. This datum has no
// bearing on flight clearance, the player's altitude or the launch footprint.
internal readonly record struct PinSurface(double Ceiling)
{
    private const string SproutReference = "tp:1000016";
    private const double BundledLanding = 104.935;
    private const double ObservedOffset = 122;

    internal static PinSurface For(string mapId, KiboSite[]? teleports = null)
    {
        if (NavMeshPack.SceneIdFor(mapId) != 100) return new(double.PositiveInfinity);
        var site = teleports?.FirstOrDefault(t => t.Id == SproutReference);
        double landing = site is { Landing: not null, LandingAltitude: double z } && double.IsFinite(z)
            ? z : BundledLanding;
        return new(landing + ObservedOffset);
    }

    internal Layer? Level(Layer[] layers)
    {
        // Layers are sorted bottom up. Never see through an unknown surface below the cap.
        for (int i = layers.Length - 1; i >= 0; i--)
        {
            var layer = layers[i];
            if (layer.Height > Ceiling) continue;
            return layer.Kind is 1 or >= 3 ? layer : null;
        }
        return null;
    }

    internal Layer? At(TerrainColumn sample)
    {
        if (sample.Wall || sample.Clipped || !sample.FullRange && sample.Obstacle == null ||
            Level(sample.Layers) is not { } layer) return null;
        if (sample.TreeTop <= Ceiling && sample.TreeTop >= layer.Height ||
            sample.Obstacle <= Ceiling && sample.Obstacle > layer.Height + 2 ||
            sample.Ground <= Ceiling && sample.Ground > layer.Height + 1) return null;
        return layer;
    }
}
