using System;
using System.Linq;
using System.Reflection;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;
using T = RynthCore.Plugin.RynthAi.LegacyUi.NavPointType;
using RT = RynthCore.Plugin.RynthAi.LegacyUi.NavRouteType;

namespace RynthCore.RynthAiHostTests.Tests;

// R-20261211-215549-ea15 (and R-20261206-042328-4073): the client's gesture state stuck busy after the last kill.
// The character ran in place; navigation took it for terrain (jumps, escape bursts), the hunt left monsters out.
//   - Stuck animation and no movement: no jump, no escape, no stuck count, no snag, one line saying why.
//   - The same without the stuck animation: the jump and escapes as before.
//   - Peace and back once after 5 s stuck with nothing near; not mid-fight, not with a monster near or a hit lately.
internal static class AnimStuckNavTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private const double NS0 = 42.0, EW0 = 33.0;
    private static long _now;

    public static void Register(Runner r)
    {
        r.Add("anim stuck nav (R-20261211-215549-ea15): standing still with the animation stuck, no jump, no escape, no stuck count; one line says why", NavWaits);
        r.Add("anim stuck nav (R-20261211-215549-ea15): standing still without the stuck animation, the jump and escapes run as before", NavStuckAsBefore);
        r.Add("anim stuck nav (R-20261211-215549-ea15): the hunt records no snag and leaves nothing out while the animation reads stuck", HuntNoSnag);
        r.Add("anim stuck: reads stuck after 3 s busy with nothing of ours in flight, not before, not with a use or cast open", ReadsStuck);
        r.Add("anim stuck flip (R-20261211-215549-ea15): 5 s stuck with nothing to fight flips Peace then back once; the next flip waits 15 s", FlipOnceThenCooldown);
        r.Add("anim stuck flip (R-20261211-215549-ea15): no flip with a monster near, a recent hit, a target, or already in Peace", NoFlipInDanger);
        r.Add("anim stuck flip (R-20261211-215549-ea15): the check after the way back says cleared or still busy; with idle peace the stance stays Peace", FlipChecks);
    }

    private static void At(double north, double east, float z = 0f) => FakeHost.SetNavPosition(NS0 + north / 240.0, EW0 + east / 240.0, z);

    private static NavPoint Pt(double north, double east) => new() { Type = T.Point, NS = NS0 + north / 240.0, EW = EW0 + east / 240.0, Z = 0 };

    private static NavigationEngine Engine(bool animStuck, NavRouteParser route, out LegacyUiSettings s)
    {
        _now = 1_000_000;
        NavigationEngine.Clock = static () => _now;
        var host = FakeHost.Create();
        s = new LegacyUiSettings { IsMacroRunning = true, EnableNavigation = true, CurrentRoute = route, ActiveNavIndex = 0 };
        return new NavigationEngine(host, s) { AnimationStuck = () => animStuck };
    }

    private static NavRouteParser Walk(bool hunt, double north)
    {
        var r = new NavRouteParser { RouteType = hunt ? RT.Once : RT.Circular, OutdoorHuntWalk = hunt };
        r.Points.Add(Pt(north, 0));
        return r;
    }

    private static void NavWaits()
    {
        FakeHost.Reset();
        At(0, 0);
        var e = Engine(true, Walk(false, 30), out _);
        for (int i = 0; i < 160; i++) { _now += 100; e.Tick(); }   // 16 s frozen, autorun on
        Check.Eq(FakeHost.Logs.Count(l => l.StartsWith("Nav: stuck x", StringComparison.Ordinal)), 0, "no stuck line: " + string.Join(" || ", FakeHost.Logs.TakeLast(6)));
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("escape burst") || l.Contains("recovery #")), 0, "no escape burst or detour");
        Check.Eq(e.StuckSpotHits, 0, "no stuck spot recorded");
        Check.Eq(e.GetStateSnapshot().StuckCount, 0, "the stuck count did not grow");
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("waiting on the animation, not terrain") && l.Contains("R-20261211-215549-ea15")), 1, "one line, citing the report");
    }

    private static void NavStuckAsBefore()
    {
        FakeHost.Reset();
        At(0, 0);
        var e = Engine(false, Walk(false, 30), out _);
        for (int i = 0; i < 160; i++) { _now += 100; e.Tick(); }
        var lines = FakeHost.Logs.Where(l => l.StartsWith("Nav: stuck x", StringComparison.Ordinal)).ToList();
        Check.True(lines.Count >= 3, "stuck lines as before: " + string.Join(" || ", lines));
        Check.True(lines[0].Contains(" jump"), "the jump first");
        Check.True(lines.Any(l => l.Contains("escape burst")), "then the escapes");
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("waiting on the animation")), 0, "no animation line");
    }

    private static void HuntNoSnag()
    {
        FakeHost.Reset();
        _now = 1_000_000;
        NavigationEngine.Clock = static () => _now;
        var host = FakeHost.Create();
        var p = new RynthAiPlugin();
        typeof(RynthCore.PluginCore.RynthPluginBase).GetMethod("Attach", Any)!.Invoke(p, new object[] { FakeHost.LastApi });
        var dash = new LegacyDashboardRenderer(host);
        var e = new NavigationEngine(host, dash.Settings) { AnimationStuck = () => (bool)typeof(RynthAiPlugin).GetField("_animReadsStuck", Any)!.GetValue(p)! };
        void Set(string f, object? v) => typeof(RynthAiPlugin).GetField(f, Any)!.SetValue(p, v);
        Set("_dashboard", dash);
        Set("_navigationEngine", e);
        Set("_animReadsStuck", true);
        At(0, 0, 30f);
        dash.Settings.IsMacroRunning = true;
        var hunt = (OutdoorHunt)typeof(RynthAiPlugin).GetField("_hunt", Any)!.GetValue(p)!;
        var me = FakeHost.PlayerPose;
        hunt.Start(DateTime.UtcNow, new OutdoorHunt.Vec(((me.Cell >> 24) & 0xFF) * 192.0 + me.X, ((me.Cell >> 16) & 0xFF) * 192.0 + me.Y, 30));
        var walk = Walk(true, 40);
        Set("_huntRoute", walk);
        dash.Settings.CurrentNavPath = string.Empty;
        dash.Settings.CurrentRoute = walk;
        dash.Settings.ActiveNavIndex = 0;
        dash.Settings.EnableNavigation = true;
        for (int i = 0; i < 160; i++) { _now += 100; e.Tick(); }
        typeof(RynthAiPlugin).GetMethod("TickOutdoorHunt", Any)!.Invoke(p, null);
        Check.Eq(hunt.SnagCount, 0, "no snag recorded");
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("Hunt: snag")), 0, "no snag line");
        Check.True(!hunt.Note.Contains("left out"), "nothing left out: " + hunt.Note);
    }

    // ── The predicate and the flip ────────────────────────────────────────────────────────────

    private static void ReadsStuck()
    {
        Check.False(AnimStuckFlip.ReadsStuck(true, 2_900, false), "2.9 s busy: not yet");
        Check.True(AnimStuckFlip.ReadsStuck(true, 3_000, false), "3 s busy, nothing of ours: stuck");
        Check.False(AnimStuckFlip.ReadsStuck(true, 60_000, true), "a use, cast or attack of ours in flight: not stuck");
        Check.False(AnimStuckFlip.ReadsStuck(false, 60_000, false), "a clear queue: not stuck");
    }

    private static AnimStuckFlip.Act S(AnimStuckFlip f, long now, long since, string blocked = "", bool target = false, int mode = CombatMode.Melee, bool back = true, bool busy = true)
        => f.Step(now, busy, busy ? now - since : 0, AnimStuckFlip.ReadsStuck(busy, now - since, false), target, blocked, mode, back);

    private static void FlipOnceThenCooldown()
    {
        var f = new AnimStuckFlip();
        long t0 = 100_000;
        Check.Eq(S(f, t0 + 4_900, t0), AnimStuckFlip.Act.None, "4.9 s: not yet");
        Check.Eq(S(f, t0 + 5_000, t0), AnimStuckFlip.Act.SendPeace, "5 s stuck, nothing near: Peace");
        f.PeaceSent(t0 + 5_000);
        Check.Eq(f.PriorMode, CombatMode.Melee, "the stance it was in is remembered");
        Check.Eq(S(f, t0 + 5_100, t0, mode: CombatMode.Melee), AnimStuckFlip.Act.None, "waits for Peace to read");
        Check.Eq(S(f, t0 + 5_300, t0, mode: CombatMode.NonCombat), AnimStuckFlip.Act.SendBack, "Peace read: back to the stance");
        f.BackSent(t0 + 5_300);
        Check.Eq(S(f, t0 + 7_400, t0, mode: CombatMode.Melee), AnimStuckFlip.Act.StillBusy, "still busy 2 s on");
        // Same episode: never again.
        Check.Eq(S(f, t0 + 30_000, t0), AnimStuckFlip.Act.None, "once per episode");
        // Inside the cooldown: a fresh episode 6 s old, 10 s after the flip at t0+5 s.
        var g = new AnimStuckFlip();
        g.PeaceSent(1_000); g.BackSent(1_300);
        S(g, 3_400, 0);   // StillBusy -> Idle
        S(g, 4_000, 0, busy: false);
        Check.Eq(S(g, 12_000, 6_000), AnimStuckFlip.Act.None, "a flip 11 s ago: waits out the 15 s");
        Check.Eq(S(g, 16_000, 6_000), AnimStuckFlip.Act.SendPeace, "16 s on: allowed");
        // A clear ends the episode; the next one flips once its own 5 s and the cooldown are past.
        S(f, t0 + 31_000, t0, busy: false);
        Check.Eq(S(f, t0 + 40_000, t0 + 34_000), AnimStuckFlip.Act.SendPeace, "a new episode past the cooldown flips again");
    }

    private static void NoFlipInDanger()
    {
        long t0 = 100_000, now = t0 + 8_000;
        Check.Eq(S(new AnimStuckFlip(), now, t0, blocked: "a monster in range"), AnimStuckFlip.Act.None, "a monster in range");
        Check.Eq(S(new AnimStuckFlip(), now, t0, blocked: "a monster attacked us 1.0 s ago"), AnimStuckFlip.Act.None, "a recent hit");
        Check.Eq(S(new AnimStuckFlip(), now, t0, target: true), AnimStuckFlip.Act.None, "mid-fight (a target)");
        Check.Eq(S(new AnimStuckFlip(), now, t0, mode: CombatMode.NonCombat), AnimStuckFlip.Act.None, "already in Peace");
        Check.Eq(S(new AnimStuckFlip(), now, t0), AnimStuckFlip.Act.SendPeace, "the same moment with nothing near flips");
    }

    private static void FlipChecks()
    {
        var f = new AnimStuckFlip();
        S(f, 10_000, 0);
        f.PeaceSent(10_000);
        S(f, 10_400, 0, mode: CombatMode.NonCombat);
        f.BackSent(10_400);
        Check.Eq(S(f, 11_000, 0, busy: false), AnimStuckFlip.Act.Cleared, "the queue cleared after the flip");

        // Idle peace wanted: nothing asked back, the check still runs.
        var g = new AnimStuckFlip();
        g.PeaceSent(10_000);
        Check.Eq(S(g, 10_400, 0, mode: CombatMode.NonCombat, back: false), AnimStuckFlip.Act.None, "no way back asked when idle peace keeps Peace");
        Check.Eq(S(g, 12_500, 0, mode: CombatMode.NonCombat, back: false), AnimStuckFlip.Act.StillBusy, "and the check says still busy");
    }
}
