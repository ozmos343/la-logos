// ported from shell/Logos.Shell/MicCapture.cs when la.logos became a
// casu-deck module; the standalone shell stays in tree as
// reference and is retired, so fixes land here now.
#nullable disable
using System;
using System.Runtime.InteropServices;
using Logos.Core;

namespace CasuDeck.LaLogos;

// microphone capture via winmm waveIn: no package dependency, exact
// 16khz mono 16-bit format the brain wants, buildable anywhere.
// (wasapi/naudio would add a dependency for device selection this
// shell does not need yet; default device only.)
// capture runs always so the pre-roll ring is warm; samples go to the
// ring and, while a take runs, to the take buffer. nothing is stored
// or sent until a take stops.
internal sealed class MicCapture : IDisposable
{
    private const int WAVE_MAPPER = -1;
    private const uint CALLBACK_FUNCTION = 0x00030000;
    private const uint WIM_DATA = 0x3C0;
    private const int BufferCount = 8;
    private const int BufferSamples = AudioFormat.SampleRate / 10; // 100ms

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

    [DllImport("winmm.dll")]
    private static extern uint waveInOpen(out IntPtr phwi, int uDeviceID, ref WAVEFORMATEX pwfx,
        WaveInProc dwCallback, IntPtr dwInstance, uint fdwOpen);
    // headers by pointer, never ref struct: winmm keeps the
    // LPWAVEHDR and writes dwBytesRecorded/dwFlags into it
    // asynchronously. a ref struct marshals a copy whose
    // address dangles after the call -- device queues a dead
    // pointer, callbacks never deliver, every take captures
    // 0 samples (oz device 2026-12-26, 4-6s holds toasted
    // too-short). allocated header memory is the contract.
    [DllImport("winmm.dll")]
    private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern uint waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")]
    private static extern uint waveInStop(IntPtr hwi);
    [DllImport("winmm.dll")]
    private static extern uint waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")]
    private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern uint waveInClose(IntPtr hwi);

    private IntPtr _device;
    private WaveInProc _callback; // kept alive for the device lifetime
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly IntPtr[] _buffers = new IntPtr[BufferCount];
    private bool _running;

    public event Action<short[]> Samples;

    public bool Start(out string error)
    {
        error = "";
        var format = new WAVEFORMATEX
        {
            wFormatTag = 1, // pcm
            nChannels = 1,
            nSamplesPerSec = AudioFormat.SampleRate,
            nAvgBytesPerSec = AudioFormat.SampleRate * AudioFormat.BytesPerSample,
            nBlockAlign = AudioFormat.BytesPerSample,
            wBitsPerSample = 16,
            cbSize = 0,
        };
        _callback = OnWaveIn;
        var rc = waveInOpen(out _device, WAVE_MAPPER, ref format, _callback, IntPtr.Zero, CALLBACK_FUNCTION);
        if (rc != 0)
        {
            error = "microphone open failed (winmm error " + rc + ")";
            return false;
        }
        for (var i = 0; i < BufferCount; i++)
        {
            _buffers[i] = Marshal.AllocHGlobal(BufferSamples * AudioFormat.BytesPerSample);
            var header = new WAVEHDR
            {
                lpData = _buffers[i],
                dwBufferLength = (uint)(BufferSamples * AudioFormat.BytesPerSample),
            };
            _headers[i] = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEHDR>());
            Marshal.StructureToPtr(header, _headers[i], false);
            rc = waveInPrepareHeader(_device, _headers[i], (uint)Marshal.SizeOf<WAVEHDR>());
            if (rc != 0)
            {
                error = "microphone buffer prepare failed (winmm error " + rc + ")";
                return false;
            }
            rc = waveInAddBuffer(_device, _headers[i], (uint)Marshal.SizeOf<WAVEHDR>());
            if (rc != 0)
            {
                error = "microphone buffer queue failed (winmm error " + rc + ")";
                return false;
            }
        }
        // running before start: buffers can complete
        // immediately, and a callback that sees
        // not-running drops its buffer without
        // requeueing (oz dec 26 2026).
        _running = true;
        rc = waveInStart(_device);
        if (rc != 0)
        {
            _running = false;
            error = "microphone start failed (winmm error " + rc + ")";
            return false;
        }
        return true;
    }

    private void OnWaveIn(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
    {
        if (uMsg != WIM_DATA || !_running || _device == IntPtr.Zero) return;
        var header = Marshal.PtrToStructure<WAVEHDR>(dwParam1);
        var count = (int)(header.dwBytesRecorded / AudioFormat.BytesPerSample);
        if (count > BufferSamples) count = BufferSamples;
        if (count > 0 && header.lpData != IntPtr.Zero)
        {
            var samples = new short[count];
            Marshal.Copy(header.lpData, samples, 0, count);
            Samples?.Invoke(samples);
        }
        if (!_running || _device == IntPtr.Zero) return;
        // requeue by the same allocated header pointer the
        // device handed back in dwParam1.
        waveInAddBuffer(_device, dwParam1, (uint)Marshal.SizeOf<WAVEHDR>());
    }

    public void Dispose()
    {
        if (_device == IntPtr.Zero) return;
        _running = false;
        waveInStop(_device);
        waveInReset(_device);
        for (var i = 0; i < BufferCount; i++)
        {
            if (_headers[i] == IntPtr.Zero) continue;
            waveInUnprepareHeader(_device, _headers[i], (uint)Marshal.SizeOf<WAVEHDR>());
            Marshal.FreeHGlobal(_headers[i]);
            Marshal.FreeHGlobal(_buffers[i]);
        }
        waveInClose(_device);
        _device = IntPtr.Zero;
    }
}
