namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// The way out of a stuck gesture with nothing to fight: Peace, then back (R-20261211-215549-ea15).
/// The client's gesture state read busy for 111 s after the last kill; navigation took the
/// standing character for terrain and jumped, and the hunt left five monsters out. A change of
/// stance is what the Magic 'too busy' recovery does for the same kind of wedge.
/// One flip per stuck episode, FlipCooldownMs between flips, never with a monster near or a fight on.
/// </summary>
internal sealed class AnimStuckFlip
{
    public const long StuckReadMs = 3_000;      // busy this long with nothing of ours in flight: reads stuck
    public const long FlipAfterMs = 5_000;      // and this long before the flip
    public const long FlipCooldownMs = 15_000;
    public const long PeaceWaitMs = 3_000;      // Peace is given this long to read before the way back is asked
    public const long CheckAfterMs = 2_000;     // the queue is looked at this long after the way back

    public enum Act { None, SendPeace, SendBack, Cleared, StillBusy }
    private enum Phase { Idle, PeaceSent, BackSent }

    private Phase _phase;
    private bool _episodeFlipped;
    private long _lastFlipAt = long.MinValue / 2;
    private long _sentAt;

    public int PriorMode { get; private set; }

    /// <summary>The queue has read busy long enough, with nothing of ours in flight.</summary>
    public static bool ReadsStuck(bool busy, long busyMs, bool oursInFlight) => busy && busyMs >= StuckReadMs && !oursInFlight;

    /// <summary>The flip is under way (its Peace or the way back was sent).</summary>
    public bool Running => _phase != Phase.Idle;

    /// <summary>
    /// One sample. SendPeace / SendBack: the caller asks for it and reports Sent...; a refused ask is
    /// simply asked again next sample.
    /// </summary>
    public Act Step(long now, bool busy, long busyMs, bool stuck, bool hasTarget, string blockedBy, int mode, bool wantBack)
    {
        switch (_phase)
        {
            case Phase.PeaceSent:
                if (mode == CombatMode.NonCombat || now - _sentAt >= PeaceWaitMs)
                {
                    if (wantBack && PriorMode != CombatMode.NonCombat) return Act.SendBack;
                    _phase = Phase.BackSent;   // nothing to ask back: the check runs from here
                    _sentAt = now;
                }
                return Act.None;
            case Phase.BackSent:
                if (!busy) { _phase = Phase.Idle; _episodeFlipped = true; return Act.Cleared; }
                if (now - _sentAt >= CheckAfterMs) { _phase = Phase.Idle; return Act.StillBusy; }
                return Act.None;
        }

        if (!busy) { _episodeFlipped = false; return Act.None; }
        if (_episodeFlipped || !stuck || busyMs < FlipAfterMs || hasTarget || blockedBy.Length > 0) return Act.None;
        if (now - _lastFlipAt < FlipCooldownMs) return Act.None;
        if (mode == CombatMode.NonCombat) return Act.None;   // already Peace: nothing to flip
        PriorMode = mode;
        return Act.SendPeace;
    }

    public void PeaceSent(long now) { _phase = Phase.PeaceSent; _sentAt = now; _lastFlipAt = now; _episodeFlipped = true; }
    public void BackSent(long now) { _phase = Phase.BackSent; _sentAt = now; }
}
