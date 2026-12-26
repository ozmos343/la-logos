using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Logos.Core;
using Forms = System.Windows.Forms;

namespace Logos.Shell;

// orchestration: caps hook -> gesture machine -> capture + brain
// commands -> overlay preview -> insertion. the disposable half;
// everything durable lives in the brain.
internal sealed class ShellHost : IDisposable
{
    private readonly ShellSettings _settings;
    private readonly string _settingsPath;
    private BrainClient _brain;
    private GestureMachine _gestures;
    private readonly PreRollBuffer _preRoll = new PreRollBuffer();
    private readonly TakeBuffer _take = new TakeBuffer();
    private MicCapture _mic;
    private OverlayWindow _overlay;
    private Forms.NotifyIcon _tray;
    private IntPtr _hook;
    private Native.LowLevelKeyboardProc _hookProc; // kept alive
    private bool _capsDown;
    private bool _capturingTake;
    private double _peak;
    private DateTime _takeStartedUtc;
    private DispatcherTimer _tickTimer;
    private DispatcherTimer _previewTimer;
    private Process _spawnedBrain;
    private string _brainStatus = "brain: not checked yet";

    public ShellHost()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "la-logos");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        _settings = File.Exists(_settingsPath)
            ? ShellSettings.FromJson(File.ReadAllText(_settingsPath))
            : new ShellSettings();
        _brain = new BrainClient(_settings.BrainUrl);
        _gestures = new GestureMachine(_settings.MaxTakeSeconds * 1000L);
    }

    public void Start()
    {
        _overlay = new OverlayWindow();
        SetupTray();

        _mic = new MicCapture();
        _mic.Samples += OnSamples;
        if (!_mic.Start(out var micError))
            Balloon("la.logos: microphone unavailable", micError + " — dictation cannot capture.");

        _hookProc = HookProc;
        _hook = Native.SetWindowsHookEx(
            Native.WH_KEYBOARD_LL, _hookProc,
            Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Balloon("la.logos: keyboard hook failed",
                "caps gestures will not work (win32 error " + Marshal.GetLastWin32Error() + ").");

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _tickTimer.Tick += (s, e) =>
        {
            Apply(_gestures.Tick(NowMs()));
            if (_capturingTake && _overlay.IsVisible)
                _overlay.SetLevel(_peak, (DateTime.UtcNow - _takeStartedUtc).TotalSeconds);
            _peak *= 0.7;
        };
        _tickTimer.Start();

        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _previewTimer.Tick += async (s, e) => await PreviewAsync();
        _previewTimer.Start();

        _ = EnsureBrainAsync();
    }

    // brain: attach if it answers; otherwise spawn logos-brain.exe
    // beside the shell if present. loud either way it ends up down.
    private async Task EnsureBrainAsync()
    {
        var status = await _brain.GetStatusAsync();
        if (!status.Reachable)
        {
            var brainExe = Path.Combine(AppContext.BaseDirectory, "logos-brain.exe");
            if (File.Exists(brainExe))
            {
                try
                {
                    var args = "";
                    if (!string.IsNullOrWhiteSpace(_settings.ModelDir))
                        args += " -model-dir \"" + _settings.ModelDir + "\"";
                    if (!string.IsNullOrWhiteSpace(_settings.Python))
                        args += " -python \"" + _settings.Python + "\"";
                    _spawnedBrain = Process.Start(new ProcessStartInfo
                    {
                        FileName = brainExe,
                        Arguments = args.Trim(),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = AppContext.BaseDirectory,
                    });
                    for (var i = 0; i < 20 && !status.Reachable; i++)
                    {
                        await Task.Delay(500);
                        status = await _brain.GetStatusAsync();
                    }
                }
                catch (Exception ex)
                {
                    Balloon("la.logos: brain spawn failed", ex.Message);
                }
            }
        }
        _brainStatus = status.Reachable
            ? "brain: up at " + _settings.BrainUrl + (status.AsrReady
                ? ", asr ready"
                : ", asr NOT ready (" + status.Detail + ") — takes will fail loudly, audio kept")
            : "brain: DOWN at " + _settings.BrainUrl + " (" + status.Detail
                + "). start logos-brain or put logos-brain.exe beside the shell.";
        _tray.Text = status.Reachable && status.AsrReady
            ? "la.logos — hold caps to dictate"
            : "la.logos — brain problem, see settings";
        if (!status.Reachable || !status.AsrReady)
            Balloon("la.logos", _brainStatus);
    }

    private void SetupTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "la.logos — hold caps to dictate",
            Visible = true,
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("settings…", null, (s, e) => OpenSettings());
        menu.Items.Add("check brain", null, async (s, e) => await EnsureBrainAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("quit", null, (s, e) => Application.Current.Shutdown());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (s, e) => OpenSettings();
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings, _brainStatus);
        window.Saved += () =>
        {
            File.WriteAllText(_settingsPath, _settings.ToJson());
            _brain = new BrainClient(_settings.BrainUrl);
            _gestures = new GestureMachine(_settings.MaxTakeSeconds * 1000L);
            _ = EnsureBrainAsync();
        };
        window.Show();
        window.Activate();
    }

    private void Balloon(string title, string text)
    {
        _tray?.ShowBalloonTip(6000, title, text, Forms.ToolTipIcon.Warning);
    }

    private static long NowMs() => Environment.TickCount64;

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            var msg = wParam.ToInt32();
            var isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
            var isUp = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;

            if (data.vkCode == Native.VK_CAPITAL && data.dwExtraInfo != Native.CapsToggleMagic)
            {
                // swallow every caps edge: no gesture leaks a caps flip
                // except the deliberate double-tap injection.
                if (isDown && !_capsDown)
                {
                    _capsDown = true;
                    var now = NowMs();
                    Application.Current.Dispatcher.BeginInvoke(
                        new Action(() => Apply(_gestures.CapsDown(now))));
                }
                else if (isUp && _capsDown)
                {
                    _capsDown = false;
                    var now = NowMs();
                    Application.Current.Dispatcher.BeginInvoke(
                        new Action(() => Apply(_gestures.CapsUp(now))));
                }
                return new IntPtr(1);
            }
            if (data.vkCode == Native.VK_ESCAPE && isDown && _gestures.Recording)
            {
                var now = NowMs();
                Application.Current.Dispatcher.BeginInvoke(
                    new Action(() => Apply(_gestures.EscDown(now))));
                return new IntPtr(1);
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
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
        if (action == GestureAction.None) return;
        if (action.HasFlag(GestureAction.StartTake)) StartTake();
        if (action.HasFlag(GestureAction.ShowOverlay) && _settings.OverlayEnabled)
        {
            _overlay.SetStatus("● rec");
            _overlay.SetPreview("");
            _overlay.ShowOverlay();
        }
        if (action.HasFlag(GestureAction.HideOverlay)) _overlay.Hide();
        if (action.HasFlag(GestureAction.ToggleCaps)) Native.ToggleCaps();
        if (action.HasFlag(GestureAction.CancelTake))
        {
            _capturingTake = false;
            _ = _brain.CancelAsync();
        }
        if (action.HasFlag(GestureAction.StopTake)) _ = StopTakeAsync();
    }

    private void StartTake()
    {
        _take.Begin(_preRoll.Snapshot());
        _capturingTake = true;
        _takeStartedUtc = DateTime.UtcNow;
        var target = Native.ForegroundApp();
        _ = Task.Run(async () =>
        {
            // press edge is dictation.start per contract; hold-vs-tap
            // resolves after, so mode is recorded as hold.
            var start = await _brain.StartAsync("hold", target);
            if (!start.Ok)
            {
                Application.Current.Dispatcher.Invoke(() =>
                    Balloon("la.logos: brain did not accept the take",
                        "dictation.start failed — is the brain up? " + _brainStatus));
            }
        });
    }

    private async Task PreviewAsync()
    {
        if (!_capturingTake || !_overlay.IsVisible) return;
        var text = await _brain.PreviewAsync(_take.WindowWav(12));
        if (text != null && _capturingTake) _overlay.SetPreview(text);
    }

    private async Task StopTakeAsync()
    {
        _capturingTake = false;
        var wav = _take.ToWav();
        if (_settings.OverlayEnabled)
        {
            _overlay.SetStatus("◐ transcribing");
            _overlay.ShowOverlay();
        }
        var result = await _brain.StopAsync(wav);
        _overlay.Hide();
        if (!result.Ok)
        {
            Balloon("la.logos: transcription failed, audio kept",
                (string.IsNullOrEmpty(result.Error) ? "asr unavailable" : result.Error)
                + (string.IsNullOrEmpty(result.TakeId) ? "" : " — take " + result.TakeId + " kept in the brain."));
            return;
        }
        if (string.IsNullOrEmpty(result.Text)) return;
        var inserted = await Inserter.InsertAsync(result.Text);
        if (!inserted.Ok)
        {
            Balloon("la.logos: insertion failed, text kept",
                inserted.Error + " — text is in take " + result.TakeId + ": " + result.Text);
        }
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
        _tickTimer?.Stop();
        _previewTimer?.Stop();
        _mic?.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        try
        {
            if (_spawnedBrain != null && !_spawnedBrain.HasExited)
                _spawnedBrain.Kill();
        }
        catch
        {
            // brain outliving the shell is fine; it is attachable later
        }
    }
}
