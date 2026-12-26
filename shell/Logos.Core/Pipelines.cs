namespace Logos.Core;

// pipeline definitions as the module sees them (oz
// 2026-12-26): la.logos is a voice-to-text pipeline host,
// dictation is one pipeline. a keybind selects a pipeline
// by naming its hold command; press/release/esc/enter
// edges drive whichever pipeline the bind names. brain
// definitions are canonical (GET /pipelines); this table
// is the module's command surface over them, populated by
// declaration -- dispatch table, not a hardcoded switch.
public sealed record PipelineCommand(
    string PipelineId,
    string CommandId,
    string Title,
    string Description,
    string Keywords,
    bool Insert,
    // caps-gesture pipeline: double-tap flips caps for
    // real. dictation only -- it owns the caps bind.
    // every other pipeline's double-tap cancels its take
    // and never touches caps (oz f9 phoneme, 2026-12-26:
    // pressing f9 twice enabled caps lock).
    bool CapsGesture = false)
{
    // hold-bind action family: press = Action,
    // release/esc/enter = Action + suffix. dictation keeps
    // its shipped logos-hold family exactly.
    public string PressAction =>
        PipelineId == "dictation"
            ? "logos-hold"
            : "logos-" + PipelineId;
    public string ReleaseAction => PressAction + "-release";
    public string EscAction => PressAction + "-esc";
    public string EnterAction => PressAction + "-enter";
    public string ToggleAction => PressAction + "-toggle";
}

public static class Pipelines
{
    public const string DefaultId = "dictation";

    public static readonly PipelineCommand[] All =
    {
        new("dictation", "logos.hold",
            "hold caps dictation",
            "caps push-to-talk / tap toggle " +
            "(hold bind; palette use is toggle)",
            "dictation dictate hold caps record mic",
            Insert: true,
            CapsGesture: true),
        new("streaming", "logos.streaming",
            "hold for streaming dictation",
            "tokens stream live to the overlay, " +
            "formatted segments insert at silence " +
            "boundaries (hold bind)",
            "streaming live dictation tokens zipformer",
            Insert: true),
        new("phoneme", "logos.phoneme",
            "hold for phonemes",
            "live ipa phoneme stream in the overlay, " +
            "phonemes insert at cursor on release " +
            "(toy; hold bind)",
            "phoneme ipa toy sounds overlay",
            Insert: true),
        new("ipa-words", "logos.ipa-words",
            "hold for ipa words",
            "phonemes -> nearest english words, " +
            "insert at cursor on release (hold bind)",
            "ipa words madness phoneme overlay",
            Insert: true),
    };

    private static readonly Dictionary<string, PipelineCommand>
        ById = All.ToDictionary(p => p.PipelineId);

    private static readonly Dictionary<string, (PipelineCommand Pipeline, string Edge)>
        ByAction = BuildActionTable();

    private static Dictionary<string, (PipelineCommand, string)>
        BuildActionTable()
    {
        var table =
            new Dictionary<string, (PipelineCommand, string)>();
        foreach (var p in All)
        {
            table[p.PressAction] = (p, "press");
            table[p.ReleaseAction] = (p, "release");
            table[p.EscAction] = (p, "esc");
            table[p.EnterAction] = (p, "enter");
            table[p.ToggleAction] = (p, "toggle");
        }
        return table;
    }

    public static PipelineCommand Get(string pipelineId) =>
        ById.TryGetValue(pipelineId, out var p)
            ? p
            : throw new InvalidOperationException(
                "unknown la.logos pipeline " + pipelineId);

    // resolve a dispatched action to its pipeline + edge;
    // false when the action is not a pipeline edge.
    public static bool TryResolveAction(
        string action,
        out PipelineCommand pipeline,
        out string edge)
    {
        if (ByAction.TryGetValue(action, out var hit))
        {
            pipeline = hit.Pipeline;
            edge = hit.Edge;
            return true;
        }
        pipeline = null;
        edge = "";
        return false;
    }
}
