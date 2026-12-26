namespace Logos.Core;

// 16khz mono 16-bit pcm throughout: what capture produces, what the
// brain's dictation.stop / dictation.preview accept.
public static class AudioFormat
{
    public const int SampleRate = 16000;
    public const int BytesPerSample = 2;

    // shortest take worth decoding: 0.25s. parakeet's pre-encode conv
    // dies on near-zero frames with a raw onnx shape error (device,
    // 2026-12-26). pre-roll pads every real take past this, so shorter
    // means capture delivered nothing (mic just started, empty ring).
    // brain and worker enforce the same floor.
    public const int MinTakeSamples = SampleRate / 4;
}

public static class WavEncoder
{
    public static byte[] Encode(IReadOnlyList<short> samples)
    {
        var dataBytes = samples.Count * AudioFormat.BytesPerSample;
        var wav = new byte[44 + dataBytes];
        void Ascii(int offset, string s)
        {
            for (var i = 0; i < s.Length; i++) wav[offset + i] = (byte)s[i];
        }
        void U32(int offset, uint v) => BitConverter.GetBytes(v).CopyTo(wav, offset);
        void U16(int offset, ushort v) => BitConverter.GetBytes(v).CopyTo(wav, offset);

        Ascii(0, "RIFF");
        U32(4, (uint)(36 + dataBytes));
        Ascii(8, "WAVE");
        Ascii(12, "fmt ");
        U32(16, 16);                                   // fmt chunk size
        U16(20, 1);                                    // pcm
        U16(22, 1);                                    // mono
        U32(24, AudioFormat.SampleRate);
        U32(28, AudioFormat.SampleRate * AudioFormat.BytesPerSample); // byte rate
        U16(32, AudioFormat.BytesPerSample);           // block align
        U16(34, 16);                                   // bits per sample
        Ascii(36, "data");
        U32(40, (uint)dataBytes);
        for (var i = 0; i < samples.Count; i++)
            BitConverter.GetBytes(samples[i]).CopyTo(wav, 44 + i * 2);
        return wav;
    }
}

// always-on ring of the last ~500ms, so a take starts before the press
// edge instead of clipping the first word. contents are discarded
// continuously; nothing is kept until a take starts.
public sealed class PreRollBuffer
{
    private readonly short[] _ring;
    private readonly object _lock = new();
    private int _head;   // next write position
    private int _count;

    public PreRollBuffer(int capacitySamples = AudioFormat.SampleRate / 2)
    {
        _ring = new short[Math.Max(1, capacitySamples)];
    }

    // append runs on the winmm callback thread,
    // snapshot on the ui thread: lock both, or
    // head/count tear and snapshot indexes wild
    // (oz dec 26 2026 crash loop).
    public void Append(ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            foreach (var s in samples)
            {
                _ring[_head] = s;
                _head = (_head + 1) % _ring.Length;
                if (_count < _ring.Length) _count++;
            }
        }
    }

    public short[] Snapshot()
    {
        lock (_lock)
        {
            var outSamples = new short[_count];
            var start = (_head - _count + _ring.Length) % _ring.Length;
            for (var i = 0; i < _count; i++)
                outSamples[i] = _ring[(start + i) % _ring.Length];
            return outSamples;
        }
    }
}

// one take's samples: pre-roll first, then everything captured until stop.
public sealed class TakeBuffer
{
    private readonly List<short> _samples = new();
    private readonly object _lock = new();

    public void Begin(short[] preRoll)
    {
        lock (_lock)
        {
            _samples.Clear();
            _samples.AddRange(preRoll);
        }
    }

    public void Append(ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            foreach (var s in samples) _samples.Add(s);
        }
    }

    public int Count { get { lock (_lock) return _samples.Count; } }
    public double Seconds => (double)Count / AudioFormat.SampleRate;
    public bool TooShort => Count < AudioFormat.MinTakeSamples;

    public byte[] ToWav()
    {
        lock (_lock) return WavEncoder.Encode(_samples);
    }

    // preview window: last <=seconds of capture, never the whole prefix.
    public byte[] WindowWav(double seconds)
    {
        lock (_lock)
        {
            var take = Math.Min(_samples.Count, (int)(seconds * AudioFormat.SampleRate));
            return WavEncoder.Encode(_samples.GetRange(_samples.Count - take, take));
        }
    }

    // delta wav since a sample cursor, for streaming
    // feed: new audio only, cursor advances to count.
    public byte[] DeltaWav(int fromSample, out int newCursor)
    {
        lock (_lock)
        {
            newCursor = _samples.Count;
            var from = Math.Clamp(fromSample, 0, _samples.Count);
            return WavEncoder.Encode(
                _samples.GetRange(from, _samples.Count - from));
        }
    }

    // peak level 0..1 over the most recent chunk, for the meter.
    public static double Peak(ReadOnlySpan<short> samples)
    {
        var peak = 0;
        foreach (var s in samples)
        {
            var a = Math.Abs((int)s);
            if (a > peak) peak = a;
        }
        return peak / 32768.0;
    }

    // meter blocks 0..8, db scale: linear peak left normal speech
    // (~-20db peak) at one block. floor -50db, ceiling -3db.
    public static int MeterBlocks(double peak)
    {
        if (peak <= 0) return 0;
        var db = 20 * Math.Log10(Math.Min(1.0, peak));
        var frac = (db + 50) / 47;
        return Math.Clamp((int)Math.Round(frac * 8), 0, 8);
    }
}
