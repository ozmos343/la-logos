#!/usr/bin/env python3
"""la.logos asr eval: parakeet tdt 0.6b v3 int8 (sherpa-onnx) vs whisper
small (faster-whisper, cached multilingual weights — not small.en).

measures per take: decode latency (model resident, warm), transcript.
full-file decode for qualitative accuracy comparison. rss sampled around
model load. all timings on this vm; see report.md for hardware.
"""
import json
import os
import resource
import sys
import time
import wave

import numpy as np

EVAL = os.path.dirname(os.path.abspath(__file__))
TAKES = ["take_5s_5s.wav", "take_20s_10s.wav", "take_45s_15s.wav",
         "take_70s_10s.wav", "take_95s_15s.wav"]


def rss_mb():
    return resource.getrusage(resource.RUSAGE_SELF).ru_maxrss / 1024


def read_wav(path):
    with wave.open(path) as w:
        assert w.getframerate() == 16000 and w.getnchannels() == 1
        frames = w.readframes(w.getnframes())
    return np.frombuffer(frames, dtype=np.int16).astype(np.float32) / 32768.0


def bench_parakeet():
    import sherpa_onnx
    model_dir = os.path.join(EVAL, "models",
                             "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8")
    t0 = time.perf_counter()
    recognizer = sherpa_onnx.OfflineRecognizer.from_transducer(
        encoder=os.path.join(model_dir, "encoder.int8.onnx"),
        decoder=os.path.join(model_dir, "decoder.int8.onnx"),
        joiner=os.path.join(model_dir, "joiner.int8.onnx"),
        tokens=os.path.join(model_dir, "tokens.txt"),
        num_threads=4,
        model_type="nemo_transducer",
    )
    load_s = time.perf_counter() - t0
    results = {"model": "parakeet-tdt-0.6b-v3-int8 (sherpa-onnx)",
               "load_s": load_s, "rss_mb_after_load": rss_mb(), "takes": {}}

    def decode(path):
        samples = read_wav(path)
        stream = recognizer.create_stream()
        t0 = time.perf_counter()
        stream.accept_waveform(16000, samples)
        recognizer.decode_stream(stream)
        return time.perf_counter() - t0, stream.result.text

    for take in TAKES:  # first pass warms caches; report second pass
        decode(os.path.join(EVAL, "audio", take))
    for take in TAKES:
        lat, text = decode(os.path.join(EVAL, "audio", take))
        results["takes"][take] = {"latency_s": lat, "text": text}
        print(f"parakeet {take}: {lat:.3f}s  {text!r}", flush=True)

    lat, text = decode(os.path.join(EVAL, "audio", "full16k.wav"))
    results["full"] = {"latency_s": lat, "text": text}
    results["rss_mb_peak"] = rss_mb()
    print(f"parakeet full117s: {lat:.2f}s", flush=True)
    return results


def bench_whisper():
    from faster_whisper import WhisperModel
    t0 = time.perf_counter()
    model = WhisperModel("small", device="cpu", compute_type="int8",
                         cpu_threads=4)
    load_s = time.perf_counter() - t0
    results = {"model": "whisper small int8 (faster-whisper, multilingual)",
               "load_s": load_s, "rss_mb_after_load": rss_mb(), "takes": {}}

    def decode(path, **kw):
        t0 = time.perf_counter()
        # numpy input: installed PyAV rejects faster-whisper's file-path kwargs
        segments, _ = model.transcribe(read_wav(path), language="en",
                                       beam_size=1, vad_filter=False, **kw)
        text = " ".join(s.text.strip() for s in segments)
        return time.perf_counter() - t0, text

    for take in TAKES:
        decode(os.path.join(EVAL, "audio", take))
    for take in TAKES:
        lat, text = decode(os.path.join(EVAL, "audio", take))
        results["takes"][take] = {"latency_s": lat, "text": text}
        print(f"whisper {take}: {lat:.3f}s  {text!r}", flush=True)

    lat, text = decode(os.path.join(EVAL, "audio", "full16k.wav"))
    results["full"] = {"latency_s": lat, "text": text}
    results["rss_mb_peak"] = rss_mb()
    print(f"whisper full117s: {lat:.2f}s", flush=True)
    return results


if __name__ == "__main__":
    which = sys.argv[1]
    fn = {"parakeet": bench_parakeet, "whisper": bench_whisper}[which]
    out = fn()
    path = os.path.join(EVAL, "results", f"asr_{which}.json")
    with open(path, "w") as f:
        json.dump(out, f, indent=2)
    print(f"wrote {path}")
