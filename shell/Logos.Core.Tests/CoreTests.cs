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
    public void EnterEndsHoldTakeAndMarksSendEnter()
    {
        var m = new GestureMachine();
        m.CapsDown(0);
        m.Tick(400);
        Assert.Equal(
            GestureAction.StopTake | GestureAction.HideOverlay
                | GestureAction.SendEnter,
            m.EnterDown(2000));
        // caps still physically down: release swallowed.
        Assert.Equal(GestureState.SwallowRelease, m.State);
        Assert.Equal(GestureAction.None, m.CapsUp(2100));
        Assert.Equal(GestureState.Idle, m.State);
    }

    [Fact]
    public void EnterEndsToggleTakeAndIsInertWhenIdle()
    {
        var m = new GestureMachine();
        Assert.Equal(GestureAction.None, m.EnterDown(0));
        m.CapsDown(0);
        m.CapsUp(120);
        m.Tick(500);
        Assert.Equal(GestureState.ToggleRecording, m.State);
        Assert.Equal(
            GestureAction.StopTake | GestureAction.HideOverlay
                | GestureAction.SendEnter,
            m.EnterDown(3000));
        Assert.Equal(GestureState.Idle, m.State);
        Assert.False(m.Recording);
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
    public void EmptyAndTinyTakesAreTooShortToDecode()
    {
        // parakeet dies on zero frames; floor is 0.25s and
        // pre-roll alone (0.5s) clears it when capture runs.
        var take = new TakeBuffer();
        take.Begin(Array.Empty<short>());
        Assert.True(take.TooShort);
        take.Append(new short[AudioFormat.MinTakeSamples - 1]);
        Assert.True(take.TooShort);
        take.Append(new short[1]);
        Assert.False(take.TooShort);

        var pre = new PreRollBuffer();
        pre.Append(new short[AudioFormat.SampleRate / 2]);
        take.Begin(pre.Snapshot());
        Assert.False(take.TooShort);
    }

    [Fact]
    public void PeakLevelNormalizes()
    {
        Assert.Equal(0, TakeBuffer.Peak(new short[] { 0, 0 }));
        Assert.True(TakeBuffer.Peak(new short[] { -16384 }) > 0.49);
        Assert.True(TakeBuffer.Peak(new short[] { -16384 }) < 0.51);
    }

    [Fact]
    public void MeterBlocksDbScale()
    {
        Assert.Equal(0, TakeBuffer.MeterBlocks(0));
        Assert.True(TakeBuffer.MeterBlocks(0.003) <= 1); // ~-50db floor
        var speech = TakeBuffer.MeterBlocks(0.1); // ~-20db peak
        Assert.True(speech >= 4 && speech <= 6);
        Assert.True(TakeBuffer.MeterBlocks(0.5) >= 7); // loud
        Assert.Equal(8, TakeBuffer.MeterBlocks(1.0));
    }

    [Fact]
    public void PreviewHoldsThroughSilence()
    {
        // pause pushes words out of the 12s window:
        // empty decode must not erase the preview.
        Assert.Equal("hello there",
            PreviewText.Resolve("hello there", ""));
        Assert.Equal("hello there",
            PreviewText.Resolve("hello there", "  "));
        Assert.Equal("hello there",
            PreviewText.Resolve("hello there", null));
    }

    [Fact]
    public void PreviewHoldsWhenWindowShrinksToFragment()
    {
        // window sliding past speech returns a shorter
        // fragment of what was already shown.
        Assert.Equal("the whole sentence i said",
            PreviewText.Resolve(
                "the whole sentence i said", "i said"));
        Assert.Equal("the whole sentence i said.",
            PreviewText.Resolve(
                "the whole sentence i said.", "Sentence i said"));
    }

    [Fact]
    public void PreviewAcceptsNewContent()
    {
        Assert.Equal("first words",
            PreviewText.Resolve("", "first words"));
        // resumed speech after a pause: new words the
        // held text does not contain replace it.
        Assert.Equal("back again now",
            PreviewText.Resolve(
                "the whole sentence i said",
                "back again now"));
        // continuous speech: window drops early words
        // but adds new ones.
        Assert.Equal("sentence i said and more",
            PreviewText.Resolve(
                "the whole sentence i said",
                "sentence i said and more"));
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

public class HoldEdgeTests
{
    [Fact]
    public void PressReleaseEdgesDriveHoldGesture()
    {
        var edges = new HoldEdges(new GestureMachine());
        Assert.False(edges.EscArmed);
        Assert.Equal(GestureAction.StartTake,
            edges.Dispatch(HoldEdges.PressAction, 0));
        Assert.True(edges.EscArmed); // recording: esc armed
        Assert.Equal(GestureAction.ShowOverlay,
            edges.Gestures.Tick(400));
        Assert.Equal(
            GestureAction.StopTake | GestureAction.HideOverlay,
            edges.Dispatch(HoldEdges.ReleaseAction, 2000));
        Assert.False(edges.EscArmed);
    }

    [Fact]
    public void TapEdgesToggleAndEscCancelsWhileArmed()
    {
        var edges = new HoldEdges(new GestureMachine());
        edges.Dispatch(HoldEdges.PressAction, 0);
        Assert.Equal(GestureAction.None,
            edges.Dispatch(HoldEdges.ReleaseAction, 120));
        // toggle take running, caps up: esc stays armed
        // (consumer-armed seam, not just while held).
        Assert.True(edges.EscArmed);
        Assert.Equal(GestureAction.CancelTake,
            edges.Dispatch(HoldEdges.EscAction, 500));
        Assert.False(edges.EscArmed);
        Assert.False(edges.Gestures.Recording);
    }

    [Fact]
    public void DoubleTapEdgesCancelAndToggleCaps()
    {
        var edges = new HoldEdges(new GestureMachine());
        edges.Dispatch(HoldEdges.PressAction, 0);
        edges.Dispatch(HoldEdges.ReleaseAction, 100);
        Assert.Equal(
            GestureAction.CancelTake | GestureAction.ToggleCaps,
            edges.Dispatch(HoldEdges.PressAction, 300));
        Assert.False(edges.EscArmed);
        Assert.Equal(GestureAction.None,
            edges.Dispatch(HoldEdges.ReleaseAction, 400));
    }

    [Theory]
    [InlineData("logos-phoneme")]
    [InlineData("logos-ipa-words")]
    [InlineData("logos-streaming")]
    public void NonCapsDoubleTapCancelsWithoutCapsFlip(
        string press)
    {
        // oz f9 phoneme 2026-12-26: pressing f9 twice
        // enabled caps lock. double-tap on a non-caps
        // pipeline bind cancels the take, never flips caps.
        var edges = new HoldEdges(new GestureMachine());
        edges.Dispatch(press, 0);
        edges.Dispatch(press + "-release", 100);
        Assert.Equal(
            GestureAction.CancelTake,
            edges.Dispatch(press, 300));
        Assert.False(edges.Gestures.Recording);
        Assert.Equal(GestureAction.None,
            edges.Dispatch(press + "-release", 400));
    }

    [Fact]
    public void CrossPipelineDoubleTapNeverFlipsCaps()
    {
        // f9 tap, then caps press inside the window: not a
        // caps double-tap, no flip. caps tap, then f9
        // press: likewise.
        var edges = new HoldEdges(new GestureMachine());
        edges.Dispatch("logos-phoneme", 0);
        edges.Dispatch("logos-phoneme-release", 100);
        Assert.Equal(GestureAction.CancelTake,
            edges.Dispatch(HoldEdges.PressAction, 300));
        edges.Dispatch(HoldEdges.ReleaseAction, 400);

        edges.Dispatch(HoldEdges.PressAction, 1000);
        edges.Dispatch(HoldEdges.ReleaseAction, 1100);
        Assert.Equal(GestureAction.CancelTake,
            edges.Dispatch("logos-phoneme", 1300));
    }

    [Fact]
    public void EnterArmedOnlyWhileRecording()
    {
        var edges = new HoldEdges(new GestureMachine());
        Assert.False(edges.EnterArmed);
        Assert.Equal(GestureAction.None,
            edges.Dispatch(HoldEdges.EnterAction, 0));
        edges.Dispatch(HoldEdges.PressAction, 0);
        Assert.True(edges.EnterArmed);
        var action = edges.Dispatch(HoldEdges.EnterAction, 900);
        Assert.True(action.HasValue
            && action.Value.HasFlag(GestureAction.StopTake)
            && action.Value.HasFlag(GestureAction.SendEnter));
        Assert.False(edges.EnterArmed);
    }

    [Fact]
    public void NonEdgeActionsAreNotRouted()
    {
        var edges = new HoldEdges(new GestureMachine());
        Assert.Null(edges.Dispatch("logos-toggle", 0));
        Assert.Null(edges.Dispatch("logos-status", 0));
        Assert.False(edges.Gestures.Recording);
    }

    [Fact]
    public void CommandIdsCarryModulePrefix()
    {
        // host validation: command id must start with its
        // module ("logos."); build 13 shipped dictation.*
        // ids and the generation was refused on device.
        Assert.NotEmpty(HoldEdges.CommandIds);
        foreach (var id in HoldEdges.CommandIds)
            Assert.StartsWith("logos.", id);
        Assert.Equal("logos.hold", HoldEdges.Slug);
    }

    [Fact]
    public void SyntheticReleaseEndsHoldTake()
    {
        // capture suspend / rebind / drain: la.keys sends a
        // synthetic release first, so a held take stops
        // instead of sticking in recording.
        var edges = new HoldEdges(new GestureMachine());
        edges.Dispatch(HoldEdges.PressAction, 0);
        edges.Gestures.Tick(400);
        Assert.Equal(
            GestureAction.StopTake | GestureAction.HideOverlay,
            edges.Dispatch(HoldEdges.ReleaseAction, 450));
        Assert.Equal(GestureState.Idle, edges.Gestures.State);
    }
}

public class BrainDependencyTests
{
    [Fact]
    public void DeclarationShapeMatchesContract16()
    {
        // module.json must mirror these values exactly or
        // the host refuses the generation; ci packaging
        // asserts the manifest against the same shape.
        Assert.Equal("brain", BrainDependency.Id);
        Assert.Equal("logos-brain.exe",
            BrainDependency.Executable);
        Assert.DoesNotContain("/", BrainDependency.Executable);
        Assert.DoesNotContain("\\", BrainDependency.Executable);
        Assert.Equal("http://127.0.0.1:47841/status",
            BrainDependency.HealthUrl);
        Assert.True(BrainDependency.Required);
        Assert.Equal("on-failure", BrainDependency.Restart);
        Assert.Equal(5, BrainDependency.MaxRestarts);
        Assert.Equal(60, BrainDependency.RestartWindowSeconds);
        Assert.Equal(500, BrainDependency.BackoffMs);
        Assert.Equal(3000, BrainDependency.StopTimeoutMs);
        Assert.Equal(
            new[]
            {
                "-model-dir", "{ini:logos.model_dir=}",
                "-python", "{ini:logos.python=python}",
                "-threads", "4",
                "-phoneme-model-dir",
                "{ini:logos.phoneme_model_dir=}",
                "-streaming-model-dir",
                "{ini:logos.streaming_model_dir=}",
            },
            BrainDependency.Args);
    }
}

public class PipelineTests
{
    [Fact]
    public void DictationKeepsShippedActionFamily()
    {
        var d = Pipelines.Get("dictation");
        Assert.Equal("logos.hold", d.CommandId);
        Assert.Equal("logos-hold", d.PressAction);
        Assert.Equal("logos-hold-release", d.ReleaseAction);
        Assert.True(d.Insert);
        var p = Pipelines.Get("phoneme");
        Assert.Equal("logos.phoneme", p.CommandId);
        Assert.Equal("logos-phoneme", p.PressAction);
        // oz 2026-12-26: phoneme inserts like regular
        // transcription; ipa-words likewise.
        Assert.True(p.Insert);
        Assert.True(Pipelines.Get("ipa-words").Insert);
        // caps flip is dictation's caps bind only.
        Assert.True(d.CapsGesture);
        Assert.False(p.CapsGesture);
        Assert.False(
            Pipelines.Get("streaming").CapsGesture);
        Assert.False(
            Pipelines.Get("ipa-words").CapsGesture);
    }

    [Fact]
    public void PressEdgeSelectsPipeline()
    {
        var edges = new HoldEdges(new GestureMachine());
        Assert.Equal("dictation", edges.CurrentPipeline);
        edges.Dispatch("logos-phoneme", 0);
        Assert.Equal("phoneme", edges.CurrentPipeline);
        Assert.True(edges.Gestures.Recording);
        // mid-take press of another pipeline does not switch
        edges.Dispatch("logos-hold", 100);
        Assert.Equal("phoneme", edges.CurrentPipeline);
        edges.Dispatch("logos-phoneme-esc", 200);
        Assert.False(edges.Gestures.Recording);
    }

    [Fact]
    public void UnknownPipelineFailsLoud()
    {
        Assert.Throws<InvalidOperationException>(
            () => Pipelines.Get("nope"));
        Assert.False(Pipelines.TryResolveAction(
            "logos-nope", out _, out _));
    }

    [Fact]
    public void EveryPipelineCommandCarriesPrefix()
    {
        foreach (var p in Pipelines.All)
            Assert.StartsWith("logos.", p.CommandId);
        Assert.Contains("logos.phoneme", HoldEdges.CommandIds);
        Assert.Contains("logos.streaming", HoldEdges.CommandIds);
        var st = Pipelines.Get("streaming");
        Assert.Equal("logos.streaming", st.CommandId);
        Assert.Equal("logos-streaming", st.PressAction);
        Assert.True(st.Insert);
        Assert.Contains("logos.ipa-words", HoldEdges.CommandIds);
    }

    [Fact]
    public void FailedStreamingStartThenCapsStartsDictation()
    {
        // oz 2026-12-26: streaming start failed (model
        // dir not in brain at spawn), then caps no longer
        // started dictation -- the dead take sat in
        // toggle-recording and caps press read as its
        // toggle-stop. abort on start failure resets.
        var edges = new HoldEdges(new GestureMachine());
        Assert.Equal(GestureAction.StartTake,
            edges.Dispatch("logos-streaming", 0));
        edges.Dispatch("logos-streaming-release", 100);
        // tap -> toggle take running, start fails async.
        edges.AbortTake();
        Assert.False(edges.Gestures.Recording);
        Assert.False(edges.EscArmed);
        Assert.Equal("dictation", edges.CurrentPipeline);
        // caps press starts dictation, not a stop.
        Assert.Equal(GestureAction.StartTake,
            edges.Dispatch(HoldEdges.PressAction, 5000));
        Assert.Equal("dictation", edges.CurrentPipeline);
        edges.Gestures.Tick(5400); // hold, overlay up
        Assert.Equal(GestureAction.StopTake
                | GestureAction.HideOverlay,
            edges.Dispatch(HoldEdges.ReleaseAction, 7000));
    }

    [Theory]
    [InlineData("logos-streaming")]
    [InlineData("logos-phoneme")]
    [InlineData("logos-ipa-words")]
    [InlineData("logos-hold")]
    public void FailedHoldStartSwallowsReleaseThenCapsWorks(
        string press)
    {
        // start fails while key still down: release is
        // swallowed, machine idle after, caps works.
        var edges = new HoldEdges(new GestureMachine());
        edges.Dispatch(press, 0);
        edges.Gestures.Tick(400); // hold, overlay up
        var abort = edges.AbortTake();
        Assert.True(abort.HasFlag(
            GestureAction.HideOverlay));
        Assert.False(edges.Gestures.Recording);
        Assert.Equal(GestureAction.None,
            edges.Dispatch(press + "-release", 900));
        Assert.Equal(GestureState.Idle,
            edges.Gestures.State);
        Assert.Equal(GestureAction.StartTake,
            edges.Dispatch(HoldEdges.PressAction, 2000));
    }
}
