// ported from shell/Logos.Shell/Inserter.cs when la.logos became a
// casu-deck module; the standalone shell stays in tree as
// reference and is retired, so fixes land here now.
#nullable disable
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Logos.Core;

namespace CasuDeck.LaLogos;

// text insertion at the cursor: clipboard paste with save/restore,
// unicode key injection as fallback. failure is reported, never silent;
// the text stays in the brain's take record either way.
internal static class Inserter
{
    public sealed record Result(bool Ok, string How, string Error);

    public static async Task<Result> InsertAsync(string text)
    {
        var clipboardUsable = true;
        string saved = null;
        try
        {
            if (Clipboard.ContainsText()) saved = Clipboard.GetText();
        }
        catch
        {
            clipboardUsable = false;
        }

        var plan = InsertionPlanner.Plan(text, clipboardUsable);
        if (plan == InsertionStrategy.None)
            return new Result(true, "nothing to insert", "");

        if (plan == InsertionStrategy.ClipboardPaste)
        {
            var pasted = await TryPasteAsync(text, saved);
            if (pasted) return new Result(true, "clipboard paste", "");
            plan = InsertionPlanner.Fallback(plan);
        }

        if (plan == InsertionStrategy.KeyInjection)
        {
            return TryType(text)
                ? new Result(true, "key injection", "")
                : new Result(false, "key injection", "sendinput refused the keystrokes");
        }
        return new Result(false, "none", "no insertion strategy left");
    }

    private static async Task<bool> TryPasteAsync(string text, string saved)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            return false;
        }
        await Task.Delay(30);
        var ok = Native.SendKey(Native.VK_CONTROL, up: false, IntPtr.Zero)
            && Native.SendKey(Native.VK_V, up: false, IntPtr.Zero)
            && Native.SendKey(Native.VK_V, up: true, IntPtr.Zero)
            && Native.SendKey(Native.VK_CONTROL, up: true, IntPtr.Zero);
        await Task.Delay(200); // let the target app consume the paste
        try
        {
            var current = Clipboard.ContainsText() ? Clipboard.GetText() : null;
            if (InsertionPlanner.ShouldRestore(saved, current, text))
                Clipboard.SetText(saved);
        }
        catch
        {
            // restore is best-effort; the paste already happened
        }
        return ok;
    }

    private static bool TryType(string text)
    {
        foreach (var c in text)
        {
            if (c == '\n')
            {
                if (!Native.SendKey(0x0D, up: false, IntPtr.Zero)) return false;
                if (!Native.SendKey(0x0D, up: true, IntPtr.Zero)) return false;
                continue;
            }
            if (!Native.SendUnicodeChar(c, up: false)) return false;
            if (!Native.SendUnicodeChar(c, up: true)) return false;
            Thread.Sleep(1);
        }
        return true;
    }
}
