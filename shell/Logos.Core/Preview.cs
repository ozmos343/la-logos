namespace Logos.Core;

// preview hold: the preview decodes a sliding last-12s
// window, so a pause pushes spoken words out of the
// window and the decode comes back empty or as a
// shrinking fragment of what was already shown. silence
// must not erase the preview (oz 2026-12-26): hold the
// last non-empty text until the decode brings new
// content. new content = text that is not merely a
// fragment of what is already held.
public static class PreviewText
{
    public static string Resolve(string held, string incoming)
    {
        var next = (incoming ?? "").Trim();
        var current = (held ?? "").Trim();
        if (next.Length == 0)
            return current;
        if (current.Length == 0)
            return next;
        // window slid past the speech: incoming is a
        // shorter fragment of the held text (suffix or
        // substring, case/punctuation-insensitive).
        // keep holding; resumed speech decodes to text
        // with words the held text does not contain.
        if (next.Length < current.Length
            && Normalize(current).Contains(Normalize(next)))
            return current;
        return next;
    }

    private static string Normalize(string text)
    {
        var chars = text.ToLowerInvariant()
            .Where(c => char.IsLetterOrDigit(c)
                || char.IsWhiteSpace(c))
            .ToArray();
        return string.Join(" ",
            new string(chars).Split(
                (char[])null,
                StringSplitOptions.RemoveEmptyEntries));
    }
}
