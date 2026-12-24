namespace Apap.Games.AzurPromilia;

// Read from the saved flight fix out towards the player. A new roof along the
// approach needs ordinary overflight clearance, even if the final fix is under an island.
internal struct ReturnClearance(double low, double high)
{
    private bool _open;
    private Cell? _last, _roof;
    private Layer _floor;
    private double _ceiling;

    internal bool Accept(Cell cell, TerrainColumn sample)
    {
        if (!double.IsFinite(low + high) || low > high || !sample.FullRange && sample.Obstacle == null ||
            sample.FlightTop is not double top) return false;
        bool clear = top <= low - 3;
        if (_open) return clear;
        if (clear && _last == null) return _open = true;

        // Follow a single continuous lower surface, including water at the shore.
        var layers = sample.Layers;
        if (!sample.FullRange || layers.Length == 0 || layers[0].Kind is not (1 or >= 3) ||
            layers[0].Height > low - 3 || sample.TreeTop > low - 3 ||
            _last is Cell prev && FlightLayers.Follow(prev, _floor, 0, cell, layers) != 0) return false;
        if (clear) return _open = true;
        _last = cell;
        _floor = layers[0];

        // Upper walkable surfaces can end a few metres before their raster edge.
        // Never infer a roof from a high obstacle alone or bridge an unknown column.
        if (layers.Length > 1)
        {
            if (layers[1].Kind < 3) return false;
            _ceiling = layers[1].Height;
            _roof = cell;
        }
        if (_roof is not Cell roof || roof.Distance(cell) > 5 ||
            _ceiling < high + FlightLayers.UpperMargin) return false;
        return sample.Ground is float ground && Outside(ground) &&
            (sample.Obstacle is not float obstacle || Outside(obstacle));
    }

    private bool Outside(double value) => value <= low - 3 || value >= _ceiling - 2;
}
