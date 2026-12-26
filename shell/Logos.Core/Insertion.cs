namespace Logos.Core;

// insertion decision logic, pure. the shell executes the plan against
// the real clipboard / sendinput and reports what happened.
public enum InsertionStrategy
{
    None,            // empty text: insert nothing, say nothing
    ClipboardPaste,  // save clipboard, set text, ctrl+v, restore
    KeyInjection,    // type it via unicode key events
}

public static class InsertionPlanner
{
    public static InsertionStrategy Plan(string text, bool clipboardUsable)
    {
        if (string.IsNullOrEmpty(text)) return InsertionStrategy.None;
        return clipboardUsable ? InsertionStrategy.ClipboardPaste : InsertionStrategy.KeyInjection;
    }

    // after a failed paste, typing is the fallback; after a failed
    // injection there is nothing quieter left — fail loudly with the
    // text still recoverable from the take record.
    public static InsertionStrategy Fallback(InsertionStrategy attempted) =>
        attempted == InsertionStrategy.ClipboardPaste
            ? InsertionStrategy.KeyInjection
            : InsertionStrategy.None;

    // restore the saved clipboard only if it still holds our text —
    // if the user copied something else in the meantime, theirs wins.
    public static bool ShouldRestore(string savedText, string currentText, string insertedText) =>
        savedText != null && currentText == insertedText;
}
