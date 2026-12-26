using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CasuDeck.Contracts;
using Logos.Core;

namespace CasuDeck.LaLogos
{
    // la.logos: caps-gesture dictation as a casu-deck
    // module (contract v16). caps edges arrive as la.keys
    // hold-bind dispatches (hold-capslock on the
    // logos.hold command slug): press = logos-hold,
    // release = logos-hold-release, conditional esc =
    // logos-hold-esc while armed. gesture timing
    // (hold/tap/double-tap) stays module-side in
    // Logos.Core; la.keys owns the hook, swallows the key,
    // and sends synthetic releases before capture
    // suspend / rebind / drain, so no take sticks held.
    // there is no module-owned keyboard hook anymore.
    //
    // the brain is a declared dependency: Dependencies
    // below mirrors module.json "dependencies" exactly
    // (ci injects the brain sha256 into both from one
    // computed hash), and the host owns its lifecycle --
    // start before Activate, restart on crash with
    // backoff + cap, kill at drain. this module never
    // spawns, attaches to, or kills the brain; it reads
    // dependency state from the host and brain readiness
    // from /status. model_dir/python reach the brain as
    // {ini:logos.*} arg placeholders resolved per restart.
    //
    // orchestration is ui-thread affine: command
    // dispatches and timers run on the dispatcher captured
    // at Activate, and brain awaits resume there, which
    // clipboard insertion requires.
    public sealed class LogosModule : ICasuModule
    {
        public string Id => "la.logos";
        public string Version =>
            typeof(LogosModule).Assembly
                .GetCustomAttribute<
                    AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? "0.1.0";
        // matches contract_version in the published
        // module.json; bump both together.
        public int ContractVersion => 16;

        // one hold command per pipeline (keybind selects
        // pipeline) plus toggle/cancel/status. built from
        // the Pipelines dispatch table: a new pipeline is
        // a table row in Logos.Core, not a case here.
        public IReadOnlyList<ModuleCommandDescriptor>
            Commands { get; } = BuildCommands();

        private static ModuleCommandDescriptor[]
            BuildCommands()
        {
            var list =
                new List<ModuleCommandDescriptor>();
            foreach (var pipeline in Pipelines.All)
            {
                list.Add(new ModuleCommandDescriptor
                {
                    Id = pipeline.CommandId,
                    Module = "logos",
                    Title = pipeline.Title,
                    Description = pipeline.Description,
                    Action = pipeline.PressAction,
                    Keywords = pipeline.Keywords,
                });
            }
            list.Add(new ModuleCommandDescriptor
            {
                Id = HoldEdges.ToggleId,
                Module = "logos",
                Title = "toggle dictation",
                Description =
                    "start or stop a dictation take",
                Action = "logos-toggle",
                Keywords =
                    "dictation dictate toggle record mic",
            });
            list.Add(new ModuleCommandDescriptor
            {
                Id = HoldEdges.CancelId,
                Module = "logos",
                Title = "cancel dictation",
                Description =
                    "discard the running dictation take",
                Action = "logos-cancel",
                Keywords =
                    "dictation dictate cancel discard stop",
            });
            list.Add(new ModuleCommandDescriptor
            {
                Id = HoldEdges.StatusId,
                Module = "logos",
                Title = "dictation status",
                Description =
                    "brain dependency, mic and take state",
                Action = "logos-status",
                Keywords =
                    "dictation dictate status brain health",
            });
            return list.ToArray();
        }

        public IReadOnlyList<ModuleSettingsRowDescriptor>
            SettingsRows { get; } = new[]
        {
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "brain_url",
                Label = "brain url",
                Group = "logos",
                Kind = "text",
                Default = "http://127.0.0.1:47841",
                Help = "loopback address of the " +
                    "logos-brain sidecar",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "max_take_seconds",
                Label = "max take seconds",
                Group = "logos",
                Kind = "int",
                Default = "300",
                Help = "a take stops and transcribes " +
                    "at this length",
                Min = 10,
                Max = 3600,
                Step = 10,
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "overlay_enabled",
                Label = "recording overlay",
                Group = "logos",
                Kind = "bool",
                Default = "true",
                Help = "show the rec overlay while " +
                    "dictating",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "chunked_decode",
                Label = "chunked decode",
                Group = "logos",
                Kind = "bool",
                Default = "false",
                Help = "long takes decode in silence-" +
                    "split segments that insert as they " +
                    "land, instead of one block",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "model_dir",
                Label = "model directory",
                Group = "logos",
                Kind = "text",
                Default = "",
                Help = "parakeet model directory for " +
                    "the brain dependency; empty means " +
                    "asr unavailable; applies live " +
                    "via brain control message",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "phoneme_model_dir",
                Label = "phoneme model directory",
                Group = "logos",
                Kind = "text",
                Default = "",
                Help = "zipa phoneme model directory " +
                    "(model.int8.onnx + tokens.txt) for " +
                    "the phoneme/ipa-words pipelines; " +
                    "empty means those pipelines are " +
                    "unavailable; applies live via " +
                    "brain control message",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "streaming_model_dir",
                Label = "streaming model directory",
                Group = "logos",
                Kind = "text",
                Default = "",
                Help = "streaming zipformer model " +
                    "directory (encoder/decoder/joiner " +
                    "chunk-16-left-128 int8 + tokens.txt) " +
                    "for the streaming pipeline; empty " +
                    "means unavailable; applies live " +
                    "via brain control message",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "streaming_final_replace",
                Label = "streaming final replace",
                Group = "logos",
                Kind = "bool",
                Default = "false",
                Help = "after a streaming take, swap " +
                    "the streamed text for parakeet's " +
                    "full-take decode",
            },
            new ModuleSettingsRowDescriptor
            {
                Section = LogosSettings.Section,
                Key = "python",
                Label = "python",
                Group = "logos",
                Kind = "text",
                Default = "python",
                Help = "python for the brain's asr " +
                    "worker; applies live via brain " +
                    "control message on next model load",
            },
        };

