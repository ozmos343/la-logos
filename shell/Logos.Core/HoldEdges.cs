namespace Logos.Core;

// hold-bind edge adapter, pure: la.keys dispatches raw
// press/release/esc edges as command actions (hold-<key>
// spec, contract v16); this maps those actions onto the
// gesture machine and reports whether conditional esc
// should be armed. gesture timing (hold/tap/double-tap)
// stays here, consumer-side, exactly as the deck contract
// intends. the module executes the returned actions and
// forwards EscArmed to the host seam; nothing here knows
// about windows, hooks, or the deck.
public sealed class HoldEdges
{
    // command id the [keys] ini override sits on, and the
    // slug conditional esc is armed by.
    public const string Slug = "logos.hold";
    public const string ToggleId = "logos.toggle";
    public const string CancelId = "logos.cancel";
    public const string StatusId = "logos.status";
    // every deck command id this module declares; host
    // validation requires each to start with the module
    // prefix "logos." (build 13 shipped dictation.* ids
    // and the generation was refused on device).
    public static readonly string[] CommandIds =
        Pipelines.All.Select(p => p.CommandId)
            .Concat(new[] { ToggleId, CancelId, StatusId })
            .ToArray();
    public const string LegacySlug = "dictation.hold";
    public const string PressAction = "logos-hold";
    public const string ReleaseAction = "logos-hold-release";
    public const string EscAction = "logos-hold-esc";
    // conditional enter, armed exactly while recording
    // (same shape as esc): enter ends the take, text
    // inserts, then enter is synthesized (end + send).
    // host seam needed: SetHoldEnterArmed(slug, armed)
    // beside SetHoldEscArmed -- not in contract 17, so
    // dispatch is wired module-side and arming waits on
    // the host (deck lane).
    public const string EnterAction = "logos-hold-enter";
    // default bind seeded into [keys] on first activate
    // when the slug has no override yet; rebinding in the
    // palette changes the key, never this shape.
    public const string DefaultBindSpec = "hold-capslock";

    private readonly GestureMachine _gestures;

    // pipeline the current/last take belongs to; a press
    // edge selects it. dictation until a pipeline bind
    // says otherwise.
    public string CurrentPipeline { get; private set; } =
        Pipelines.DefaultId;

    public HoldEdges(GestureMachine gestures)
    {
        _gestures = gestures;
    }

    public GestureMachine Gestures => _gestures;

    // palette/toggle selection: same rule as a press edge,
    // never switches pipeline mid-take.
    public void SelectPipeline(string pipelineId)
    {
        if (!_gestures.Recording)
            CurrentPipeline = Pipelines.Get(pipelineId).PipelineId;
    }

    // failed pipeline start: reset gesture/session state
    // so the next press (caps dictation included) starts
    // clean instead of stopping the dead take.
    public GestureAction AbortTake()
    {
        var action = _gestures.Abort();
        CurrentPipeline = Pipelines.DefaultId;
        return action;
    }

    // conditional esc is armed exactly while a take is
    // recording: esc cancels the take and never reaches
    // the foreground app; disarmed, esc is untouched.
    public bool EscArmed => _gestures.Recording;

    // enter armed exactly while recording, never else:
    // normal enter untouched when no take runs.
    public bool EnterArmed => _gestures.Recording;

    // route one dispatched action. returns null when the
    // action is not a hold edge (caller handles its other
    // commands), else the gesture actions to execute.
    public GestureAction? Dispatch(string action, long nowMs)
    {
        // dispatch table over pipeline definitions: every
        // pipeline's press/release/esc/enter family routes
        // here; a new pipeline is a table row, not a case.
        if (!Pipelines.TryResolveAction(
                action, out var pipeline, out var edge))
            return null;
        switch (edge)
        {
            case "press":
                // press selects the pipeline, unless a take
                // is already recording under another one.
                // caps flip scoped to the caps bind: both
                // the press and the take it lands on must
                // be the caps-gesture pipeline, so f9
                // double-tap (or f9 tap then caps press)
                // never toggles caps.
                var capsGesture = pipeline.CapsGesture
                    && Pipelines.Get(CurrentPipeline)
                        .CapsGesture;
                if (!_gestures.Recording)
                    CurrentPipeline = pipeline.PipelineId;
                return _gestures.CapsDown(
                    nowMs, capsGesture);
            case "release":
                return _gestures.CapsUp(nowMs);
            case "esc":
                return _gestures.EscDown(nowMs);
            case "enter":
                return _gestures.EnterDown(nowMs);
            default:
                return null;
        }
    }
}

// the brain sidecar declaration as plain data, one source
// the module maps onto the deck's dependency descriptor
// and ci packaging mirrors into module.json. the two
// carriers must agree or the host refuses the generation
// (contract v16); ci asserts the manifest against these
// values. sha256 is deliberately absent here: it is a
// build output, injected into the module compile and the
// manifest from the same computed hash.
public static class BrainDependency
{
    public const string Id = "brain";
    public const string Executable = "logos-brain.exe";
    public const string HealthUrl =
        "http://127.0.0.1:47841/status";
    public const bool Required = true;
    public const string Restart = "on-failure";
    public const int MaxRestarts = 5;
    public const int RestartWindowSeconds = 60;
    public const int BackoffMs = 500;
    public const int StopTimeoutMs = 3000;

    // model/python are settings, never artifact contents:
    // {ini:...} placeholders resolve from the deck ini at
    // every (re)start. empty model_dir reaches the brain
    // as an empty -model-dir, which it reports as asr
    // unavailable, loudly, instead of guessing a path.
    public static readonly string[] Args =
    {
        "-model-dir", "{ini:logos.model_dir=}",
        "-python", "{ini:logos.python=python}",
        "-threads", "4",
        "-phoneme-model-dir",
        "{ini:logos.phoneme_model_dir=}",
        "-streaming-model-dir",
        "{ini:logos.streaming_model_dir=}",
    };
}
