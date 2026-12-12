using System;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

public sealed partial class RynthAiPlugin
{
    private readonly AnimStuckWatch _animStuck = new();
    private readonly AnimStuckFlip _animFlip = new();
    private bool _animReadsStuck;
    private bool _animHuntWaitLogged;

    internal Func<long> AnimClock = static () => Environment.TickCount64;

    /// <summary>
    /// The animation queue has read busy for AnimStuckFlip.StuckReadMs with nothing of ours in flight
    /// (R-20261211-215549-ea15). A character that doesn't move then is not stuck on terrain: navigation
    /// and the hunt read this before they jump, escape or leave a monster out.
    /// </summary>
    internal bool AnimationReadsStuck => _animReadsStuck;

    /// <summary>
    /// A client animation queue still busy well after the fight ended (R-20261206-042328-4073):
    /// log it, save the flight recorder once, and log how long it lasted when it clears.
    /// </summary>
    private void TickAnimStuck()
    {
        bool busy;
        try { busy = Host.HasGetCastBusyState && Host.GetCastBusyState() != 0; } catch { return; }
        bool hasTarget = _combatManager?.IsActivelyEngaged == true;
        long now = AnimClock();
        long busyFor = _animStuck.BusyMs(now);
        string ours = _combatManager?.OursInFlightNow(withBusyCount: false) ?? "";
        _animReadsStuck = AnimStuckFlip.ReadsStuck(busy, busyFor, ours.Length > 0);
        if (!_animReadsStuck) _animHuntWaitLogged = false;
        TickAnimFlip(now, busy, busyFor, hasTarget);
        switch (_animStuck.Sample(now, busy, hasTarget, out bool dump, out long busyMs))
        {
            case AnimStuckWatch.Step.Stuck:
                Host.Log($"[AnimStuck] the character's animation queue has read busy for {busyMs} ms with nothing to fight " +
                         $"(macro {(_dashboard?.Settings.IsMacroRunning == true ? "on" : "off")})" +
                         (dump ? " - flight recorder saved" : " - flight recorder already saved recently"));
                if (dump) FlightRecorderSignal.Dump(Host, "animation queue busy with nothing to fight");
                break;
            case AnimStuckWatch.Step.Cleared:
                Host.Log($"[AnimStuck] the animation queue reads clear after {busyMs} ms");
                break;
        }
    }

    /// <summary>Peace and back once, when the queue stays busy with nothing to fight and nothing near.</summary>
    private void TickAnimFlip(long now, bool busy, long busyFor, bool hasTarget)
    {
        var cm = _combatManager;
        if (cm == null) return;
        string blocked = cm.PeaceBlockedBy();
        int mode = cm.CurrentCombatMode;
        // Idle peace wanted: the stance stays Peace after the flip, as after the Magic recovery.
        bool wantBack = hasTarget || !cm.IdlePeaceWanted;
        switch (_animFlip.Step(now, busy, busyFor, _animReadsStuck, hasTarget, blocked, mode, wantBack))
        {
            case AnimStuckFlip.Act.SendPeace:
                if (Host.ChangeCombatModeFor(CombatMode.NonCombat, "AnimStuck", "the animation queue is stuck busy with nothing to fight (R-20261211-215549-ea15)"))
                {
                    _animFlip.PeaceSent(now);
                    Host.Log($"[AnimStuck] the queue has read busy for {busyFor} ms with nothing of ours in flight and nothing near: " +
                             "Peace, then back (R-20261211-215549-ea15)");
                }
                break;
            case AnimStuckFlip.Act.SendBack:
                if (Host.ChangeCombatModeFor(_animFlip.PriorMode, "AnimStuck", "back after the animation flip (R-20261211-215549-ea15)"))
                {
                    _animFlip.BackSent(now);
                    Host.Log($"[AnimStuck] back to stance {_animFlip.PriorMode}");
                }
                break;
            case AnimStuckFlip.Act.Cleared:
                Host.Log("[AnimStuck] the queue read clear within 2 s of the flip");
                break;
            case AnimStuckFlip.Act.StillBusy:
                Host.Log("[AnimStuck] the queue still reads busy 2 s after the flip");
                break;
        }
    }
}
