using System;
using System.Collections.Generic;

namespace CasuDeck.Contracts
{
    // compile-only subset of the deck's contracts, vendored
    // for building la.logos from this external repo. the host
    // assembly (casu-deck wpf/CasuDeck.Contracts, contract
    // version 18 at vendoring time) is truth: signatures here
    // are copied exactly for the types la.logos touches, and
    // nothing else. IModuleHostContext carries only the
    // members la.logos calls plus ShowInfo/ShowError; the
    // host implements the full interface, and the module's
    // calls resolve against the host type by name+signature
    // at runtime, so the subset is enough to compile.
    //
    // drift risk, named and gated: contracts ruling (deck
    // docs/module-feed.md, external modules) is external
    // repo + this vendored compile-only subset + a drift
    // gate in this repo's ci (deploy/check-contracts-drift.ps1
    // fetches the deck contracts source and fails if the
    // contract version moved or any member vendored here
    // changed signature). re-copy from deck source whenever
    // the gate fires.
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
        public const int Current = 18;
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

    // one sidecar/daemon process a module declares as a
    // dependency (contract v16). declaration is data, in
    // two carriers that must agree: this descriptor from
    // the constructed module, and module.json
    // "dependencies". the host owns the lifecycle: start
    // before Activate, restart on crash while the
    // generation is active (backoff + cap), kill at
    // drain/unload (stdin EOF, then kill tree after
    // StopTimeoutMs). executable is a plain file name
    // beside the module assembly; sha256 is required and
    // verified before every (re)start. args verbatim, no
    // shell; {ini:section.key[=default]} placeholders
    // resolve from the deck ini at every (re)start.
    public sealed class ModuleDependencyDescriptor
    {
        public string Id { get; set; } = "";
        public string Executable { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string[] Args { get; set; } =
            Array.Empty<string>();
        public string HealthUrl { get; set; } = "";
        public bool Required { get; set; } = true;
        // always | on-failure | never
        public string Restart { get; set; } =
            "on-failure";
        public int MaxRestarts { get; set; } = 5;
        public int RestartWindowSeconds { get; set; }
            = 60;
        public int BackoffMs { get; set; } = 500;
        public int StopTimeoutMs { get; set; } = 3000;
    }

    // host-reported state of one declared dependency.
    // state: starting | running | restarting | failed |
    // stopped. text, never colour alone.
    public sealed class ModuleDependencyState
    {
        public string Id { get; set; } = "";
        public string State { get; set; } = "stopped";
        public int Pid { get; set; }
        public int Restarts { get; set; }
        public int? LastExitCode { get; set; }
        public string LastError { get; set; } = "";

        public string Describe() =>
            Id + " " + State +
            (Pid > 0 ? " pid " + Pid : "") +
            (Restarts > 0
                ? " restarts " + Restarts : "") +
            (LastExitCode.HasValue
                ? " last-exit " + LastExitCode.Value
                : "") +
            (LastError == "" ? "" : " -- " + LastError);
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

        // declared-dependency state for this generation
        // (contract v16): read whether the sidecar is
        // running / restarting / failed instead of probing
        // or spawning it. unknown id = stopped state
        // naming the miss, never a throw.
        ModuleDependencyState GetDependencyState(
            string dependencyId) =>
            new ModuleDependencyState
            {
                Id = dependencyId,
                State = "stopped",
                LastError = "host does not supervise " +
                    "dependencies (pre-v16 shell)",
            };

        IReadOnlyList<ModuleDependencyState>
            GetDependencyStates() =>
            Array.Empty<ModuleDependencyState>();

        // keybind capture suspend (contract v16): true
        // while palette keybind capture is listening.
        bool KeybindCaptureSuspended => false;

        // conditional esc for hold binds (contract v16):
        // arm esc swallow for a bind slug while a take is
        // live; esc dispatches action+"-esc" and never
        // reaches the foreground app. disarm on session
        // end. capture suspend disarms all.
        void SetHoldEscArmed(string slug, bool armed) { }

        // conditional enter for hold binds (contract
        // v18): arm bare-enter swallow for a bind slug
        // exactly while a take is live; enter dispatches
        // action+"-enter", never reaches the foreground
        // app; consumer ends, inserts, synthesizes its
        // own enter (end + send). modified enter passes.
        void SetHoldEnterArmed(string slug, bool armed) { }

        void Log(string message);
        void LogError(string message, Exception? error);

        // ini is the shared config/state store; modules
        // read their section through here, never by opening
        // the file themselves.
        IReadOnlyDictionary<string, string>
            GetIniSection(string section);

        string? GetIniValue(string section, string key);

        System.Threading.Tasks.Task SetIniValuesAsync(
            IReadOnlyList<ModuleIniWrite> writes);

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

        // declared sidecar dependencies (contract v16):
        // must mirror module.json "dependencies" exactly
        // or the host refuses the generation by name
        // before cutover.
        IReadOnlyList<ModuleDependencyDescriptor>
            Dependencies =>
            Array.Empty<ModuleDependencyDescriptor>();

        // keybind capture suspend broadcast (contract
        // v16): true while palette keybind capture is
        // listening. hold binds get synthetic releases
        // from la.keys before suspend; a module with its
        // own hook stands down here.
        void OnKeybindCaptureSuspendChanged(
            bool suspended) { }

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