        // declared brain dependency (contract v16). must
        // mirror module.json "dependencies" exactly; the
        // sha256 is a build output injected at compile
        // time (BrainDependencySha256, generated) from the
        // same hash ci writes into the manifest.
        public IReadOnlyList<ModuleDependencyDescriptor>
            Dependencies { get; } = new[]
        {
            new ModuleDependencyDescriptor
            {
                Id = BrainDependency.Id,
                Executable = BrainDependency.Executable,
                Sha256 = BrainDependencySha256.Value,
                Args = BrainDependency.Args,
                HealthUrl = BrainDependency.HealthUrl,
                Required = BrainDependency.Required,
                Restart = BrainDependency.Restart,
                MaxRestarts = BrainDependency.MaxRestarts,
                RestartWindowSeconds =
                    BrainDependency.RestartWindowSeconds,
                BackoffMs = BrainDependency.BackoffMs,
                StopTimeoutMs =
                    BrainDependency.StopTimeoutMs,
            },
        };

        private IModuleHostContext? _host;
        private ShellSettings _settings = new ShellSettings();
        private BrainClient _brain =
            new BrainClient("http://127.0.0.1:47841");
        private GestureMachine _gestures = new GestureMachine();
        private HoldEdges? _edges;
        private bool _gestureRebuildPending;
        private bool _escArmed;
        private bool _captureSuspended;

        private readonly PreRollBuffer _preRoll =
            new PreRollBuffer();
        private readonly TakeBuffer _take = new TakeBuffer();
        private MicCapture? _mic;
        private bool _micOk;
        private OverlayWindow? _overlay;
        private IModuleWindowHandle? _overlayHandle;
        private Dispatcher? _dispatcher;

        private bool _capturingTake;
        private Task<BrainClient.StartResult>? _startTask;
        private string _takePipeline =
            Pipelines.DefaultId;
        private string _previewHeld = "";
        private int _feedCursor;
        private int _streamInsertedChars;
        private bool _streamInsertedAny;
        private bool _feeding;
        private int _previewTicks;
        private double _peak;
        private DateTime _takeStartedUtc;

        private DispatcherTimer? _tickTimer;
        private DispatcherTimer? _previewTimer;
        private DispatcherTimer? _toggleTimer;

        private bool _checkingBrain;
        private string _brainStatus =
            "brain: not checked yet";
        private bool _brainKnownDown;
        private bool _brainAsrNotReady;
        private string? _chipLabel;

        private bool _active;
        private bool _drained;

        public void Initialize(IModuleHostContext host)
        {
            _host = host;
            _settings = LogosSettings.FromIni(
                host.GetIniSection(LogosSettings.Section));
            _brain = new BrainClient(_settings.BrainUrl);
            _gestures = new GestureMachine(
                _settings.MaxTakeSeconds * 1000L);
            _edges = new HoldEdges(_gestures);
            // seed at Initialize as well as Activate:
            // dependency args resolve ini at spawn and
            // spawn precedes Activate, so the earlier the
            // seed lands the sooner a restart picks it up.
            // brain-side fallback covers the first spawn.
            SeedDefaultBindAndSettings();
            host.Log("la.logos initialized (brain " +
                _settings.BrainUrl + ", max take " +
                _settings.MaxTakeSeconds + "s, overlay " +
                (_settings.OverlayEnabled ? "on" : "off") +
                ")");
        }

        // no snapshot: armed/recording state never restores
        // across a generation swap; a take in flight at
        // drain is cancelled, not handed off.
        public string? CaptureSnapshot() => null;
        public void RestoreSnapshot(string? snapshotJson) { }

