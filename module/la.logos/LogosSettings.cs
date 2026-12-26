using System;
using System.Collections.Generic;
using System.Globalization;
using Logos.Core;

namespace CasuDeck.LaLogos
{
    // [logos] ini section -> ShellSettings, pure mapping.
    // the deck options surface renders the rows declared in
    // LogosModule.SettingsRows and persists them to ini;
    // this is the read side. missing/invalid values fall
    // back to the ShellSettings defaults, never throw:
    // a hand-edited ini must not take dictation down.
    // bool accepts the options registry's canonical
    // true/false plus the 1/0 ini spelling.
    internal static class LogosSettings
    {
        public const string Section = "logos";

        public static ShellSettings FromIni(
            IReadOnlyDictionary<string, string>? values)
        {
            var settings = new ShellSettings();
            if (values == null) return settings;

            if (TryGet(values, "brain_url", out var brainUrl)
                && brainUrl.Length > 0)
                settings.BrainUrl = brainUrl;

            if (TryGet(values, "max_take_seconds",
                    out var maxTake)
                && int.TryParse(maxTake,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var seconds)
                && seconds > 0)
                settings.MaxTakeSeconds = seconds;

            if (TryGet(values, "overlay_enabled",
                    out var overlay)
                && TryParseBool(overlay, out var enabled))
                settings.OverlayEnabled = enabled;

            if (TryGet(values, "chunked_decode",
                    out var chunked)
                && TryParseBool(chunked, out var chunkedOn))
                settings.ChunkedDecode = chunkedOn;

            if (TryGet(values, "streaming_final_replace",
                    out var replace)
                && TryParseBool(replace, out var replaceOn))
                settings.StreamingFinalReplace = replaceOn;

            if (TryGet(values, "model_dir", out var modelDir))
                settings.ModelDir = modelDir;

            if (TryGet(values, "phoneme_model_dir",
                    out var phonemeDir))
                settings.PhonemeModelDir = phonemeDir;

            if (TryGet(values, "streaming_model_dir",
                    out var streamingDir))
                settings.StreamingModelDir = streamingDir;

            if (TryGet(values, "python", out var python)
                && python.Length > 0)
                settings.Python = python;

            return settings;
        }

        private static bool TryGet(
            IReadOnlyDictionary<string, string> values,
            string key, out string value)
        {
            value = "";
            if (!values.TryGetValue(key, out var raw)
                || raw == null)
                return false;
            value = raw.Trim();
            return true;
        }

        private static bool TryParseBool(string raw,
            out bool value)
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "true":
                case "1":
                case "yes":
                case "on":
                    value = true;
                    return true;
                case "false":
                case "0":
                case "no":
                case "off":
                    value = false;
                    return true;
                default:
                    value = false;
                    return false;
            }
        }
    }
}
