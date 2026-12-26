namespace Logos.Core;

// caps lock gesture state machine, pure: timestamps in, actions out.
// the shell owns the hook and executes actions; this owns the timing.
//
//   hold caps        push-to-talk (press starts, release stops)
//   tap caps         toggle dictation; capture starts on the press,
//                    overlay waits out the double-tap window
//   double-tap caps  cancel the just-started take, toggle caps for real
//   esc              cancel any take
//   press while a toggle take runs: stop it
[Flags]
public enum GestureAction
{
    None = 0,
    StartTake = 1,     // begin capture + dictation.start
    StopTake = 2,      // dictation.stop with the wav, insert the text
    CancelTake = 4,    // dictation.cancel, discard
    ShowOverlay = 8,
    HideOverlay = 16,
    ToggleCaps = 32,   // the one deliberate caps flip
    SendEnter = 64,    // after insertion lands: synthesize enter
                       // (enter-ended take = end + send, oz
                       // 2026-12-26)
}

public enum GestureState
{
    Idle,
    Pressed,          // caps down, take running, hold-vs-tap undecided
    HoldRecording,    // caps still down past the tap threshold
    TapPending,       // released as a tap; toggle take running, double-tap window open
    ToggleRecording,  // toggle take running, overlay shown
    SwallowRelease,   // caps down but its release means nothing (toggle-stop / double-tap)
}

public sealed class GestureMachine
{
    public const long TapMaxMs = 300;        // release within this = tap
    public const long DoubleTapWindowMs = 350; // second tap inside this = double-tap; also the overlay delay

    public GestureState State { get; private set; } = GestureState.Idle;
    public bool Recording =>
        State is GestureState.Pressed or GestureState.HoldRecording
            or GestureState.TapPending or GestureState.ToggleRecording;
    public bool OverlayVisible { get; private set; }

    private long _pressAt;
    private long _tapReleasedAt;
    private long _takeStartedAt;
    private readonly long _maxTakeMs;

    public GestureMachine(long maxTakeMs = 300_000)
    {
        _maxTakeMs = maxTakeMs;
    }

    // capsGesture scopes the double-tap caps flip to the
    // caps bind: a non-caps pipeline bind (f9 phoneme)
    // double-tap cancels its take and never flips caps.
    // default true: the standalone shell's physical caps
    // hook is the caps bind by definition.
    public GestureAction CapsDown(
        long nowMs, bool capsGesture = true)
    {
        switch (State)
        {
            case GestureState.Idle:
                State = GestureState.Pressed;
                _pressAt = nowMs;
                _takeStartedAt = nowMs;
                return GestureAction.StartTake;
            case GestureState.TapPending:
                if (nowMs - _tapReleasedAt <= DoubleTapWindowMs)
                {
                    // double-tap: kill the just-started take;
                    // flip caps only on the caps bind.
                    // overlay never showed, so nothing to hide.
                    State = GestureState.SwallowRelease;
                    return GestureAction.CancelTake
                        | (capsGesture
                            ? GestureAction.ToggleCaps
                            : GestureAction.None);
                }
                // window already lapsed but tick had not run: treat as
                // toggle-stop below.
                State = GestureState.SwallowRelease;
                return Stop();
            case GestureState.ToggleRecording:
                State = GestureState.SwallowRelease;
                return Stop();
            default:
                return GestureAction.None; // auto-repeat / already handled
        }
    }

    public GestureAction CapsUp(long nowMs)
    {
        switch (State)
        {
            case GestureState.Pressed:
                if (nowMs - _pressAt <= TapMaxMs)
                {
                    State = GestureState.TapPending;
                    _tapReleasedAt = nowMs;
                    return GestureAction.None; // toggle take keeps running
                }
                State = GestureState.Idle;
                return Stop();
            case GestureState.HoldRecording:
                State = GestureState.Idle;
                return Stop();
            case GestureState.SwallowRelease:
                State = GestureState.Idle;
                return GestureAction.None;
            default:
                return GestureAction.None;
        }
    }

    // enter while recording ends the take like a release
    // and marks it send-after-insert. inert when idle:
    // enter is only armed while recording (host seam,
    // like conditional esc), so normal enter is untouched
    // otherwise. a caps still physically down (hold take
    // ended by enter) has its release swallowed.
    public GestureAction EnterDown(long nowMs)
    {
        switch (State)
        {
            case GestureState.Pressed:
            case GestureState.HoldRecording:
                State = GestureState.SwallowRelease;
                return Stop() | GestureAction.SendEnter;
            case GestureState.TapPending:
            case GestureState.ToggleRecording:
                State = GestureState.Idle;
                return Stop() | GestureAction.SendEnter;
            default:
                return GestureAction.None;
        }
    }

    // abort a take whose brain start failed (oz
    // 2026-12-26: streaming start failure wedged the
    // machine in toggle-recording, so the next caps
    // press read as toggle-stop of the dead take and
    // dictation never started). key still physically
    // down (Pressed/HoldRecording): swallow its release.
    // toggle states: straight to idle. idle/swallow:
    // nothing to reset.
    public GestureAction Abort()
    {
        switch (State)
        {
            case GestureState.Pressed:
            case GestureState.HoldRecording:
                State = GestureState.SwallowRelease;
                break;
            case GestureState.TapPending:
            case GestureState.ToggleRecording:
                State = GestureState.Idle;
                break;
            default:
                return GestureAction.None;
        }
        var action = GestureAction.None;
        if (OverlayVisible) action |= GestureAction.HideOverlay;
        OverlayVisible = false;
        return action;
    }

    public GestureAction EscDown(long nowMs)
    {
        if (!Recording) return GestureAction.None;
        State = GestureState.Idle;
        var action = GestureAction.CancelTake;
        if (OverlayVisible) action |= GestureAction.HideOverlay;
        OverlayVisible = false;
        return action;
    }

    // periodic timer: hold confirmation, overlay after the double-tap
    // window, max-take cap.
    public GestureAction Tick(long nowMs)
    {
        if (Recording && nowMs - _takeStartedAt >= _maxTakeMs)
        {
            State = GestureState.Idle;
            return Stop();
        }
        switch (State)
        {
            case GestureState.Pressed when nowMs - _pressAt > TapMaxMs:
                State = GestureState.HoldRecording;
                OverlayVisible = true;
                return GestureAction.ShowOverlay;
            case GestureState.TapPending when nowMs - _tapReleasedAt > DoubleTapWindowMs:
                State = GestureState.ToggleRecording;
                OverlayVisible = true;
                return GestureAction.ShowOverlay;
            default:
                return GestureAction.None;
        }
    }

    private GestureAction Stop()
    {
        var action = GestureAction.StopTake;
        if (OverlayVisible) action |= GestureAction.HideOverlay;
        OverlayVisible = false;
        return action;
    }
}
