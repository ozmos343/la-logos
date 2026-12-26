using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CasuDeck.Contracts;
using Logos.Core;

namespace CasuDeck.LaLogos
{
    // la.logos: caps-gesture dictation as a casu-deck
    // module. port of the standalone shell's orchestration
    // (shell/Logos.Shell/ShellHost.cs, retired reference):
    // caps hook -> gesture machine -> capture + brain
    // commands -> overlay preview -> insertion. tray and
    // balloons become host toasts + status chip + log; the
    // settings window is gone, deck options renders the
    // declared rows and persists them to the [logos] ini
    // section.
    //
    // the module owns its own caps low-level hook, same
    // precedent as la.keybinds owning its hook: la.keybinds
    // chords are press-only and never suppress, so caps
    // hold/release/swallow is not expressible there. this
    // hook swallows caps edges only, plus esc while a take
    // is recording; everything else passes through.
    //
    // brain dependency, interim shape: module.json declares
    // the logos-brain sidecar in a "dependencies" array
    // (inert today -- no host dependency supervision exists
    // yet, that is a deck-side relay item, and the host
    // manifest parser ignores unknown keys). until the host
    // supervises it, this module does attach-or-spawn
    // itself like the standalone shell did, restarts a
    // spawned brain that dies while the module runs, and
    // kills only a brain it spawned, on Drain. a brain it
    // merely attached to is never killed.
    //
    // orchestration is ui-thread affine, like the shell:
    // hook callbacks and timers marshal onto the dispatcher
    // captured at Activate, and brain awaits resume there,
    // which clipboard insertion requires.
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
        public int ContractVersion => 15;

