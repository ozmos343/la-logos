#!/usr/bin/env python3
"""la.logos streaming bench: sherpa-onnx streaming zipformer en
2023-06-26 chunk-16-left-128 int8 (online transducer) beside
parakeet, for a dictation-streaming pipeline.

feeds 16khz mono speech in 100ms chunks like a live mic, decodes
whenever the recognizer is ready, and measures: load, rss,
compute rtf (decode wall / audio seconds), first-token audio
latency (how much audio had been fed when text first appeared),
endpoint segments, final text. accuracy proxy: word error vs the
parakeet transcript of the same corpus (eval/results/
asr_parakeet.json full text) -- parakeet is the reference, not
ground truth; read wer as divergence from the shipped dictation
model. no jargon audio exists (oz jargon take was text-scored on
device), so jargon accuracy is unmeasured here and named as such.

fetch model (72.7mb total):
  base=https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-en-2023-06-26/resolve/main
  encoder/decoder/joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx, tokens.txt
  pip install sherpa-onnx  # 2.0.4 measured

run:
  python3 eval/bench_streaming.py --model-dir DIR --wav speech16k.wav \
      --reference eval/results/asr_parakeet.json
"""
import argparse
import json
import os
import re
import resource
import subprocess
import sys
import time
import wave

import numpy as np


def rss_mb():
    with open("/proc/self/status") as f:
        for line in f:
            if line.startswith("VmRSS:"):
                return int(line.split()[1]) / 1024
    return 0.0


def read_wav(path):
    with wave.open(path) as w:
        assert w.getframerate() == 16000 and w.getnchannels() == 1
        frames = w.readframes(w.getnframes())
    return np.frombuffer(frames, dtype=np.int16).astype(np.float32) / 32768.0


def words(text):
    return re.findall(r"[a-z0-9']+", text.lower())


def wer(ref, hyp):
    r, h = words(ref), words(hyp)
    d = list(range(len(h) + 1))
    for i, rw in enumerate(r, 1):
        prev, d[0] = d[0], i
        for j, hw in enumerate(h, 1):
            cur = d[j]
            d[j] = min(d[j] + 1, d[j - 1] + 1, prev + (rw != hw))
            prev = cur
    return d[len(h)] / max(1, len(r)), len(r), len(h)


def worker(args):
    import sherpa_onnx

    d = args.model_dir
    enc = os.path.join(d, "encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx")
    dec = os.path.join(d, "decoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx")
    joi = os.path.join(d, "joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx")
    tok = os.path.join(d, "tokens.txt")
    samples = read_wav(args.wav)
    rss_before = rss_mb()
    t0 = time.perf_counter()
    rec = sherpa_onnx.OnlineRecognizer.from_transducer(
        tokens=tok, encoder=enc, decoder=dec, joiner=joi,
        num_threads=args.threads, sample_rate=16000, feature_dim=80,
        enable_endpoint_detection=True,
        rule1_min_trailing_silence=2.4,
        rule2_min_trailing_silence=1.2,
        rule3_min_utterance_length=20.0,
        decoding_method="greedy_search",
    )
    load_s = time.perf_counter() - t0
    rss_after = rss_mb()

    def run(samples):
        stream = rec.create_stream()
        chunk = int(0.1 * 16000)
        fed = 0
        compute = 0.0
        first_token_audio_s = None
        segments = []
        partials = 0
        last_text = ""
        for i in range(0, len(samples), chunk):
            seg = samples[i:i + chunk]
            stream.accept_waveform(16000, seg)
            fed += len(seg)
            t = time.perf_counter()
            while rec.is_ready(stream):
                rec.decode_stream(stream)
            compute += time.perf_counter() - t
            text = rec.get_result(stream)
            if text and text != last_text:
                partials += 1
                last_text = text
                if first_token_audio_s is None:
                    first_token_audio_s = fed / 16000
            if rec.is_endpoint(stream):
                if text.strip():
                    segments.append(text.strip())
                rec.reset(stream)
                last_text = ""
        # flush tail
        stream.accept_waveform(16000, np.zeros(int(0.5 * 16000), dtype=np.float32))
        t = time.perf_counter()
        while rec.is_ready(stream):
            rec.decode_stream(stream)
        compute += time.perf_counter() - t
        tail = rec.get_result(stream).strip()
        if tail:
            segments.append(tail)
        return {
            "compute_s": compute,
            "audio_s": len(samples) / 16000,
            "rtf": compute / (len(samples) / 16000),
            "first_token_audio_s": first_token_audio_s,
            "partials": partials,
            "segments": segments,
            "text": " ".join(segments),
        }

    run(samples[:16000 * 5])  # warmup
    result = run(samples)
    out = {
        "threads": args.threads,
        "load_s": load_s,
        "rss_mb_before_load": rss_before,
        "rss_mb_after_load": rss_after,
        "rss_mb_peak": resource.getrusage(resource.RUSAGE_SELF).ru_maxrss / 1024,
        **result,
    }
    if args.reference:
        ref = json.load(open(args.reference))["full"]["text"]
        w, nr, nh = wer(ref, result["text"])
        out["wer_vs_parakeet"] = w
        out["ref_words"] = nr
        out["hyp_words"] = nh
    print(json.dumps(out))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--model-dir", required=True)
    p.add_argument("--wav", required=True)
    p.add_argument("--reference")
    p.add_argument("--threads", default="1,2,4")
    p.add_argument("--out")
    p.add_argument("--worker-threads", type=int, help=argparse.SUPPRESS)
    args = p.parse_args()
    if args.worker_threads:
        args.threads = args.worker_threads
        worker(args)
        return
    total = sum(os.path.getsize(os.path.join(args.model_dir, f))
                for f in os.listdir(args.model_dir))
    report = {"model_dir": os.path.abspath(args.model_dir),
              "model_bytes_total": total, "runs": []}
    for threads in [int(t) for t in args.threads.split(",")]:
        cmd = [sys.executable, os.path.abspath(__file__),
               "--model-dir", args.model_dir, "--wav", args.wav,
               "--worker-threads", str(threads)]
        if args.reference:
            cmd += ["--reference", args.reference]
        out = subprocess.run(cmd, capture_output=True, text=True, check=True)
        run = json.loads(out.stdout.strip().splitlines()[-1])
        report["runs"].append(run)
        print(f"threads={threads} load={run['load_s']:.2f}s "
              f"rss={run['rss_mb_after_load']:.0f}mb peak={run['rss_mb_peak']:.0f}mb "
              f"rtf={run['rtf']:.3f} first_token@{run['first_token_audio_s']}s "
              f"segments={len(run['segments'])} partials={run['partials']} "
              f"wer_vs_parakeet={run.get('wer_vs_parakeet', 0):.3f}")
        print(f"  text: {run['text'][:300]!r}")
    if args.out:
        json.dump(report, open(args.out, "w"), indent=2)
        print(f"wrote {args.out}")


if __name__ == "__main__":
    main()