        public void Activate()
        {
            if (_host == null || _active || _drained) return;
            _active = true;
            _dispatcher = Application.Current?.Dispatcher
                ?? Dispatcher.CurrentDispatcher;

            _overlay = new OverlayWindow();
            // pinned ask: the rec indicator has to stay
            // visible over the app being dictated into;
            // click-through, and not hidden on fullscreen
            // for the same reason. ceremony topmost drop
            // still applies host-side.
            _overlayHandle = _host.RegisterWindow(_overlay,
                new ModuleWindowDescriptor
                {
                    Key = "logos-overlay",
                    Title = "la.logos dictation",
                    DefaultPinned = true,
                    HideOnFullscreen = false,
                    ClickThrough = true,
                });

            // mic start off the ui thread (oz dec 26
            // 2026 crash loop): waveInOpen/start can
            // block or fault natively; on the shell ui
            // thread that wedges module load for every
            // module after la.logos -- no hotkeys, no
            // appbar updates, watchdog relaunch into
            // the same wedge. Activate returns, the
            // mic joins when it joins.
            _mic = new MicCapture();
            _mic.Samples += OnSamples;
            var mic = _mic;
            _ = Task.Run(() =>
            {
                var ok = mic.Start(out var micError);
                Post(() =>
                {
                    if (_drained || _mic != mic)
                    {
                        mic.Dispose();
                        return;
                    }
                    _micOk = ok;
                    _host?.Log("la.logos mic " +
                        (ok ? "up" : "down: " + micError));
                    if (!ok)
                        Toast(
                            "la.logos: microphone " +
                            "unavailable",
                            micError +
                            " — dictation cannot " +
                            "capture.",
                            error: true);
                });
            });

            _host.Log("la.logos activate: mic queued");
            SeedDefaultBindAndSettings();
            _host.Log("la.logos activate: seeded");
            _captureSuspended =
                _host.KeybindCaptureSuspended;

            _tickTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(50),
                DispatcherPriority.Normal,
                OnTick, _dispatcher);
            _tickTimer.Start();

