using Apap.Core;

namespace Apap.Plugins.Home;

internal static class SmeltPlan
{
    public static bool Valid(ProductionOrder[]? orders) => orders is { Length: 12 } &&
        orders.Select((order, i) => order is { Recipe: >= -1, Quantity: >= 0 and <= 500 } &&
            order.Recipe < (i < 8 ? 4 : 7)).All(ok => ok);

    public static (string Kind, int Number, int Offset)[] Units(IEnumerable<(string Kind, int Number)> found) =>
        found.Distinct().OrderBy(u => u.Number).GroupBy(u => u.Kind)
            .SelectMany(group => group.Take(group.Key == "foundry" ? 1 : 2)
                .Select((u, i) => (u.Kind, u.Number, Offset: u.Kind == "foundry" ? 8 : i * 4)))
            .OrderBy(u => u.Number).ToArray();

    public static int Quantity(int requested, int maximum) => requested == 0 ? maximum : Math.Min(requested, maximum);

    public static int[] Conflicts(IEnumerable<(string Kind, int Number)> candidates)
    {
        var found = candidates.Distinct().ToArray();
        var numbers = found.Select(u => u.Number).Distinct().Order().ToArray();
        return Units(found).Length != found.Length || numbers.Length != found.Length ? numbers : [];
    }
}
