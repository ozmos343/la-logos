#!/usr/bin/env python3
"""la.logos streaming worker: streaming zipformer en 2023-06-26
chunk-16-left-128 int8 via sherpa-onnx online transducer.

true streaming: audio feeds in chunks during the take, partial text
comes back per feed, endpoint detection closes segments at silence.
uppercase, no punctuation (librispeech) -- formatting is the brain's
processor stages. bench eval/streaming-report.md: rtf 0.177 at
1 thread on the capped vm, ~182mb resident beside parakeet.

protocol (json lines, same shape as parakeet_worker.py):
  {"op":"ping"} -> {"ready":true,"load_ms":N}
  {"op":"stream_reset"} -> {"partial":"","segments":[]}
  {"op":"stream_feed","wav":path} ->
      {"partial":"...","segments":["closed",...],"decode_ms":N}
  {"op":"stream_flush"} -> same, tail segment closed
  {"op":"transcribe","wav":path} -> one-shot feed+flush, joined text

usage:
  python streaming_worker.py --model-dir <dir with encoder/decoder/
      joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx + tokens.txt>
      [--threads 1]
"""
import argparse
import array
import json
import os
import sys
import time
import wave


def log(*args):
    print("streaming_worker:", *args, file=sys.stderr, flush=True)


def read_wav(path):
    with wave.open(path) as w:
        if w.getframerate() != 16000 or w.getnchannels() != 1 or w.getsampwidth() != 2:
            raise ValueError(
                "wav must be 16khz mono 16-bit, got %dhz %dch %d-bit"
                % (w.getframerate(), w.getnchannels(), w.getsampwidth() * 8)
            )
        frames = w.readframes(w.getnframes())
    samples = array.array("h")
    samples.frombytes(frames)
    if sys.byteorder == "big":
        samples.byteswap()
    return [s / 32768.0 for s in samples]


def find(md, kind):
    for name in (
        "%s-epoch-99-avg-1-chunk-16-left-128.int8.onnx" % kind,
        "%s.int8.onnx" % kind,
        "%s.onnx" % kind,
    ):
        path = os.path.join(md, name)
        if os.path.exists(path):
            return path
    raise FileNotFoundError("%s model not found in %s" % (kind, md))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model-dir", required=True)
    ap.add_argument("--threads", type=int, default=1)
    args = ap.parse_args()

    import sherpa_onnx

    md = args.model_dir
    t0 = time.perf_counter()
    recognizer = sherpa_onnx.OnlineRecognizer.from_transducer(
        tokens=os.path.join(md, "tokens.txt"),
        encoder=find(md, "encoder"),
        decoder=find(md, "decoder"),
        joiner=find(md, "joiner"),
        num_threads=args.threads,
        sample_rate=16000,
        feature_dim=80,
        enable_endpoint_detection=True,
        rule1_min_trailing_silence=2.4,
        rule2_min_trailing_silence=1.2,
        rule3_min_utterance_length=20.0,
        decoding_method="greedy_search",
    )
    load_ms = int((time.perf_counter() - t0) * 1000)
    log("model loaded in %dms, %d threads" % (load_ms, args.threads))
    stream = recognizer.create_stream()

    def decode_ready():
        while recognizer.is_ready(stream):
            recognizer.decode_stream(stream)

    def feed(samples):
        segments = []
        # 100ms slices so endpoint checks land near silence,
        # same cadence the bench measured.
        step = 1600
        for i in range(0, len(samples), step):
            stream.accept_waveform(16000, samples[i:i + step])
            decode_ready()
            if recognizer.is_endpoint(stream):
                text = recognizer.get_result(stream).strip()
                if text:
                    segments.append(text)
                recognizer.reset(stream)
        return segments, recognizer.get_result(stream).strip()

    def flush():
        segments, _ = feed([0.0] * 8000)  # 0.5s silence tail
        tail = recognizer.get_result(stream).strip()
        if tail:
            segments.append(tail)
        recognizer.reset(stream)
        return segments

    def send(obj):
        sys.stdout.write(json.dumps(obj) + "\n")
        sys.stdout.flush()

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        req_id = 0
        try:
            req = json.loads(line)
            req_id = req.get("id", 0)
            op = req.get("op")
            if op == "ping":
                send({"id": req_id, "ready": True, "load_ms": load_ms})
            elif op == "stream_reset":
                recognizer.reset(stream)
                send({"id": req_id, "partial": "", "segments": []})
            elif op == "stream_feed":
                t0 = time.perf_counter()
                segments, partial = feed(read_wav(req["wav"]))
                send({"id": req_id, "partial": partial,
                      "segments": segments,
                      "decode_ms": int((time.perf_counter() - t0) * 1000)})
            elif op == "stream_flush":
                t0 = time.perf_counter()
                segments = flush()
                send({"id": req_id, "partial": "",
                      "segments": segments,
                      "decode_ms": int((time.perf_counter() - t0) * 1000)})
            elif op == "transcribe":
                t0 = time.perf_counter()
                segments, partial = feed(read_wav(req["wav"]))
                segments += flush()
                if partial and (not segments or segments[-1] != partial):
                    pass  # flush already closed the tail
                send({"id": req_id, "text": " ".join(segments),
                      "decode_ms": int((time.perf_counter() - t0) * 1000)})
            else:
                send({"id": req_id, "error": "unknown op %r" % (op,)})
        except Exception as exc:
            log("request %s failed: %s" % (req_id, exc))
            send({"id": req_id, "error": str(exc)})


if __name__ == "__main__":
    main()