            // 500ms: streaming feed cadence. offline
            // preview throttles itself to every 4th tick
            // (2s, measured cadence) in PreviewAsync.
            _previewTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(500),
                DispatcherPriority.Normal,
                (s, e) => { _ = PreviewAsync(); },
                _dispatcher);
            _previewTimer.Start();

            _host.Log("la.logos activate: timers up");
            _ = Task.Run(CheckBrainAsync);
            // brain may have spawned before ini model
            // dirs were set: sync them live (control
            // load), no restart (oz 2026-12-26).
            _ = SyncModelControlAsync(all: true);
            _host.Log("la.logos active (mic starting" +
                ", brain dependency " +
                _host.GetDependencyState(
                    BrainDependency.Id).Describe() + ")");
        }

        public void OnConfigChanged()
        {
            if (_host == null || _drained) return;
            var next = LogosSettings.FromIni(
                _host.GetIniSection(LogosSettings.Section));
            var brainUrlChanged =
                next.BrainUrl != _settings.BrainUrl;
            var maxTakeChanged =
                next.MaxTakeSeconds !=
                _settings.MaxTakeSeconds;
            var prev = _settings;
            _settings = next;

            if (brainUrlChanged)
            {
                _brain = new BrainClient(_settings.BrainUrl);
                _brainStatus = "brain: not checked yet";
                _brainKnownDown = false;
                _brainAsrNotReady = false;
            }
            if (maxTakeChanged)
            {
                // never swap the machine mid-take; the new
                // cap applies from the next take.
                if (_gestures.Recording)
                    _gestureRebuildPending = true;
                else
                    RebuildGestures();
            }
            if (!_settings.OverlayEnabled)
                _overlay?.Hide();
            // model dirs/python apply live: control
            // load/unload messages to the running brain,
            // never a restart for a settings edit (oz
            // 2026-12-26). ini arg placeholders still seed
            // the next spawn.
            _host.Log("la.logos config re-read (brain " +
                _settings.BrainUrl + ", max take " +
                _settings.MaxTakeSeconds + "s, overlay " +
                (_settings.OverlayEnabled ? "on" : "off") +
                "; model dirs sync live via control)");
            _ = SyncModelControlAsync(prev: prev);
            if (brainUrlChanged && _active)
                _ = CheckBrainAsync();
        }

        public string? ExecuteCommand(string action)
        {
            if (_host == null || !_active || _drained)
                throw new InvalidOperationException(
                    "la.logos generation not active");
            // per-pipeline toggle actions select their
            // pipeline, then drive the same gesture machine.
            if (Pipelines.TryResolveAction(
                    action, out var togglePipeline,
                    out var toggleEdge)
                && toggleEdge == "toggle")
            {
                _edges?.SelectPipeline(
                    togglePipeline.PipelineId);
                return Toggle();
            }
            var edge = _edges?.Dispatch(action, NowMs());
            if (edge.HasValue)
            {
                Apply(edge.Value);
                return null;
            }
            switch (action)
            {
                case "logos-toggle":
                    return Toggle();
                case "logos-cancel":
                    if (!_gestures.Recording)
                        return "no take running";
                    Apply(_gestures.EscDown(NowMs()));
                    return "take cancelled";
                case "logos-status":
                    _ = CheckBrainAsync();
                    return StatusText();
                default:
                    throw new InvalidOperationException(
                        "unknown la.logos action " + action);
            }
        }

        private string StatusText()
        {
            return _brainStatus + "\n" +
                "pipeline: " + _takePipeline + "\n" +
                "gesture: " + _gestures.State +
                (_capturingTake ? ", capturing" : "") +
                "\nmic: " + (_micOk ? "up" : "down") +
                ", esc armed: " + (_escArmed ? "yes" : "no") +
                ", enter armed: " +
                ((_edges?.EnterArmed ?? false) ? "yes" : "no") +
                ", capture suspended: " +
                (_captureSuspended ? "yes" : "no") +
                "\nbrain dependency: " +
                (_host?.GetDependencyState(
                    BrainDependency.Id).Describe()
                    ?? "unknown");
        }

        // toggle is a synthesized caps tap through the same
        // gesture machine -- one state machine, no parallel
        // command-side take state to desync from the edges.
        // consequences, by state: idle starts a toggle take
        // (overlay after the double-tap window, same as a
        // physical tap); toggle-recording stops and
        // transcribes; a physical hold in progress ends the
        // same way a caps release would. the one guard:
        // inside the double-tap window a synthesized press
        // would read as a physical double-tap (cancel +
        // flip caps), so the tap is deferred until the
        // window lapses and the machine is in
        // toggle-recording, where the press stops the take.
        private string Toggle()
        {
            switch (_gestures.State)
            {
                case GestureState.TapPending:
                    ScheduleToggleTap();
                    return "stopping take";
                case GestureState.SwallowRelease:
                    return "caps still down; " +
                        "toggle ignored";
                default:
                    SynthesizeTap();
                    return _gestures.Recording
                        ? "dictation on (toggle; " +
                          "toggle again to stop)"
                        : "dictation stopping";
            }
        }

        private void SynthesizeTap()
        {
            var now = NowMs();
            // synthesized tap is not a physical caps press:
            // caps flip only for the caps-gesture pipeline.
            Apply(_gestures.CapsDown(now,
                _edges != null
                && Pipelines.Get(_edges.CurrentPipeline)
                    .CapsGesture));
            Apply(_gestures.CapsUp(now));
        }

        private void ScheduleToggleTap()
        {
            _toggleTimer?.Stop();
            _toggleTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(
                    GestureMachine.DoubleTapWindowMs + 100),
                DispatcherPriority.Normal,
                (s, e) =>
                {
                    _toggleTimer?.Stop();
                    if (!_drained) SynthesizeTap();
                },
                _dispatcher
                    ?? Dispatcher.CurrentDispatcher);
            _toggleTimer.Start();
        }

        public void Drain()
        {
            if (_drained) return;
            _drained = true;
            // disarm conditional esc first: no esc swallow
            // may outlive the generation. the host stops
            // the brain dependency at drain; nothing here
            // kills it.
            SetEscArmed(false);
            _tickTimer?.Stop();
            _previewTimer?.Stop();
            _toggleTimer?.Stop();
            if (_capturingTake)
            {
                _capturingTake = false;
                _ = _brain.CancelAsync(_takePipeline);
            }
            if (_mic != null)
            {
                _mic.Samples -= OnSamples;
                _mic.Dispose();
                _mic = null;
            }
            _overlay?.Hide();
            _overlay?.Close();
            _overlay = null;
            _overlayHandle?.Dispose();
            _overlayHandle = null;
            SetChip(null, "");
            _active = false;
            _host?.Log("la.logos drained");
        }

        public void Dispose() => Drain();

        private void RebuildGestures()
        {
            _gestures = new GestureMachine(
                _settings.MaxTakeSeconds * 1000L);
            _edges = new HoldEdges(_gestures);
            _gestureRebuildPending = false;
        }

        // capture suspend broadcast (contract v16):
        // la.keys unregisters chords + hold hook with
        // synthetic releases first, so a held take ends
        // through the normal release edge before this
        // arrives. record the state for status; esc is
        // disarmed host-side by the suspend itself.
        public void OnKeybindCaptureSuspendChanged(
            bool suspended)
        {
            _captureSuspended = suspended;
            if (suspended) _escArmed = false;
            _host?.Log("la.logos: keybind capture " +
                (suspended ? "suspended" : "resumed"));
            if (!suspended) SyncEscArmed();
        }

        private void SyncEscArmed() =>
            SetEscArmed(_edges != null && _edges.EscArmed);

        private void SetEscArmed(bool armed)
        {
            if (_host == null || armed == _escArmed) return;
            _escArmed = armed;
            // arm esc on the running pipeline's hold slug;
            // disarm everywhere so no swallow outlives it.
            foreach (var pipeline in Pipelines.All)
            {
                var mine = armed && pipeline.PipelineId
                    == _takePipeline;
                _host.SetHoldEscArmed(
                    pipeline.CommandId, mine);
                // contract v18 enter seam: bare enter
                // armed exactly while recording (end +
                // send), same slug scoping as esc.
                _host.SetHoldEnterArmed(
                    pipeline.CommandId, mine);
            }
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (_drained) return;
            Apply(_gestures.Tick(NowMs()));
            if (_gestureRebuildPending
                && !_gestures.Recording)
                RebuildGestures();
            if (_capturingTake
                && _overlay != null
                && _overlay.IsVisible)
                _overlay.SetLevel(_peak,
                    (DateTime.UtcNow - _takeStartedUtc)
                        .TotalSeconds);
            _peak *= 0.7;

        }

        // model control sync: settings model dirs ->
        // brain control load (dir set) / unload (dir
        // cleared), per pipeline model. phoneme +
        // ipa-words share zipa: one message on phoneme
        // covers both. failures toast plainly; the
        // pipeline stays unavailable with brain reason.
        private async Task SyncModelControlAsync(
            ShellSettings? prev = null, bool all = false)
        {
            var rows = new[]
            {
                ("dictation", _settings.ModelDir,
                    prev?.ModelDir),
                ("phoneme", _settings.PhonemeModelDir,
                    prev?.PhonemeModelDir),
                ("streaming",
                    _settings.StreamingModelDir,
                    prev?.StreamingModelDir),
            };
            foreach (var (pipeline, dir, old) in rows)
            {
                if (!all && dir == old
                    && _settings.Python == prev?.Python)
                    continue;
                if (all && string.IsNullOrWhiteSpace(dir))
                    continue;
                var result = string.IsNullOrWhiteSpace(dir)
                    ? await _brain.ControlAsync(
                        "unload", pipeline)
                    : await _brain.ControlAsync(
                        "load", pipeline, dir,
                        _settings.Python);
                if (_drained) return;
                if (!result.Ok)
                    Post(() => Toast(
                        "la.logos: " + pipeline +
                        " model not loaded",
                        result.Error, error: true));
                else
                    _host?.Log("la.logos control " +
                        (string.IsNullOrWhiteSpace(dir)
                            ? "unload " : "load ") +
                        pipeline + " ok");
            }
        }

        // brain readiness is read, never managed: the host
        // supervises the declared dependency (process
        // state via GetDependencyState), /status says
        // whether asr is ready. loud when either is down.
        private async Task CheckBrainAsync()
        {
            if (_checkingBrain || _drained) return;
            _checkingBrain = true;
            try
            {
                var status = await _brain.GetStatusAsync();
                var dep = _host?.GetDependencyState(
                    BrainDependency.Id);
                _brainKnownDown = !status.Reachable;
                _brainAsrNotReady =
                    status.Reachable && !status.AsrReady;
                _brainStatus = status.Reachable
                    ? "brain: up at " + _settings.BrainUrl
                        + (status.AsrReady
                            ? ", asr ready"
                            : ", asr NOT ready (" +
                              status.Detail +
                              ") \u2014 set [logos] " +
                              "model_dir/python in deck " +
                              "options; takes fail loudly, " +
                              "audio kept")
                    : "brain: DOWN at " + _settings.BrainUrl
                        + " (" + status.Detail +
                        "; dependency " +
                        (dep?.Describe() ?? "unknown") +
                        "). the host restarts it; if it " +
                        "stays down, check the deck log.";
                _host?.Log("la.logos " + _brainStatus);
                if (!status.Reachable || !status.AsrReady)
                    Toast("la.logos", _brainStatus,
                        error: true);
                UpdateChip();
            }
            finally
            {
                _checkingBrain = false;
            }
        }

        // first-activate seeding, write-only-when-absent:
        // the default hold bind ([keys] logos.hold=
        // hold-capslock) so caps works without a palette
        // capture first, and [logos] model_dir/python
        // migrated from the retired standalone shell's
        // settings.json when the ini has none. existing
        // ini values always win; a seeded bind the user
        // later unbinds (empty value) is present-but-empty
        // and is not re-seeded.
        private void SeedDefaultBindAndSettings()
        {
            if (_host == null) return;
            var writes =
                new List<ModuleIniWrite>();
            if (_host.GetIniValue("keys", HoldEdges.Slug)
                    == null)
                writes.Add(new ModuleIniWrite
                {
                    Section = "keys",
                    Key = HoldEdges.Slug,
                    // migrate a bind seeded/rebound under
                    // the pre-rename dictation.hold slug;
                    // absent that, the default hold bind.
                    Value = _host.GetIniValue(
                        "keys", HoldEdges.LegacySlug)
                        ?? HoldEdges.DefaultBindSpec,
                });
            var legacy = ReadLegacyShellSettings();
            if (legacy != null)
            {
                if (string.IsNullOrWhiteSpace(
                        _settings.ModelDir)
                    && !string.IsNullOrWhiteSpace(
                        legacy.ModelDir))
                    writes.Add(new ModuleIniWrite
                    {
                        Section = LogosSettings.Section,
                        Key = "model_dir",
                        Value = legacy.ModelDir,
                    });
                if ((_settings.Python == "python"
                        || string.IsNullOrWhiteSpace(
                            _settings.Python))
                    && !string.IsNullOrWhiteSpace(
                        legacy.Python)
                    && legacy.Python != "python")
                    writes.Add(new ModuleIniWrite
                    {
                        Section = LogosSettings.Section,
                        Key = "python",
                        Value = legacy.Python,
                    });
            }
            if (writes.Count == 0) return;
            _host.Log("la.logos: seeding ini (" +
                string.Join(", ", writes.ConvertAll(
                    w => "[" + w.Section + "] " + w.Key +
                        "=" + w.Value)) + ")");
            _ = _host.SetIniValuesAsync(writes);
        }

        private static ShellSettings?
            ReadLegacyShellSettings()
        {
            try
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder
                            .ApplicationData),
                    "la-logos", "settings.json");
                if (!File.Exists(path)) return null;
                return ShellSettings.FromJson(
                    File.ReadAllText(path));
            }
            catch
            {
                return null;
            }
        }

        private void Toast(string title, string body,
            bool error)
        {
            _host?.Log("la.logos: " + title + " — " + body);
            // route/kind are the host toast vocabulary
            // (info|error); click dispatch is shell-side.
            _host?.ShowToast(title, body,
                error ? "error" : "info",
                error ? "error" : "info");
        }

        private void UpdateChip()
        {
            if (_capturingTake)
                SetChip("● rec",
                    "la.logos recording — click for " +
                    "dictation settings");
            else if (_brainKnownDown)
                SetChip("logos: brain down",
                    _brainStatus);
            else if (_brainAsrNotReady)
                SetChip("logos: asr not ready",
                    _brainStatus);
            else
                SetChip(null, "");
        }

        private void SetChip(string? label, string tooltip)
        {
            if (_host == null || label == _chipLabel) return;
            _chipLabel = label;
            _host.SetStatusChip("logos", label, tooltip,
                "logos");
        }

        private static long NowMs() =>
            Environment.TickCount64;

        private void Post(Action action)
        {
            // marshal onto the ui dispatcher.
            if (_dispatcher != null)
                _dispatcher.BeginInvoke(action);
            else
                action();
        }

        private void OnSamples(short[] samples)
        {
            _preRoll.Append(samples);
            if (_capturingTake) _take.Append(samples);
            var peak = TakeBuffer.Peak(samples);
            if (peak > _peak) _peak = peak;
        }

        private void Apply(GestureAction action)
        {
            if (action == GestureAction.None || _drained)
                return;
            if (action.HasFlag(GestureAction.StartTake))
                StartTake();
            if (action.HasFlag(GestureAction.ShowOverlay)
                && _settings.OverlayEnabled
                && _overlay != null)
            {
                _overlay.SetStatus("● rec");
                _previewHeld = "";
                _overlay.SetPreview("");
                _overlay.ShowOverlay();
            }
            if (action.HasFlag(GestureAction.HideOverlay))
                _overlay?.Hide();
            if (action.HasFlag(GestureAction.ToggleCaps))
                Native.ToggleCaps();
            if (action.HasFlag(GestureAction.CancelTake))
            {
                _capturingTake = false;
                _ = _brain.CancelAsync(_takePipeline);
            }
            if (action.HasFlag(GestureAction.StopTake))
                _ = StopTakeAsync(
                    action.HasFlag(GestureAction.SendEnter));
            SyncEscArmed();
            UpdateChip();
        }

        private void StartTake()
        {
            _takePipeline = _edges?.CurrentPipeline
                ?? Pipelines.DefaultId;
            _take.Begin(_preRoll.Snapshot());
            _feedCursor = 0;
            _streamInsertedChars = 0;
            _streamInsertedAny = false;
            _capturingTake = true;
            _takeStartedUtc = DateTime.UtcNow;
            var target = Native.ForegroundApp();
            var brain = _brain;
            var pipeline = _takePipeline;
            var startTask = Task.Run(async () =>
            {
                var start = await brain.StartAsync(
                    "hold", target, pipeline);
                if (!start.Ok && !_drained)
                {
                    Post(() =>
                    {
                        // failed start resets gesture/
                        // session state (oz 2026-12-26:
                        // streaming failure wedged toggle
                        // state, caps press then stopped
                        // the dead take instead of
                        // starting dictation). only if
                        // this take is still the live one.
                        if (_capturingTake
                            && _takePipeline == pipeline)
                        {
                            _capturingTake = false;
                            Apply(_edges?.AbortTake()
                                ?? GestureAction.None);
                            _overlay?.Hide();
                            SyncEscArmed();
                            UpdateChip();
                        }
                        Toast(
                            "la.logos: " + pipeline +
                            " did not start",
                            start.Error +
                            " — check the pipeline's " +
                            "model directory setting; " +
                            "setting it loads the model " +
                            "live, no brain restart.",
                            error: true);
                    });
                }
                return start;
            });
            _startTask = startTask;
        }

        private async Task PreviewAsync()
        {
            if (!_capturingTake || _drained
                || _take.TooShort)
                return;
            if (_startTask != null
                && !(await _startTask).Ok)
                return;
            if (_takePipeline == "streaming")
            {
                await FeedStreamingAsync();
                return;
            }
            // offline preview: 2s cadence (every 4th
            // 500ms tick), overlay must be visible.
            if (++_previewTicks % 4 != 0
                || _overlay == null
                || !_overlay.IsVisible)
                return;
            var text = await _brain.PreviewAsync(
                _take.WindowWav(12), _takePipeline);
            if (text != null && _capturingTake
                && !_drained)
            {
                // silence slides words out of the
                // window; hold last non-empty preview
                // until decode brings new content.
                _previewHeld = PreviewText.Resolve(
                    _previewHeld, text);
                _overlay.SetPreview(_previewHeld);
            }
        }

        // streaming live edge: feed new audio since the
        // last cursor, insert endpoint-closed segments as
        // they land, overlay shows joined text + partial.
        private async Task FeedStreamingAsync()
        {
            if (_feeding) return;
            _feeding = true;
            try
            {
                var wav = _take.DeltaWav(
                    _feedCursor, out var cursor);
                if (cursor == _feedCursor) return;
                _feedCursor = cursor;
                var feed = await _brain.FeedAsync(
                    wav, _takePipeline);
                if (!feed.Ok || _drained) return;
                foreach (var segment in feed.Segments)
                {
                    if (segment.Length == 0) continue;
                    var ins = await Inserter.InsertAsync(
                        segment);
                    if (ins.Ok)
                    {
                        _streamInsertedAny = true;
                        _streamInsertedChars +=
                            segment.Length;
                    }
                }
                if (_overlay != null
                    && _settings.OverlayEnabled
                    && _capturingTake)
                {
                    _previewHeld = PreviewText.Resolve(
                        _previewHeld, feed.Text);
                    _overlay.SetPreview(_previewHeld);
                }
            }
            finally
            {
                _feeding = false;
            }
        }

        private void ScheduleOverlayHide()
        {
            var timer = new DispatcherTimer(
                TimeSpan.FromSeconds(4),
                DispatcherPriority.Normal,
                (s, e) =>
                {
                    ((DispatcherTimer)s).Stop();
                    if (!_capturingTake) _overlay?.Hide();
                },
                _dispatcher
                    ?? Dispatcher.CurrentDispatcher);
            timer.Start();
        }

        private async Task StopTakeAsync(bool sendEnter)
        {
            _capturingTake = false;
            // never post stop after a failed start: brain
            // 409 "send X.start first" masks the real
            // start reason already toasted (oz f9 phoneme
            // 2026-12-26).
            if (_startTask != null
                && !(await _startTask).Ok)
            {
                _overlay?.Hide();
                UpdateChip();
                return;
            }
            if (_take.TooShort)
            {
                // capture delivered (almost) nothing: empty pre-roll
                // plus a short hold, e.g. mic just started. never post
                // it — parakeet dies on zero frames. cancel brain-side
                // state and say it plainly.
                var elapsed = DateTime.UtcNow - _takeStartedUtc;
                _host?.Log("la.logos: empty take discarded, " +
                    _take.Count + " samples captured, " +
                    elapsed.TotalSeconds.ToString("0.0") +
                    "s held");
                _overlay?.Hide();
                UpdateChip();
                _ = _brain.CancelAsync(_takePipeline);
                // a multi-second hold capturing nothing is a
                // dead mic, not a short take: name it, never
                // blame the hold (oz 2026-12-26).
                if (elapsed.TotalSeconds >= 1.0)
                    Toast(
                        "la.logos: microphone captured nothing",
                        "held " +
                        elapsed.TotalSeconds.ToString("0") +
                        "s, 0 samples — mic capture is not " +
                        "delivering.",
                        error: true);
                else
                    Toast(
                        "la.logos: nothing captured",
                        "that take was too short to transcribe — " +
                        "hold caps a beat longer.",
                        error: true);
                return;
            }
            var wav = _take.ToWav();
            if (_settings.OverlayEnabled
                && _overlay != null)
            {
                _overlay.SetStatus("◐ transcribing");
                _overlay.ShowOverlay();
            }
            var pipeline = Pipelines.Get(_takePipeline);
            if (_takePipeline == "streaming")
            {
                // feed the tail delta first so no audio
                // between last feed and release is lost,
                // then stop flushes the final segment.
                await FeedStreamingAsync();
                var sresult = await _brain.StopAsync(wav,
                    _takePipeline,
                    _settings.StreamingFinalReplace);
                _overlay?.Hide();
                UpdateChip();
                if (_drained) return;
                if (!sresult.Ok)
                {
                    Toast(
                        "la.logos: transcription failed, " +
                        "audio kept",
                        sresult.Error + " — take " +
                        sresult.TakeId +
                        " kept in the brain.",
                        error: true);
                    return;
                }
                foreach (var segment in
                    sresult.Segments
                    ?? Array.Empty<string>())
                {
                    if (segment.Length == 0) continue;
                    var ins = await Inserter.InsertAsync(
                        segment);
                    if (ins.Ok)
                    {
                        _streamInsertedAny = true;
                        _streamInsertedChars +=
                            segment.Length;
                    }
                }
                if (_settings.StreamingFinalReplace
                    && sresult.ReplaceText.Length > 0
                    && _streamInsertedAny)
                {
                    // swap streamed span for parakeet's
                    // full-take decode.
                    if (Native.SendBackspaces(
                        _streamInsertedChars))
                        await Inserter.InsertAsync(
                            sresult.ReplaceText);
                }
                if (sendEnter && _streamInsertedAny)
                    Native.SendEnter();
                return;
            }
            BrainClient.StopResult result;
            var insertedAny = false;
            string insertError = null;
            if (_settings.ChunkedDecode && pipeline.Insert)
            {
                result = await _brain.StopChunkedAsync(wav,
                    async segment =>
                    {
                        if (_drained) return;
                        var ins = await Inserter.InsertAsync(segment);
                        if (ins.Ok) insertedAny = true;
                        else insertError = ins.Error;
                    }, _takePipeline);
            }
            else
            {
                result = await _brain.StopAsync(
                    wav, _takePipeline);
            }
            if (pipeline.Insert)
                _overlay?.Hide();
            UpdateChip();
            if (_drained)
            {
                // generation drained mid-transcription:
                // never insert from a dead generation; the
                // text stays in the brain's take record.
                _host?.Log("la.logos: take " +
                    result.TakeId +
                    " finished after drain; not inserted");
                return;
            }
            if (!result.Ok && result.ErrorCode == "empty_take")
            {
                Toast(
                    "la.logos: nothing captured",
                    "that take was too short to transcribe — " +
                    "hold caps a beat longer.",
                    error: true);
                return;
            }
            if (!result.Ok)
            {
                Toast(
                    "la.logos: transcription failed, " +
                    "audio kept",
                    (string.IsNullOrEmpty(result.Error)
                        ? "asr unavailable"
                        : result.Error)
                    + (string.IsNullOrEmpty(result.TakeId)
                        ? ""
                        : " — take " + result.TakeId +
                          " kept in the brain."),
                    error: true);
                return;
            }
            if (_settings.ChunkedDecode && pipeline.Insert)
            {
                // segments already inserted in stream order;
                // enter (if this take was enter-ended) fires
                // only after the last segment landed.
                if (insertError != null)
                {
                    Toast(
                        "la.logos: insertion failed, text kept",
                        insertError + " — text is in take " +
                        result.TakeId + ": " + result.Text,
                        error: true);
                    return;
                }
                if (sendEnter && insertedAny)
                    Native.SendEnter();
                return;
            }
            if (!pipeline.Insert || !result.Insert)
            {
                // overlay sink: final stage output stays in
                // the overlay, nothing inserted anywhere.
                if (_overlay != null
                    && _settings.OverlayEnabled)
                {
                    _overlay.SetStatus(
                        "● " + pipeline.PipelineId);
                    _overlay.SetPreview(result.Text);
                    _overlay.ShowOverlay();
                    ScheduleOverlayHide();
                }
                return;
            }
            if (string.IsNullOrEmpty(result.Text)) return;
            var inserted =
                await Inserter.InsertAsync(result.Text);
            if (!inserted.Ok)
            {
                Toast(
                    "la.logos: insertion failed, text kept",
                    inserted.Error + " — text is in take " +
                    result.TakeId + ": " + result.Text,
                    error: true);
                return;
            }
            // enter-ended take: end + send.
            if (sendEnter) Native.SendEnter();
        }
    }
}
