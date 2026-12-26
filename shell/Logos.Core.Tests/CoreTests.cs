using Logos.Core;
using Xunit;

namespace Logos.Core.Tests;

public class GestureTests
{
    [Fact]
    public void HoldStartsOnPressStopsOnRelease()
    {
        var m = new GestureMachine();
        Assert.Equal(GestureAction.StartTake, m.CapsDown(0));
        Assert.Equal(GestureAction.ShowOverlay, m.Tick(400)); // past tap threshold
        Assert.Equal(GestureState.HoldRecording, m.State);
        Assert.Equal(GestureAction.StopTake | GestureAction.HideOverlay, m.CapsUp(2000));
        Assert.Equal(GestureState.Idle, m.State);
    }

    [Fact]
    public void ShortHoldBeforeTickStillStops()
    {
        var m = new GestureMachine();
        m.CapsDown(0);
        // released at 500ms without a tick in between: not a tap, stop.
        Assert.Equal(GestureAction.StopTake, m.CapsUp(500));
    }

    [Fact]
    public void TapTogglesAndOverlayWaitsOutDoubleTapWindow()
    {
        var m = new GestureMachine();
        Assert.Equal(GestureAction.StartTake, m.CapsDown(0));
        Assert.Equal(GestureAction.None, m.CapsUp(120));
        Assert.Equal(GestureState.TapPending, m.State);
        Assert.Equal(GestureAction.None, m.Tick(120 + 350)); // window not yet lapsed
        Assert.Equal(GestureAction.ShowOverlay, m.Tick(120 + 351));
        Assert.Equal(GestureState.ToggleRecording, m.State);
        // press stops the toggle take; its release is swallowed.
        Assert.Equal(GestureAction.StopTake | GestureAction.HideOverlay, m.CapsDown(5000));
        Assert.Equal(GestureAction.None, m.CapsUp(5100));
        Assert.Equal(GestureState.Idle, m.State);
    }

    [Fact]
    public void DoubleTapCancelsTakeAndTogglesCapsWithoutOverlay()
    {
        var m = new GestureMachine();
        m.CapsDown(0);
        m.CapsUp(100);
        Assert.Equal(GestureAction.CancelTake | GestureAction.ToggleCaps, m.CapsDown(300));
        Assert.False(m.OverlayVisible);
        Assert.Equal(GestureAction.None, m.CapsUp(400));
        Assert.Equal(GestureState.Idle, m.State);
        Assert.False(m.Recording);
    }

    [Fact]
    public void SecondTapAfterWindowIsToggleStopNotCaps()
    {
        var m = new GestureMachine();
        m.CapsDown(0);
        m.CapsUp(100);
        var action = m.CapsDown(100 + 351);
        Assert.Equal(GestureAction.StopTake, action);
    }

    [Fact]
    public void EscCancelsAnyTakeAndIsInertWhenIdle()
    {
        var m = new GestureMachine();
        Assert.Equal(GestureAction.None, m.EscDown(0));
        m.CapsDown(0);
        m.Tick(400);
        Assert.Equal(GestureAction.CancelTake | GestureAction.HideOverlay, m.EscDown(900));
        Assert.Equal(GestureState.Idle, m.State);
    }

    [Fact]
    public void AutoRepeatPressIsIgnored()
    {
        var m = new GestureMachine();
        m.CapsDown(0);
        Assert.Equal(GestureAction.None, m.CapsDown(50));
        Assert.Equal(GestureAction.None, m.CapsDown(100));
    }

    [Fact]
    public void MaxTakeCapStopsRecording()
    {
        var m = new GestureMachine(maxTakeMs: 10_000);
        m.CapsDown(0);
        m.CapsUp(100);
        m.Tick(1000);
        Assert.Equal(GestureState.ToggleRecording, m.State);
        Assert.Equal(GestureAction.StopTake | GestureAction.HideOverlay, m.Tick(10_000));
        Assert.Equal(GestureState.Idle, m.State);
    }
}

