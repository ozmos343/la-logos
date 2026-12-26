#!/usr/bin/env python3
"""la.logos phoneme worker: zipa-small-crctc-500k int8 via sherpa-onnx.

same json-lines protocol as parakeet_worker.py; output text is a
continuous ipa phoneme stream (no word boundaries, no stress marks --
measured eval/phoneme-report.md). resident beside parakeet, 2 threads
to start (bench: 12s window ~1.5s on the slow vm, est 0.2-0.4s lenovo).

usage:
  python zipa_worker.py --model-dir <dir with model.int8.onnx + tokens.txt>
                        [--threads 2]
"""
import argparse
import array
import json
import os
import sys
import time
import wave

MIN_SAMPLES = 4000


def log(*args):
    print("zipa_worker:", *args, file=sys.stderr, flush=True)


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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model-dir", required=True)
    ap.add_argument("--threads", type=int, default=2)
    args = ap.parse_args()

    import sherpa_onnx

    md = args.model_dir
    model = os.path.join(md, "model.int8.onnx")
    if not os.path.exists(model):
        model = os.path.join(md, "model.onnx")
    t0 = time.perf_counter()
    recognizer = sherpa_onnx.OfflineRecognizer.from_zipformer_ctc(
        model=model,
        tokens=os.path.join(md, "tokens.txt"),
        num_threads=args.threads,
    )
    load_ms = int((time.perf_counter() - t0) * 1000)
    log("model loaded in %dms, %d threads" % (load_ms, args.threads))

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
            elif op == "transcribe":
                samples = read_wav(req["wav"])
                if len(samples) < MIN_SAMPLES:
                    send({"id": req_id, "error": "empty_take",
                          "code": "empty_take"})
                    continue
                stream = recognizer.create_stream()
                t0 = time.perf_counter()
                stream.accept_waveform(16000, samples)
                recognizer.decode_stream(stream)
                decode_ms = int((time.perf_counter() - t0) * 1000)
                send({"id": req_id, "text": stream.result.text,
                      "decode_ms": decode_ms})
            else:
                send({"id": req_id, "error": "unknown op %r" % (op,)})
        except Exception as exc:
            log("request %s failed: %s" % (req_id, exc))
            send({"id": req_id, "error": str(exc)})


if __name__ == "__main__":
    main()
