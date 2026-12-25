using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void ChestHandoffBoundaryChecks(ChestHandoffOptions calOpts)
    {
        // Handoff camera fusion: Seed inherits transit steering, Turn integrates clamped mouse pixels, and a single +90deg glitch is rejected.
        var handoffCourse = new MouseCourse();
        handoffCourse.Seed(126.0, 1000);
        int turnPx1 = Geometry.TurnPixels(125.8, 4.0);
        handoffCourse.Turn(turnPx1, 4.0);
        double expectedAfter1 = 126.0 + turnPx1 / 4.0;
        double? afterTurn = handoffCourse.Observe(null, null, null, 1300, stationaryFlight: true);
        Check(afterTurn is { } tDeg && Math.Abs(Geometry.Turn(tDeg, expectedAfter1)) < 0.1,
            "seeded MouseCourse integrates clamped handoff Turn pixels accurately without raw CameraDeg");
        int turnPx2 = Geometry.TurnPixels(Geometry.Turn(expectedAfter1, 251.8), 4.0);
        handoffCourse.Turn(turnPx2, 4.0);
        double? afterGlitch = handoffCourse.Observe(new Apap.Games.AzurPromilia.Vision.CameraBearing(341.0, 0.8, 0.9), null, null, 1500, stationaryFlight: true);
        Check(afterGlitch is { } gDeg && Math.Abs(Geometry.Turn(gDeg, 251.8)) < 1.0,
            "single +90deg conflicting camera reading is rejected instead of poisoning sweep bearing");
        double? afterAtlas = handoffCourse.Observe(new Apap.Games.AzurPromilia.Vision.CameraBearing(254.0, 0.8, 0.95), null, null, 1700, stationaryFlight: true);
        Check(afterAtlas is { } aDeg && Math.Abs(aDeg - 254.0) < 0.01 && handoffCourse.Source == "atlas",
            "agreeing reliable atlas bearing locks MouseCourse cleanly");

        // Grounded walk visual: reject opposite-hemisphere false detections at >=2m and allow close-range blind follow-up step.
        var walkPos = new WorldPoint(0, 0);
        var walkChest = new WorldPoint(0, -4.0);
        var centerBox = new ChestDetectionBox(0.5, 0.65, 0.1, 0.1, 0.85);
        Check(!ChestFlightMath.MatchesWalkBearing(walkPos, walkChest, 180.0, centerBox, calOpts),
            "grounded walk rejects false detection in opposite hemisphere at 4m");
        Check(ChestFlightMath.MatchesWalkBearing(walkPos, walkChest, 20.0, centerBox, calOpts),
            "grounded walk accepts chest detection in target hemisphere");
        Check(ChestFlightMath.MatchesWalkBearing(walkPos, new WorldPoint(0, -1.5), 180.0, centerBox, calOpts),
            "grounded walk exempts close range (<2m) from bearing rejection");
        var blindFollow = ChestFlightMath.PlanWalkVisual(null, 0, visualSteps: 1, aimTurns: 0, calOpts, blindSteps: 0, distanceMeters: 2.2);
        Check(blindFollow is { Action: "blind_forward", DurationMs: 220 },
            "grounded walk takes one close-range follow step if chest occludes right after visual approach");
        var noSecondBlind = ChestFlightMath.PlanWalkVisual(null, 0, visualSteps: 1, aimTurns: 0, calOpts, blindSteps: 1, distanceMeters: 2.2);
        Check(noSecondBlind.Action == "turn",
            "grounded walk limits blind follow-up to WalkVisualBlindFollowMaxSteps");
        var farBox = new ChestDetectionBox(0.46, 0.48, 0.08, 0.1, 0.88);
        var closeBox = new ChestDetectionBox(0.50, 0.80, 0.10, 0.12, 0.90);
        var normalFarStep = ChestFlightMath.PlanWalkVisual(farBox, 0, visualSteps: 0, aimTurns: 0, calOpts);
        var backoffFarStep = ChestFlightMath.PlanWalkVisual(farBox, 0, visualSteps: 0, aimTurns: 0, calOpts, afterBackoff: true);
        var backoffCloseStep = ChestFlightMath.PlanWalkVisual(closeBox, 0, visualSteps: 0, aimTurns: 0, calOpts, afterBackoff: true);
        var backoffSecondStep = ChestFlightMath.PlanWalkVisual(farBox, 0, visualSteps: 1, aimTurns: 0, calOpts, afterBackoff: true);
        Check(normalFarStep is { Action: "forward", DurationMs: <= 450 } &&
              backoffFarStep is { Action: "forward", DurationMs: > 700 and <= 780 } &&
              backoffCloseStep is { Action: "forward", DurationMs: < 300 } &&
              backoffSecondStep is { Action: "forward", DurationMs: <= 450 },
            "backoff visual reopen boosts first far forward W step to clear turn-around and backup gap without overshooting close or follow-up steps");
        Check(ChestFlightMath.IsAboveBottomHud(new ChestDetectionBox(0.57, 0.61, 0.08, 0.1, 0.90), 0.87),
            "normal in-world chest above bottom HUD passes filter");
        Check(!ChestFlightMath.IsAboveBottomHud(new ChestDetectionBox(0.12, 0.92, 0.04, 0.05, 0.77), 0.87),
            "bottom-left/bottom-right HUD icon false positive at y=0.92 is filtered out");

        // Turn-budget scaling for APAP learned TurnCalibration (460 px clamp) and bearing-cap fallback boundaries.
        Check(ChestFlightMath.EffectiveTurnBudget(2, 90.0, 3.2, maxCap: 8) == 2,
            "default 3.2 ppd preserves base sweep turn limit");
        Check(ChestFlightMath.EffectiveTurnBudget(6, 180.0, 3.2, maxCap: 12) == 6,
            "default 3.2 ppd preserves initial sweep turn limit");
        Check(ChestFlightMath.EffectiveTurnBudget(2, 90.0, 19.1, maxCap: 8) == 5,
            "high learned 19.1 ppd scales 90deg sweep budget to cover 460px per-turn clamp");
        Check(ChestFlightMath.EffectiveTurnBudget(6, 180.0, 19.1, maxCap: 12) == 9,
            "high learned 19.1 ppd scales initial 180deg sweep budget");
        Check(ChestFlightMath.EffectiveTurnBudget(2, 90.0, 80.0, maxCap: 8) == 8,
            "extreme 80 ppd stays bounded by maxCap");
        Check(ChestFlightMath.EffectiveTurnBudget(2, 90.0, double.NaN, maxCap: 8) == 2 &&
              ChestFlightMath.EffectiveTurnBudget(2, 90.0, 0.0, maxCap: 8) == 2,
            "invalid ppd falls back safely to base turn limit");
        Check(ChestFlightMath.CanDashAfterBearingTurnCap(-6.0, 12.0) &&
              !ChestFlightMath.CanDashAfterBearingTurnCap(22.0, 12.0) &&
              !ChestFlightMath.CanDashAfterBearingTurnCap(double.NaN, 12.0),
            "bearing turn-cap fallback allows small residual offset and rejects large or invalid offsets");
        Check(!ChestFlightMath.ShouldFallbackAirInteract(true, true, false, false, false, 2800, 2000, false, 7500, 3.6, 3.5, 2500, dashed: false) &&
              ChestFlightMath.ShouldFallbackAirInteract(true, true, false, false, false, 2800, 2000, false, 7500, 3.6, 3.5, 2500, dashed: true) &&
              ChestFlightMath.ShouldFallbackAirInteract(true, true, false, false, false, 2100, 2000, true, 7500, 3.6, 3.5, 2500, dashed: false),
            "non-dashed viewpoint F waits full prompt-gone window while dashed overshoot and still-visible F keep fast fallback");
        Check(calOpts.NudgeSettleMs >= 300, "WASD nudge settle leaves time for single-frame F prompt to appear before next step");
        Check(calOpts.TapMs == 60 && calOpts.WalkInteractTapMs == 90,
            "walking-stage interact tap uses 90ms while airborne/other taps stay at 60ms");

        // CapCruiseToViewpoint prevents overhead sky structures (e.g. Felis City airship) from forcing sky-high climbs.
        const string airshipJson = """
            {
              "map_id":"felis",
              "teleports":[{"name":"tp-city","map_unit_x":0,"map_unit_y":0,"elevation_meters":246.7}],
              "overrides":[
                {"chest_id":"c-plaza","viewpoint_override_map_xy":[20,0],"viewpoint_altitude_above_chest_meters":1.6,
                 "exit_policy":"SegmentEndTeleport","preferred_teleport":"tp-city","solo_segment":true,"cap_cruise_to_viewpoint":true}
              ],
              "chests":[{"id":"c-plaza","source_id":2,"map_id":"felis","world_x":0,"height_y":272.15,"world_z":0,"map_unit_x":25,"map_unit_y":0}]
            }
            """;
        var (airCfg, airOpt) = ChestCoordinateTransform.ParseMapPlanConfigJson(airshipJson);
        int agw = 40;
        var airAtlas = new AtlasInfo("felis", "1", 80, 80, 1.0);
        byte[] aTags = new byte[agw * agw];
        ushort[] aGq = new ushort[agw * agw];
        ushort[] aOq = new ushort[agw * agw];
        Array.Fill(aGq, (ushort)2500);
        Array.Fill(aOq, (ushort)4750); // 475m overhead airship
        var airMesh = NavMeshPack.Parse("felis", BuildSyntheticApnv(101, (ushort)agw, 2f, -40f, -40f, 0f, 0.1f, 0f, 0.1f, aTags, aGq, aOq, []), 1.0, 0, 0);
        var airSeg = new ChestRoutePlanner([airCfg], airOpt).BuildSegments("felis", airAtlas, airMesh, []).Single();
        Check(airSeg.Route.Points[0].AltitudeSeconds is > 2.2 and < 2.8 &&
              airSeg.Route.Points[1].AltitudeSeconds is < -0.25 and > -0.50,
            "cap_cruise_to_viewpoint climbs to viewpoint + clearance to clear railings without climbing to 475m airship");

        // Option A: Stationary heading hold across high-PPD multi-turn sweeps in minimap-icon blind zones and blind-sweep unwind.
        const double highPpd = 23.61;
        double tracked = ChestFlightMath.NormalizeHeading(190.0);
        var blindCourse = new MouseCourse();
        blindCourse.Seed(tracked, 1000);
        long tMs = 1550; // after 500ms SettleMs
        for (int i = 0; i < 9; i++)
        {
            double yaw = Geometry.Turn(tracked, 2.5);
            int px = Geometry.TurnPixels(yaw, highPpd);
            blindCourse.Turn(px, highPpd);
            tracked = ChestFlightMath.AdvanceHeading(tracked, px, highPpd);
            tMs += 350;
            double? obs = blindCourse.Observe(null, null, null, tMs, stationaryFlight: true);
            if (!obs.HasValue && ChestFlightMath.CanHoldStationaryHeading(1000, tMs, calOpts.StationaryHeadingHoldMs))
            {
                blindCourse.Seed(tracked, tMs);
                obs = tracked;
            }
            Check(obs.HasValue, $"stationary heading stays alive at turn {i + 1} despite >2500ms minimap blind zone");
        }
        Check(Math.Abs(Geometry.Turn(tracked, 2.5)) <= 1.0,
            "9 high-PPD clamped turns from 190deg reach 2.5deg accurately when stationary heading is preserved");
        Check(ChestFlightMath.CanHoldStationaryHeading(1000, 16000, 15000) &&
              !ChestFlightMath.CanHoldStationaryHeading(1000, 16001, 15000) &&
              !ChestFlightMath.CanHoldStationaryHeading(0, 1000, 15000),
            "stationary heading hold respects configured upper time bound");
        Check(Math.Abs(ChestFlightMath.BlindUnwindResidual(45.0, 12.0) - 45.0) < 0.01 &&
              Math.Abs(ChestFlightMath.BlindUnwindResidual(250.0, 12.0) - (-110.0)) < 0.01 &&
              ChestFlightMath.BlindUnwindResidual(-11.0, 12.0) == 0.0 &&
              ChestFlightMath.BlindUnwindResidual(double.NaN, 12.0) == 0.0,
            "blind sweep unwind computes shortest residual outside tolerance and stops inside tolerance");
    }
}
