namespace Apap.Games.AzurPromilia;

public sealed class BattleSequence
{
    private int _index;
    private long _next;
    private readonly Dictionary<string, long> _ready = new();
    public static bool Valid(string[]? actions) => actions is { Length: > 0 and <= 32 }
        && actions.All(a => a is "attack" or "E" or "Q" or "R" or "1" or "2" or "3" or "4");

    public void Restart()
    {
        _index = 0;
        _next = 0;
    }

    public string? Next(string[] actions, long now, int delay, int cooldown)
    {
        if (now < _next) return null;
        for (int i = 0; i < actions.Length; i++)
        {
            var key = actions[_index];
            _index = (_index + 1) % actions.Length;
            if (_ready.GetValueOrDefault(key) > now) continue;
            bool swap = key is "1" or "2" or "3" or "4";
            _next = now + Math.Max(delay, swap ? 650 : 0);
            if (key is "E" or "Q" or "R") _ready[key] = now + cooldown;
            return key;
        }
        return null;
    }
}
