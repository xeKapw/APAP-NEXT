using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>All scratch images and rule matches belong to this observation, not to a timer cache.</summary>
internal sealed partial class ScreenAnalysis(Frame frame, ScreenRules rules, ReadText readText, Func<LineReader?>? model,
    string ocrEngine, PageGraph? graph) : IDisposable
{
    private static readonly string[] HeaderExtras = ["activeRegion"];
    private static readonly string[] RegionEntryExtras = ["teleportButton", "changeWorld", "details"];
    private static readonly string[] DetailsExtras = ["teleportButton", "changeWorld", "panelHeader", "regionEntry"];
    private static readonly string[] PanelHeaderExtras = ["details"];

    private readonly Mat pixels = frame.View();
    private readonly PixelRect content = frame.Content;
    private readonly double scale = frame.Content.Height / 1080.0;
    private readonly Dictionary<string, PixelRect> hits = [];
    private readonly Dictionary<string, PixelRect?> shapes = [];
    private double? heading, camera;
    private readonly HashSet<string> panelLabels = [];
    private bool isHomeTarget;
    private InteractionRow[] interactions = [];

    public async ValueTask<Scene> RecognizeAsync(string? previous, string? target, CancellationToken token, TeleportRead detail,
        bool probeRevive)
    {
        if (content.Width < 2 || content.Height < 2) return Scene("ap.unknown");
        scanSmelt = target is "ap.smelt" or "ap.buildings";
        isHomeTarget = scanSmelt || target is "ap.home" or "ap.buildings" or "ap.mill" or "ap.hatch";
        bool bossDetail = detail == TeleportRead.Boss;

        var mini = DetectCompass();
        if (mini is { } area)
        {
            hits["minimap"] = hits["map"] = area;
            hits["menu"] = Area("menu");
            camera = Compass.Camera(frame, area, rules.Hud);
            if (FlightKeys() is { } keycaps) hits["flying"] = keycaps;
        }

        if (Shape("gift") is { } gift) hits["daily"] = gift;
        if (Shape("close") is { } close) hits["close"] = close;
        if (mini is null && Shape("envelope") is { } mail)
        {
            hits["mail"] = mail;
            if (hits.ContainsKey("close") && hits.ContainsKey("daily")) hits["menuBadge"] = mail;
        }
        if (EnemyBar() is { } bar) hits["combat"] = bar;

        if (Shape("dialogClose") is { } dialogClose) hits["dialogClose"] = dialogClose;
        bool popup = hits.ContainsKey("dialogClose") || (mini is not null
                     && (!hits.ContainsKey("daily") || hits.ContainsKey("close")) && HasPanel());
        if (popup) hits["modal"] = Area("centerPanel");

        // A full OCR pass is reserved for pages requiring text. On the HUD, only read relevant controls.
        bool mapFastPath = false;
        bool scannedDetails = false;
        bool scannedTeleportArea = false;
        if (mini is null && !hits.ContainsKey("menuBadge") || popup)
        {
            if (mini is null && !hits.ContainsKey("menuBadge") && !popup && !isHomeTarget &&
                previous is "ap.map" or "ap.region" && !HasPanel(allowCard: true))
            {
                await RecognizeText("header", token, HeaderExtras).ConfigureAwait(false);
                // The details crop already covers the teleport button and the region switch.
                if (detail != TeleportRead.None)
                {
                    await RecognizeText("details", token, DetailsExtras).ConfigureAwait(false);
                    scannedDetails = true;
                    scannedTeleportArea = true;
                }
                else
                {
                    await RecognizeText("regionEntry", token, RegionEntryExtras).ConfigureAwait(false);
                    scannedTeleportArea = true;
                }
                bool mapHit = hits.ContainsKey("atlasTitle") || hits.ContainsKey("localTitle") ||
                    hits.ContainsKey("mapSwitch") || hits.ContainsKey("teleport");
                bool otherPage = hits.ContainsKey("mailTitle") || hits.ContainsKey("dailyTitle") ||
                    hits.ContainsKey("danger");
                mapFastPath = mapHit && !otherPage;
            }
            if (!mapFastPath)
                await RecognizeText("all", token).ConfigureAwait(false);
        }
        else if (mini is not null)
        {
            if (!hits.ContainsKey("flying"))
                await RecognizeText("rideArea", token).ConfigureAwait(false);
            if (target == "ap.interact")
                await RecognizeText("interactArea", token).ConfigureAwait(false);
        }

        if (probeRevive && (!hits.ContainsKey("revive") || !hits.ContainsKey("defeatTitle")) && !hits.ContainsKey("danger"))
            await RecognizeText("revivePanel", token, ["reviveAction", "dialog", "dialogButton"]).ConfigureAwait(false);
        if (mini is null)
        {
            if (hits.ContainsKey("subscriptionDays") != hits.ContainsKey("subscriptionDelivery"))
                await RecognizeText("subscriptionArea", token).ConfigureAwait(false);
            if (hits.ContainsKey("receiptTitle") != hits.ContainsKey("receiptBlank"))
                await RecognizeText(hits.ContainsKey("receiptTitle") ? "receiptFooter" : "receiptHeader", token)
                    .ConfigureAwait(false);
        }
        if (!scannedTeleportArea && hits.ContainsKey("atlasTitle") && !hits.ContainsKey("mapSwitch") && !hits.ContainsKey("teleport"))
            await RecognizeText("changeWorld", token).ConfigureAwait(false);
        // Side arrows name the neighbouring region. Only the centred title identifies the current map.
        if (hits.ContainsKey("mapSwitch") && !hits.ContainsKey("mapName.felis") &&
            !hits.ContainsKey("mapName.sprout-valley") && !hits.ContainsKey("teleport"))
            await RecognizeText("activeRegion", token).ConfigureAwait(false);
        if (hits.ContainsKey("worldTitle") && !hits.ContainsKey("mapSwitch") && !hits.ContainsKey("teleport"))
        {
            if (!hits.ContainsKey("sproutCard")) await RecognizeText("sproutLabel", token).ConfigureAwait(false);
            if (!hits.ContainsKey("felisCard")) await RecognizeText("felisLabel", token).ConfigureAwait(false);
            if (hits.TryGetValue("sproutCard", out var first)) hits["mapName.sprout-valley"] = first;
            if (hits.TryGetValue("felisCard", out var second)) hits["mapName.felis"] = second;
        }
        if (bossDetail && mini == null)
        {
            // A boss detail has the boss name instead of the ordinary teleport node title.
            // Re-read the right pane at its original scale, including costs and locked states.
            if (!scannedDetails)
                await RecognizeText("details", token, DetailsExtras).ConfigureAwait(false);
            if (!hits.ContainsKey("teleport"))
                await RecognizeText("teleportButton", token).ConfigureAwait(false);
            if (mapFastPath && panelLabels.Count == 0)
                await RecognizeText("panelHeader", token, PanelHeaderExtras).ConfigureAwait(false);
        }
        else if (mini == null && (hits.ContainsKey("teleportTitle") || hits.ContainsKey("teleport") ||
            target == "ap.map" || hits.ContainsKey("atlasTitle") || hits.ContainsKey("mapSwitch") ||
            hits.ContainsKey("mapTools")))
        {
            if (mapFastPath && !scannedDetails && !hits.ContainsKey("teleport") &&
                target == "ap.map" && !hits.ContainsKey("mapSwitch"))
            {
                await RecognizeText("details", token, DetailsExtras).ConfigureAwait(false);
                scannedDetails = true;
            }
            if (!hits.ContainsKey("teleport") && (hits.ContainsKey("teleportTitle") ||
                !scannedDetails && (!scannedTeleportArea || !hits.ContainsKey("mapSwitch"))))
                await RecognizeText("teleportButton", token).ConfigureAwait(false);
            if (hits.ContainsKey("teleport"))
            {
                if (mapFastPath && !scannedDetails)
                    await RecognizeText("details", token, DetailsExtras).ConfigureAwait(false);
                if (!hits.ContainsKey("teleportTitle"))
                    await RecognizeText("panelHeader", token, PanelHeaderExtras).ConfigureAwait(false);
            }
            if (detail != TeleportRead.Options && !hits.ContainsKey("teleportTitle") && !hits.ContainsKey("teleport"))
                hits.Remove("transportCost");
        }
        else if (!hits.ContainsKey("teleportTitle") && !hits.ContainsKey("teleport"))
            hits.Remove("transportCost");

        // A node option and the actual detail header may have identical text.
        if (mini is null && detail == TeleportRead.Options && !hits.ContainsKey("teleport") && !hits.ContainsKey("transportCost") &&
            !hits.ContainsKey("teleportTitle") && !hits.ContainsKey("customMarker") && !hits.ContainsKey("danger"))
            await RecognizeText("mapOptions", token).ConfigureAwait(false);

        if (mini is null && isHomeTarget)
            await HomeControls(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        string page = ScreenSignature.Select(rules.Pages, hits, graph, previous, target) ?? "ap.unknown";
        if (page == "ap.loading")
        {
            hits.Clear();
            return Scene(page);
        }
        string[] layers = rules.Overlays.Where(rule => rule.Matches(hits)).Select(rule => rule.Id).ToArray();
        string? overlay = layers.FirstOrDefault();
        if (overlay == "ap.cost")
        {
            if (target == "ap.hatch" && hits.ContainsKey("cardPrompt") && hits.TryGetValue("confirmCard", out var confirm))
            {
                hits.Clear();
                hits["confirmCard"] = confirm;
                return Scene(page, layers);
            }
            // Never expose the underlying page's controls while a protected prompt is on top.
            PixelRect warning = hits.GetValueOrDefault("danger", hits.GetValueOrDefault("transportCost", Area("centerPanel")));
            hits.Clear();
            hits["danger"] = warning;
            if (Shape("dialogClose") is { } cancel) hits["close"] = cancel;
            return Scene(page, layers);
        }

        if (overlay is not null)
        {
            hits.Remove("combat");
            if (Shape("dialogClose") is { } cross) hits["close"] = cross;
            else if (hits.ContainsKey("modal")) hits.Remove("close");
        }

        if (page is "ap.map" or "ap.region" || page == "ap.unknown" && overlay is null)
            hits["mapView"] = Area(overlay == "ap.teleport" ? "detailView" : "viewport");
        if (page is not ("ap.map" or "ap.region") || overlay != "ap.teleport") hits.Remove("teleport");
        if (page is not ("ap.mail" or "ap.daily") || overlay is not null) hits.Remove("claim");
        if (overlay != "ap.reconnect") hits.Remove("reconnect");
        if (overlay is not ("ap.settlement" or "ap.blocker")) hits.Remove("dismiss");
        return Scene(page, layers);
    }

    private Scene Scene(string page, params string[] layers) =>
        new(frame.Sequence, page, layers.FirstOrDefault(), hits, heading, camera) {
            Layers = layers, PanelLabels = [.. panelLabels],
            Interactions = layers.Length == 0 ? interactions : []
        };

    private PixelRect Area(string name) =>
        rules.Areas.TryGetValue(name, out var area) ? area.Bounds(content) : default;

    private PixelRect? Shape(string id)
    {
        if (shapes.TryGetValue(id, out var found)) return found;
        if (rules.Templates.TryGetValue(id, out var item) && !item.Rule.Alpha)
            found = Raster.Template(pixels, Area(item.Rule.Area), item.Pattern, item.Rule, scale);
        return shapes[id] = found;
    }

    private InteractionRow[] MapRows(IReadOnlyList<TextHit> words)
    {
        int Rank(string key, string text) => rules.Words.TryGetValue(key, out var rule)
            ? TextMatch.Rank(text, rule.Positive, rule.Negative, rule.Exact) : 0;
        // Keep the full text for OCR, but only menu-row centres can become click or scroll targets.
        var centers = Area("mapOptionCenters");
        return words.Where(line => centers.Contains(line.Bounds.Center)).Select(line =>
        {
            int node = Rank("nodeOption", line.Text);
            return new InteractionRow(line.Text, line.Bounds, node > 0, Rank("otherOption", line.Text) > 0, node == 2);
        }).ToArray();
    }

    private async ValueTask RecognizeText(string scope, CancellationToken token, string[]? extraAreas = null)
    {
        var area = Area(scope);
        if (area.Width < 2 || area.Height < 2) return;
        IReadOnlyList<TextHit>? words;
        if (ocrEngine == "onnx")
        {
            words = model?.Invoke()?.Read(pixels, area, token);
            if (words is null || words.Count == 0)
                words = await readText(frame, area, rules.Locale, token).ConfigureAwait(false);
        }
        else
        {
            words = await readText(frame, area, rules.Locale, token).ConfigureAwait(false);
            // Blank optional controls are common in home views; only fall back to the model on page/menu entries.
            bool allowFallback = isHomeTarget
                ? scope is "all" or "homeEntry"
                : scope is not ("rideArea" or "interactArea");
            if (ocrEngine == "hybrid" && words.Count == 0 && allowFallback)
                words = model?.Invoke()?.Read(pixels, area, token) ?? words;
        }

        if (scope is "interactArea" or "mapOptions")
        {
            words = InteractionRows.Lines(words, area);
            if (scope == "mapOptions")
            {
                interactions = MapRows(words);
                return;
            }
            interactions = words.Select(line => new InteractionRow(line.Text, line.Bounds)).ToArray();
        }
        Dictionary<string, double> quality = [];
        if (scope is "duration" or "firstClock")
        {
            var joined = string.Concat(words.OrderBy(w => w.Bounds.Center.X).Select(w => w.Text));
            HomeLine(TextMatch.Compact(joined), area, scope);
            if (scope == "firstClock") return;
        }
        if (scope == "cardPrompt" && rules.Words.TryGetValue(scope, out var prompt))
        {
            string sentence = string.Concat(words.OrderBy(w => w.Bounds.Center.X).Select(w => w.Text));
            if (TextMatch.Accepts(sentence, prompt.Positive, exact: true)) hits[scope] = area;
        }
        foreach (var line in words)
        {
            string text = TextMatch.Compact(line.Text);
            if (scope is "all" or "amount" or "queue" or "recipes" or "smeltRecipes" or "product") HomeLine(text, line.Bounds, scope);
            if (text.Length == 0) continue;
            if (Area("panelHeader").Contains(line.Bounds.Center) && Area("details").Contains(line.Bounds.Center))
                panelLabels.Add(text);
            foreach (var (name, condition) in rules.Words)
            {
                if (condition.Area == "mapOptions" || condition.Area == "interactArea" && scope != "interactArea") continue;
                if (scope != "all" && condition.Area != scope && name != "danger" &&
                    !(scope == "revivePanel" && name == "purchaseOffer") &&
                    (extraAreas is null || !extraAreas.Contains(condition.Area))) continue;
                if (!Area(condition.Area).Contains(line.Bounds.Center)) continue;
                if (name == "teleportTitle" && Area("mapOptions").Contains(line.Bounds.Center)) continue;
                int rank = TextMatch.Rank(text, condition.Positive, condition.Negative, condition.Exact);
                if (rank == 0) continue;
                if (name is "idleSlot" or "readySlot") Slot(name, line.Bounds);
                double score = line.Score + rank;
                if (quality.TryGetValue(name, out double current))
                {
                    if (current > score) continue;
                    if (current == score && !(name == "teleport" && line.Bounds.Center.Y > hits[name].Center.Y)) continue;
                }
                quality[name] = score;
                hits[name] = line.Bounds;
            }
        }
    }

    private PixelRect? DetectCompass()
    {
        var settings = rules.Hud;
        int cx = content.X + (int)Math.Round(settings.CenterX * scale);
        int cy = content.Y + (int)Math.Round(settings.CenterY * scale);
        int radius = (int)Math.Round(settings.Radius * scale);

        PixelRect? Verify(int x, int y, int r, bool fixedHud = false)
        {
            if (r <= 2) return null;
            double ring = Compass.Ring(frame, x, y, r);
            var candidate = Compass.Arrow(frame, x, y, r / settings.Radius);
            // Against bright scenery the translucent rim peaks inside its actual radius.
            // Verify the rim near a clear player arrow without rescaling the terrain crop.
            if (ring < 2.7 && fixedHud && candidate.Score > .56)
            {
                for (int inset = 1; inset <= Math.Ceiling(4 * scale); inset++)
                {
                    ring = Compass.Ring(frame, x, y, r - inset);
                    if (ring >= 2.7) break;
                }
            }
            if (ring < 2.7) return null;
            if (candidate.Score < .38 && ring < 8.2) return null;
            if (candidate.Score > .56) heading = candidate.Angle;
            return new(x - r, y - r, 2 * r, 2 * r);
        }

        if (Verify(cx, cy, radius, fixedHud: true) is { } normal) return normal;

        // Some clients pin the HUD to a centred safe area on wide displays.
        int extra = Math.Max(0, (content.Width - (int)Math.Round(1920 * scale)) / 2);
        if (extra > 0 && Verify(cx + extra, cy, radius, fixedHud: true) is { } centered) return centered;

        var search = new PixelRect(cx - radius, cy - radius, 2 * radius + extra, 2 * radius).Intersect(content);
        foreach (var box in Compass.Candidates(pixels, search, scale).OrderBy(b => Math.Abs(b.X - cx) + Math.Abs(b.Y - cy)).Take(8))
        {
            int x = box.X + box.Width / 2, y = box.Y + box.Height / 2;
            double best = 0;
            int size = radius;
            for (int trial = Math.Max(3, (int)(radius * .7)); trial <= radius * 1.35; trial++)
            {
                double score = Compass.Ring(frame, x, y, trial);
                if (score > best) (best, size) = (score, trial);
            }
            if (best > 4.5 && Verify(x, y, size) is { } adjusted) return adjusted;
        }
        return null;
    }

    private PixelRect? FlightKeys()
    {
        PixelRect zone = Area("keys");
        if (zone.Width < 2 || zone.Height < 2) return null;
        using var sample = pixels.Crop(zone);
        using var white = new Mat();
        Cv2.InRange(sample, new Scalar(220, 220, 220, 0), Scalar.All(255), white);
        Cv2.FindContours(white, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var caps = contours.Select(c => Cv2.BoundingRect(c)).Where(r =>
            r.Width >= 34 * scale && r.Width < 85 * scale && r.Height >= 13 * scale && r.Height <= 25 * scale).ToArray();
        foreach (var a in caps)
        foreach (var b in caps)
            if (Math.Abs(a.Right - b.Right) < 4 * scale && Math.Abs(b.Y - a.Y - 38 * scale) < 4 * scale &&
                a.Width - b.Width > 9 * scale) return zone;
        return null;
    }

    private PixelRect? EnemyBar()
    {
        var area = Area("enemy");
        if (area.Width < 1 || area.Height < 1) return null;
        using var sample = pixels.Crop(area);
        using var red = new Mat();
        Cv2.InRange(sample, new Scalar(10, 8, 174, 0), new Scalar(135, 119, 255, 255), red);
        Cv2.FindContours(red, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        foreach (var contour in contours)
        {
            Rect r = Cv2.BoundingRect(contour);
            if (r.Width > 110 * scale && r.Height >= 3 * scale && r.Height <= 19 * scale &&
                r.Width > 14 * r.Height && Cv2.ContourArea(contour) > r.Width * r.Height * .6)
                return new(area.X + r.X, area.Y + r.Y, r.Width, r.Height);
        }
        return null;
    }

    private bool HasPanel(bool allowCard = false)
    {
        var area = Area("centerPanel");
        if (area.Width < 1 || area.Height < 1) return false;
        using var sample = pixels.Crop(area);
        using var gray = sample.Gray();
        using var shapes = new Mat();
        Cv2.Threshold(gray, shapes, 185, 255, ThresholdTypes.Binary);
        Cv2.FindContours(shapes, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        return contours.Any(line =>
        {
            var rect = Cv2.BoundingRect(line);
            bool wide = rect.Width > 105 * scale && rect.Height > 34 * scale && rect.Width > 2 * rect.Height;
            bool card = allowCard && rect.Width > 180 * scale && rect.Height > 80 * scale;
            return (wide || card) && Cv2.ContourArea(line) > rect.Width * rect.Height * .63;
        });
    }

    public void Dispose() => pixels.Dispose();
}
