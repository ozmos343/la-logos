#!/usr/bin/env python3
"""la.logos phoneme-model bench: zipa-small-crctc-500k int8 (sherpa-onnx
offline zipformer ctc) as a candidate second resident model beside
parakeet, for a live ipa overlay toy.

measures per thread count: model load time, rss after load and peak,
decode latency (median of repeats, warm) and rtf for fixed windows
sliced from one 16khz mono wav, plus the ipa text each window decodes
to. each thread count runs in a fresh subprocess so rss numbers are
not polluted by the previous recognizer.

inputs are not in the repo. fetch the model (70.7mb) and tokens:

  curl -LO https://huggingface.co/anyspeech/zipa-small-crctc-500k/resolve/main/model.int8.onnx
  curl -LO https://huggingface.co/anyspeech/zipa-small-crctc-500k/resolve/main/tokens.txt
  pip install sherpa-onnx   # 2.0.4 measured

speech: any 16khz mono wav; convert with
  ffmpeg -i in.wav -ar 16000 -ac 1 speech16k.wav

run:
  python3 eval/bench_phoneme.py --model model.int8.onnx \
      --tokens tokens.txt --wav speech16k.wav

windows default to the parakeet eval slices (5s@5, 10s@20) plus a
12s window at 45s, matching the overlay's 12s re-decode window.
override with --windows len@start,len@start,...
"""
import argparse
import json
import os
import resource
import statistics
import subprocess
import sys
import time
import wave

import numpy as np


def rss_mb():
    """current resident set from /proc, mb."""
    with open("/proc/self/status") as f:
        for line in f:
            if line.startswith("VmRSS:"):
                return int(line.split()[1]) / 1024
    return 0.0


def peak_rss_mb():
    return resource.getrusage(resource.RUSAGE_SELF).ru_maxrss / 1024


def read_wav(path):
    with wave.open(path) as w:
        assert w.getframerate() == 16000 and w.getnchannels() == 1, \
            "need 16khz mono wav (ffmpeg -ar 16000 -ac 1)"
        frames = w.readframes(w.getnframes())
    return np.frombuffer(frames, dtype=np.int16).astype(np.float32) / 32768.0


def parse_windows(spec):
    windows = []
    for part in spec.split(","):
        length, start = part.split("@")
        windows.append((float(length), float(start)))
    return windows


def worker(args):
    """one thread count, fresh process: load, warm, time, print json."""
    import sherpa_onnx

    samples = read_wav(args.wav)
    windows = parse_windows(args.windows)
    rss_before = rss_mb()

    t0 = time.perf_counter()
    recognizer = sherpa_onnx.OfflineRecognizer.from_zipformer_ctc(
        model=args.model,
        tokens=args.tokens,
        num_threads=args.threads,
    )
    load_s = time.perf_counter() - t0
    rss_after_load = rss_mb()

    def decode(length_s, start_s):
        seg = samples[int(start_s * 16000):int((start_s + length_s) * 16000)]
        stream = recognizer.create_stream()
        t0 = time.perf_counter()
        stream.accept_waveform(16000, seg)
        recognizer.decode_stream(stream)
        return time.perf_counter() - t0, stream.result.text

    results = {}
    for length_s, start_s in windows:
        decode(length_s, start_s)  # warmup, unreported
        latencies, text = [], ""
        for _ in range(args.repeats):
            lat, text = decode(length_s, start_s)
            latencies.append(lat)
        median = statistics.median(latencies)
        results[f"{length_s:g}s@{start_s:g}"] = {
            "window_s": length_s,
            "latency_s_median": median,
            "latencies_s": latencies,
            "rtf": median / length_s,
            "ipa": text,
        }

    print(json.dumps({
        "threads": args.threads,
        "load_s": load_s,
        "rss_mb_before_load": rss_before,
        "rss_mb_after_load": rss_after_load,
        "rss_mb_peak": peak_rss_mb(),
        "windows": results,
    }))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--model", required=True)
    p.add_argument("--tokens", required=True)
    p.add_argument("--wav", required=True)
    p.add_argument("--windows", default="5@5,10@20,12@45")
    p.add_argument("--threads", default="2,4")
    p.add_argument("--repeats", type=int, default=3)
    p.add_argument("--out", help="also write json results here")
    p.add_argument("--worker-threads", type=int,
                   help=argparse.SUPPRESS)  # subprocess mode
    args = p.parse_args()

    if args.worker_threads:
        args.threads = args.worker_threads
        worker(args)
        return

    report = {
        "model": os.path.abspath(args.model),
        "model_bytes": os.path.getsize(args.model),
        "tokens_bytes": os.path.getsize(args.tokens),
        "wav": os.path.abspath(args.wav),
        "runs": [],
    }
    for threads in [int(t) for t in args.threads.split(",")]:
        cmd = [sys.executable, os.path.abspath(__file__),
               "--model", args.model, "--tokens", args.tokens,
               "--wav", args.wav, "--windows", args.windows,
               "--repeats", str(args.repeats),
               "--worker-threads", str(threads)]
        out = subprocess.run(cmd, capture_output=True, text=True, check=True)
        run = json.loads(out.stdout.strip().splitlines()[-1])
        report["runs"].append(run)
        print(f"threads={threads} load={run['load_s']:.2f}s "
              f"rss_after_load={run['rss_mb_after_load']:.0f}mb "
              f"rss_peak={run['rss_mb_peak']:.0f}mb")
        for name, w in run["windows"].items():
            print(f"  {name}: {w['latency_s_median']:.3f}s "
                  f"rtf={w['rtf']:.3f}  {w['ipa']!r}")

    if args.out:
        with open(args.out, "w") as f:
            json.dump(report, f, indent=2, ensure_ascii=False)
        print(f"wrote {args.out}")


if __name__ == "__main__":
    main()