public class AudioTests
{
    [Fact]
    public void WavHeaderIs16kMono16Bit()
    {
        var wav = WavEncoder.Encode(new short[] { 0, 1000, -1000 });
        Assert.Equal(44 + 6, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        Assert.Equal(1000, BitConverter.ToInt16(wav, 46));
    }

    [Fact]
    public void PreRollKeepsOnlyTheLastHalfSecondInOrder()
    {
        var pre = new PreRollBuffer(capacitySamples: 4);
        pre.Append(new short[] { 1, 2, 3 });
        pre.Append(new short[] { 4, 5, 6 });
        Assert.Equal(new short[] { 3, 4, 5, 6 }, pre.Snapshot());
    }

    [Fact]
    public void PreviewWindowSlicesLast12SecondsOnly()
    {
        var take = new TakeBuffer();
        take.Begin(Array.Empty<short>());
        var chunk = new short[AudioFormat.SampleRate]; // 1s
        for (var i = 0; i < 30; i++) take.Append(chunk);
        Assert.Equal(30, take.Seconds);
        var window = take.WindowWav(12);
        Assert.Equal(44 + 12 * AudioFormat.SampleRate * 2, window.Length);
        var full = take.ToWav();
        Assert.Equal(44 + 30 * AudioFormat.SampleRate * 2, full.Length);
    }

    [Fact]
    public void PeakLevelNormalizes()
    {
        Assert.Equal(0, TakeBuffer.Peak(new short[] { 0, 0 }));
        Assert.True(TakeBuffer.Peak(new short[] { -16384 }) > 0.49);
        Assert.True(TakeBuffer.Peak(new short[] { -16384 }) < 0.51);
    }
}

public class InsertionTests
{
    [Fact]
    public void EmptyTextInsertsNothing()
    {
        Assert.Equal(InsertionStrategy.None, InsertionPlanner.Plan("", clipboardUsable: true));
        Assert.Equal(InsertionStrategy.None, InsertionPlanner.Plan(null, clipboardUsable: true));
    }

    [Fact]
    public void PastePreferredInjectionFallback()
    {
        Assert.Equal(InsertionStrategy.ClipboardPaste, InsertionPlanner.Plan("hi", true));
        Assert.Equal(InsertionStrategy.KeyInjection, InsertionPlanner.Plan("hi", false));
        Assert.Equal(InsertionStrategy.KeyInjection, InsertionPlanner.Fallback(InsertionStrategy.ClipboardPaste));
        Assert.Equal(InsertionStrategy.None, InsertionPlanner.Fallback(InsertionStrategy.KeyInjection));
    }

    [Fact]
    public void ClipboardRestoreOnlyWhenStillOurs()
    {
        Assert.True(InsertionPlanner.ShouldRestore("saved", "inserted", "inserted"));
        Assert.False(InsertionPlanner.ShouldRestore("saved", "user copied this", "inserted"));
        Assert.False(InsertionPlanner.ShouldRestore(null, "inserted", "inserted"));
    }
}

public class BrainClientTests
{
    [Fact]
    public void HandlerNeverUsesProxyAndBoundsConnect()
    {
        // brain is loopback-only; proxy auto-detection in the default
        // handler crashed the shell on the lenovo (2026-12-25).
        using var handler = BrainClient.CreateHandler();
        Assert.False(handler.UseProxy);
        Assert.Equal(TimeSpan.FromSeconds(5), handler.ConnectTimeout);
    }
}

public class SettingsTests
{
    [Fact]
    public void SettingsRoundTripAndGarbageFallsBack()
    {
        var s = new ShellSettings { BrainUrl = "http://127.0.0.1:9999", MaxTakeSeconds = 60, OverlayEnabled = false };
        var back = ShellSettings.FromJson(s.ToJson());
        Assert.Equal("http://127.0.0.1:9999", back.BrainUrl);
        Assert.Equal(60, back.MaxTakeSeconds);
        Assert.False(back.OverlayEnabled);
        Assert.Equal("http://127.0.0.1:47841", ShellSettings.FromJson("not json").BrainUrl);
    }
}
