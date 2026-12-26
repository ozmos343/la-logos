using System;
using System.Collections.Generic;

namespace CasuDeck.Contracts
{
    // compile-only subset of the deck's contracts, vendored
    // for building la.logos from this external repo. the host
    // assembly (casu-deck wpf/CasuDeck.Contracts, contract
    // version 15 at vendoring time) is truth: signatures here
    // are copied exactly for the types la.logos touches, and
    // nothing else. IModuleHostContext carries only the
    // members la.logos calls plus ShowInfo/ShowError; the
    // host implements the full interface, and the module's
    // calls resolve against the host type by name+signature
    // at runtime, so the subset is enough to compile.
    //
    // drift risk, named: if the deck changes any signature
    // copied here, this subset silently stops matching and
    // the failure shows up at module load on the deck, not
    // in this repo's ci. deck-side contracts distribution
    // (a published reference assembly / package external
    // modules build against) is the relay item that retires
    // this file; until then, re-copy from the deck source
    // whenever the contract version moves.
    //
    // default interface members below keep the deck's
    // semantics exactly (empty no-op bodies): SetStatusChip
    // and ShowToast are default members in the deck so older
    // hosts stay compatible, and a module compiled against
    // abstract declarations would still dispatch to the
    // host's bodies -- but matching the shape keeps the
    // subset honest about what the host guarantees.

    public static class ContractVersion
    {
        public const int Current = 15;
        public const int MinSupported = 1;

        public static bool IsCompatible(int version,
            out string error)
        {
            if (version >= MinSupported &&
                version <= Current)
            {
                error = "";
                return true;
            }
            error = "contract version " + version +
                " not supported (host accepts " +
                MinSupported + ".." + Current + ")";
            return false;
        }
    }

    // one palette/keybind/cheatsheet command, as data.
    // dispatch routes by Action to the owning module's
    // ExecuteCommand.
    public sealed class ModuleCommandDescriptor
    {
        public string Id { get; set; } = "";      // pet.toggle
        public string Module { get; set; } = "";  // pet
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Action { get; set; } = "";  // pet-toggle
        public string Keywords { get; set; } = "";
    }

    // one settings row a module declares. kind mirrors the
    // options registry vocabulary
    // (bool|int|double|enum|text|secret); the shell owns
    // rendering + ini persistence, the module owns the
    // meaning.
    public sealed class ModuleSettingsRowDescriptor
    {
        public string Section { get; set; } = "";
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public string Group { get; set; } = "";
        public string Kind { get; set; } = "text";
        public string Default { get; set; } = "";
        public string Help { get; set; } = "";
        public double? Min { get; set; }
        public double? Max { get; set; }
        // slider/stepper increment; null derives
        // in the row (int 1, double range/100)
        public double? Step { get; set; }
        public string[] Choices { get; set; } =
            Array.Empty<string>();
    }

    // a module window the shell tracks. the shell owns
    // topmost policy, the passkey-ceremony topmost drop,
    // and fullscreen tracking for every registered window;
    // the module owns the window itself.
    public sealed class ModuleWindowDescriptor
    {
        public string Key { get; set; } = "";   // pet
        public string Title { get; set; } = "";
        public bool DefaultPinned { get; set; }
        public bool HideOnFullscreen { get; set; }
        // click-through overlay (per-pixel alpha / ws_ex
        // transparent): shell never focuses it, ceremony
        // drop still clears its topmost.
        public bool ClickThrough { get; set; }
    }

    // shell-side registration for one module window.
    // dispose unregisters; the host force-unregisters a
    // whole generation at drain.
    public interface IModuleWindowHandle : IDisposable
    {
        string Key { get; }
        bool IsFullscreenHidden { get; }
        void SetPinned(bool pinned);
    }

    // one ini write. value null removes the key.
    public sealed class ModuleIniWrite
    {
        public string Section { get; set; } = "";
        public string Key { get; set; } = "";
        public string? Value { get; set; }
    }

    // what the shell lends a module generation (subset:
    // only the members la.logos calls, plus
    // ShowInfo/ShowError). every member is shell-owned and
    // generation-scoped; calls after drain are refused by
    // the shell implementation (logged, no-op).
    public interface IModuleHostContext
    {
        string ModuleDir { get; }
        string InstallDir { get; }

        void Log(string message);
        void LogError(string message, Exception? error);

        // ini is the shared config/state store; modules
        // read their section through here, never by opening
        // the file themselves.
        IReadOnlyDictionary<string, string>
            GetIniSection(string section);

        // register a wpf Window (as object: contracts has
        // no wpf reference) for shell topmost / ceremony /
        // fullscreen tracking. onFullscreenChanged(true)
        // means a fullscreen app owns the screen and the
        // module should step aside; false = come back.
        IModuleWindowHandle RegisterWindow(object window,
            ModuleWindowDescriptor descriptor,
            Action<bool>? onFullscreenChanged = null);

        // status chip on the app bar. label null hides.
        // click opens options at optionsGroup. default
        // no-op so older hosts/modules stay compatible.
        void SetStatusChip(string id, string? label,
            string tooltip, string optionsGroup) { }

        // generic route-routed toast raise (contract v14):
        // click dispatch is by route string shell-side, so
        // the toast survives generation swaps. kind is the
        // duration/eviction class (core ToastDurations
        // vocabulary: info|error|...). default no-op, same
        // compatibility reason as SetStatusChip.
        void ShowToast(string title, string body,
            string route, string kind) { }

        void ShowInfo(string message);
        void ShowError(string message);
    }

    // the module itself. lifecycle, driven by the host:
    //   construct (parameterless) -> read Id / Version /
    //   ContractVersion / Commands / SettingsRows
    //   -> Initialize(host) -> RestoreSnapshot(old json)
    //   -> Activate() -> [ExecuteCommand /
    //   OnConfigChanged]* -> Drain() -> Dispose()
    // snapshot is a json string the module owns the schema
    // of; an incompatible snapshot must mean fresh start +
    // log, never a crash loop.
    public interface ICasuModule : IDisposable
    {
        string Id { get; }              // la.pet
        string Version { get; }         // module's own
        int ContractVersion { get; }
        IReadOnlyList<ModuleCommandDescriptor> Commands
            { get; }
        IReadOnlyList<ModuleSettingsRowDescriptor>
            SettingsRows { get; }

        void Initialize(IModuleHostContext host);
        string? CaptureSnapshot();
        void RestoreSnapshot(string? snapshotJson);
        void Activate();
        void OnConfigChanged();

        // run one of this module's command actions.
        // returns an info message for the shell to show,
        // or null for silence. throw = error toast with
        // the message; the module stays loaded.
        string? ExecuteCommand(string action);

        // stop accepting work, persist state, close
        // windows/timers/hooks. after Drain returns the
        // host disposes and unloads the generation; any
        // root the module leaves behind makes it a
        // zombie, named in log + diagnostics.
        void Drain();
    }
}
