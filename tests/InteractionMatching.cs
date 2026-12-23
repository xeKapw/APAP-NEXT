using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void InteractionMatching()
    {
        var lines = InteractionRows.Lines([
            new("城", new(160, 101, 20, 24)), new("利 斯", new(120, 102, 40, 24)),
            new("弗", new(100, 100, 20, 24)), new("对决", new(110, 165, 50, 24)),
            new("outside", new(450, 100, 60, 22))], new(80, 70, 250, 150));
        Check(lines.Length == 2 && lines[0].Text == "弗利斯城" && lines[0].Bounds.Center.X == 140,
            "merge split OCR fragments left to right and isolate the next row");
        var city = new InteractionRow(lines[0].Text, lines[0].Bounds);
        var other = new InteractionRow(lines[1].Text, lines[1].Bounds, Other: true);
        var boss = new InteractionRow("Lv.72柯瑞夏", default);
        var named = new InteractionRow("弗利斯城·星脉节点", default, Node: true);
        var generic = new InteractionRow("星脉节点", city.Bounds, Node: true, Generic: true);
        var wrong = new InteractionRow("迷迹森林·星脉节点", default, Node: true);
        const string name = "弗利斯城";
        var traditional = new InteractionRow("迷跡森林·星脈節點", city.Bounds, Node: true);
        Check(InteractionRows.Node([traditional, other], "迷迹森林", true) == traditional, "traditional node keeps original label and bounds");
        Check(InteractionRows.Node([city], name, false) == null, "lone map name is not a list");
        Check(InteractionRows.Node([boss, city], name, false) == null, "unrelated map labels");
        Check(InteractionRows.Node([boss], name, true) == null, "known pin does not authorize boss text");
        Check(InteractionRows.Node([city, other], name, true) == city, "city option and duel");
        Check(InteractionRows.Node([other, city with { Text = "弗利斯成" }], name, true)?.Text == "弗利斯成",
            "one substitution with independent menu evidence");
        Check(InteractionRows.Node([city with { Text = "弗利斯" }, other], name, true)?.Text == "弗利斯",
            "city with last glyph dropped in the overlap menu");
        Check(InteractionRows.Node([city with { Text = "弗斯城" }, other], name, true)?.Text == "弗斯城",
            "one missing internal glyph and separate duel row");
        Check(InteractionRows.Node([city with { Text = "弗利斯" }], name, true) == null,
            "truncated map label alone is not a menu");
        Check(InteractionRows.Node([city with { Text = "弗利斯" }, city with { Text = "利斯城" }, other], name, true) == null,
            "two partial city options cannot be resolved");
        Check(InteractionRows.Node([named with { Text = "弗利斯成·星脉节点" }], name, true) != null,
            "qualified city node tolerates one substitution");
        var separated = InteractionRows.Lines([new("弗利斯城", city.Bounds), new("商店", new(255, 101, 50, 22))],
            new(80, 70, 250, 150));
        Check(separated.Length == 2 && separated[0].Bounds == city.Bounds, "remote labels do not move option clicks");
        Check(!InteractionRows.CanScroll([city, other with { Bounds = city.Bounds }]), "horizontal labels do not imply a scrollable list");
        Check(InteractionRows.Node([city, named], name, true) == named, "prefer qualified node over duplicate plain name");
        Check(InteractionRows.Node([generic, generic], name, true) == null, "ambiguous identical choices");
        Check(InteractionRows.Node([other, wrong], name, true) == null, "different named node");
        Check(InteractionRows.Node([other, generic], name, false) == generic, "generic node in list");
        Check(!InteractionRows.CanScroll([boss, city]) && InteractionRows.CanScroll([other, city]),
            "scroll requires menu evidence");
    }
}