        public IReadOnlyList<ModuleCommandDescriptor>
            Commands { get; } = new[]
        {
            new ModuleCommandDescriptor
            {
                Id = "dictation.toggle",
                Module = "logos",
                Title = "toggle dictation",
                Description =
                    "start or stop a dictation take",
                Action = "logos-toggle",
                Keywords =
                    "dictation dictate toggle record mic",
            },
            new ModuleCommandDescriptor
            {
                Id = "dictation.cancel",
                Module = "logos",
                Title = "cancel dictation",
                Description =
                    "discard the running dictation take",
                Action = "logos-cancel",
                Keywords =
                    "dictation dictate cancel discard stop",
            },
            new ModuleCommandDescriptor
            {
                Id = "dictation.status",
                Module = "logos",
                Title = "dictation status",
                Description =
                    "brain, hook, mic and take state",
                Action = "logos-status",
                Keywords =
                    "dictation dictate status brain health",
            },
        };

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
                Key = "model_dir",
                Label = "model directory",
                Group = "logos",
                Kind = "text",
                Default = "",
                Help = "passed to a spawned brain; " +
                    "empty lets the brain decide; " +
                    "applies on next spawn",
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
                    "worker; applies on next spawn",
            },
        };

        private IModuleHostContext? _host;
        private ShellSettings _settings = new ShellSettings();
        private BrainClient _brain =
            new BrainClient("http://127.0.0.1:47841");
        private GestureMachine _gestures = new GestureMachine();
        private bool _gestureRebuildPending;

        private readonly PreRollBuffer _preRoll =
            new PreRollBuffer();
        private readonly TakeBuffer _take = new TakeBuffer();
        private MicCapture? _mic;
        private bool _micOk;
        private OverlayWindow? _overlay;
        private IModuleWindowHandle? _overlayHandle;
        private Dispatcher? _dispatcher;

        private IntPtr _hook;
        private Native.LowLevelKeyboardProc? _hookProc;
        private bool _capsDown;
        private bool _capturingTake;
        private double _peak;
        private DateTime _takeStartedUtc;

        private DispatcherTimer? _tickTimer;
        private DispatcherTimer? _previewTimer;
        private DispatcherTimer? _toggleTimer;
        private int _tickCount;

        private Process? _spawnedBrain;
        private DateTime _lastBrainSpawnUtc =
            DateTime.MinValue;
        private bool _ensuringBrain;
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

            _mic = new MicCapture();
            _mic.Samples += OnSamples;
            _micOk = _mic.Start(out var micError);
            if (!_micOk)
                Toast("la.logos: microphone unavailable",
                    micError +
                    " — dictation cannot capture.",
                    error: true);

            _hookProc = HookProc;
            _hook = Native.SetWindowsHookEx(
                Native.WH_KEYBOARD_LL, _hookProc,
                Native.GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
                Toast("la.logos: keyboard hook failed",
                    "caps gestures will not work " +
                    "(win32 error " +
                    Marshal.GetLastWin32Error() + ").",
                    error: true);

            _tickTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(50),
                DispatcherPriority.Normal,
                OnTick, _dispatcher);
            _tickTimer.Start();

            _previewTimer = new DispatcherTimer(
                TimeSpan.FromSeconds(2),
                DispatcherPriority.Normal,
                (s, e) => { _ = PreviewAsync(); },
                _dispatcher);
            _previewTimer.Start();

            _ = EnsureBrainAsync();
            _host.Log("la.logos active (hook " +
                (_hook != IntPtr.Zero ? "up" : "down") +
                ", mic " + (_micOk ? "up" : "down") + ")");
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
            // model_dir/python only reach a spawned brain;
            // a running brain is not restarted under the
            // user for a settings edit.
            _host.Log("la.logos config re-read (brain " +
                _settings.BrainUrl + ", max take " +
                _settings.MaxTakeSeconds + "s, overlay " +
                (_settings.OverlayEnabled ? "on" : "off") +
                "; model/python apply on next spawn)");
            if (brainUrlChanged && _active)
                _ = EnsureBrainAsync();
        }

        public string? ExecuteCommand(string action)
        {
            if (_host == null || !_active || _drained)
                throw new InvalidOperationException(
                    "la.logos generation not active");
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
                    _ = EnsureBrainAsync();
                    return StatusText();
                default:
                    throw new InvalidOperationException(
                        "unknown la.logos action " + action);
            }
        }

        private string StatusText()
        {
            return _brainStatus + "\n" +
                "gesture: " + _gestures.State +
                (_capturingTake ? ", capturing" : "") +
                "\nhook: " +
                (_hook != IntPtr.Zero ? "up" : "down") +
                ", mic: " + (_micOk ? "up" : "down") +
                ", brain process: " +
                (_spawnedBrain != null
                    ? "spawned by module"
                    : "attached or none");
        }

        // toggle is a synthesized caps tap through the same
        // gesture machine -- one state machine, no parallel
        // command-side take state to desync from the hook.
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
            Apply(_gestures.CapsDown(now));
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
            // unhook first: no caps edge may reach a
            // draining generation, and the next generation
            // must not fight this hook for caps.
            if (_hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _hookProc = null;
            _tickTimer?.Stop();
            _previewTimer?.Stop();
            _toggleTimer?.Stop();
            if (_capturingTake)
            {
                _capturingTake = false;
                _ = _brain.CancelAsync();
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
            KillSpawnedBrain();
            _active = false;
            _host?.Log("la.logos drained");
        }

        public void Dispose() => Drain();

        private void KillSpawnedBrain()
        {
            // only a brain this module spawned; an attached
            // brain outlives the generation and the next
            // one attaches to it.
            try
            {
                if (_spawnedBrain != null
                    && !_spawnedBrain.HasExited)
                    _spawnedBrain.Kill();
            }
            catch (Exception ex)
            {
                _host?.LogError(
                    "la.logos: spawned brain kill failed",
                    ex);
            }
            _spawnedBrain?.Dispose();
            _spawnedBrain = null;
        }

        private void RebuildGestures()
        {
            _gestures = new GestureMachine(
                _settings.MaxTakeSeconds * 1000L);
            _gestureRebuildPending = false;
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

            // interim supervision (see header): a spawned
            // brain that dies while the module runs is
            // respawned, at most one attempt per 10s so a
            // crashing brain cannot storm. an attached
            // brain dying surfaces at the next take/status,
            // where EnsureBrainAsync re-runs attach-or-spawn.
            if (++_tickCount % 100 == 0
                && _spawnedBrain != null
                && SpawnedBrainExited()
                && DateTime.UtcNow - _lastBrainSpawnUtc
                    > TimeSpan.FromSeconds(10))
            {
                _host?.Log("la.logos: spawned brain " +
                    "exited; respawning");
                _ = EnsureBrainAsync();
            }
        }

        private bool SpawnedBrainExited()
        {
            try
            {
                return _spawnedBrain == null
                    || _spawnedBrain.HasExited;
            }
            catch
            {
                return true;
            }
        }

        // brain: attach if it answers; otherwise spawn
        // logos-brain.exe beside the module (install dir as
        // fallback) if present. loud either way it ends up
        // down. interim module-side supervision until the
        // host owns the declared dependency.
        private async Task EnsureBrainAsync()
        {
            if (_ensuringBrain || _drained) return;
            _ensuringBrain = true;
            try
            {
                var status = await _brain.GetStatusAsync();
                if (!status.Reachable && !_drained)
                {
                    var brainExe = FindBrainExe();
                    if (brainExe != null)
                    {
                        try
                        {
                            SpawnBrain(brainExe);
                            for (var i = 0;
                                i < 20 && !status.Reachable
                                    && !_drained;
                                i++)
                            {
                                await Task.Delay(500);
                                status = await _brain
                                    .GetStatusAsync();
                            }
                        }
                        catch (Exception ex)
                        {
                            Toast(
                                "la.logos: brain spawn failed",
                                ex.Message, error: true);
                        }
                    }
                }
                _brainKnownDown = !status.Reachable;
                _brainAsrNotReady =
                    status.Reachable && !status.AsrReady;
                _brainStatus = status.Reachable
                    ? "brain: up at " + _settings.BrainUrl
                        + (status.AsrReady
                            ? ", asr ready"
                            : ", asr NOT ready (" +
                              status.Detail +
                              ") — takes will fail " +
                              "loudly, audio kept")
                    : "brain: DOWN at " + _settings.BrainUrl
                        + " (" + status.Detail +
                        "). start logos-brain or put " +
                        "logos-brain.exe beside the module.";
                _host?.Log("la.logos " + _brainStatus);
                if (!status.Reachable || !status.AsrReady)
                    Toast("la.logos", _brainStatus,
                        error: true);
                UpdateChip();
            }
            finally
            {
                _ensuringBrain = false;
            }
        }

        private string? FindBrainExe()
        {
            if (_host == null) return null;
            foreach (var dir in new[]
                { _host.ModuleDir, _host.InstallDir })
            {
                if (string.IsNullOrEmpty(dir)) continue;
                var candidate = Path.Combine(dir,
                    "logos-brain.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private void SpawnBrain(string brainExe)
        {
            if (_spawnedBrain != null
                && SpawnedBrainExited())
            {
                _spawnedBrain.Dispose();
                _spawnedBrain = null;
            }
            var args = "";
            if (!string.IsNullOrWhiteSpace(
                    _settings.ModelDir))
                args += " -model-dir \"" +
                    _settings.ModelDir + "\"";
            if (!string.IsNullOrWhiteSpace(_settings.Python))
                args += " -python \"" +
                    _settings.Python + "\"";
            _lastBrainSpawnUtc = DateTime.UtcNow;
            _spawnedBrain = Process.Start(
                new ProcessStartInfo
                {
                    FileName = brainExe,
                    Arguments = args.Trim(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory =
                        Path.GetDirectoryName(brainExe)
                        ?? "",
                });
            _host?.Log("la.logos: spawned brain " +
                brainExe);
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

        private IntPtr HookProc(int nCode, IntPtr wParam,
            IntPtr lParam)
        {
            if (nCode >= 0 && !_drained)
            {
                var data = Marshal.PtrToStructure<
                    Native.KBDLLHOOKSTRUCT>(lParam);
                var msg = wParam.ToInt32();
                var isDown = msg == Native.WM_KEYDOWN
                    || msg == Native.WM_SYSKEYDOWN;
                var isUp = msg == Native.WM_KEYUP
                    || msg == Native.WM_SYSKEYUP;

                if (data.vkCode == Native.VK_CAPITAL
                    && data.dwExtraInfo
                        != Native.CapsToggleMagic)
                {
                    // swallow every caps edge: no gesture
                    // leaks a caps flip except the
                    // deliberate double-tap injection.
                    if (isDown && !_capsDown)
                    {
                        _capsDown = true;
                        var now = NowMs();
                        Post(() => Apply(
                            _gestures.CapsDown(now)));
                    }
                    else if (isUp && _capsDown)
                    {
                        _capsDown = false;
                        var now = NowMs();
                        Post(() => Apply(
                            _gestures.CapsUp(now)));
                    }
                    return new IntPtr(1);
                }
                if (data.vkCode == Native.VK_ESCAPE
                    && isDown && _gestures.Recording)
                {
                    var now = NowMs();
                    Post(() => Apply(
                        _gestures.EscDown(now)));
                    return new IntPtr(1);
                }
            }
            return Native.CallNextHookEx(_hook, nCode,
                wParam, lParam);
        }

        private void Post(Action action)
        {
            // defer off the hook callback either way, like
            // the shell did.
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
                _ = _brain.CancelAsync();
            }
            if (action.HasFlag(GestureAction.StopTake))
                _ = StopTakeAsync();
            UpdateChip();
        }

        private void StartTake()
        {
            _take.Begin(_preRoll.Snapshot());
            _capturingTake = true;
            _takeStartedUtc = DateTime.UtcNow;
            var target = Native.ForegroundApp();
            var brain = _brain;
            _ = Task.Run(async () =>
            {
                // press edge is dictation.start per
                // contract; hold-vs-tap resolves after, so
                // mode is recorded as hold.
                if (!await brain.StartAsync("hold", target)
                    && !_drained)
                {
                    Post(() => Toast(
                        "la.logos: brain did not accept " +
                        "the take",
                        "dictation.start failed — is the " +
                        "brain up? " + _brainStatus,
                        error: true));
                }
            });
        }

        private async Task PreviewAsync()
        {
            if (!_capturingTake || _overlay == null
                || !_overlay.IsVisible || _drained)
                return;
            var text = await _brain.PreviewAsync(
                _take.WindowWav(12));
            if (text != null && _capturingTake
                && !_drained)
                _overlay.SetPreview(text);
        }

        private async Task StopTakeAsync()
        {
            _capturingTake = false;
            var wav = _take.ToWav();
            if (_settings.OverlayEnabled
                && _overlay != null)
            {
                _overlay.SetStatus("◐ transcribing");
                _overlay.ShowOverlay();
            }
            var result = await _brain.StopAsync(wav);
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
            }
        }
    }
}
