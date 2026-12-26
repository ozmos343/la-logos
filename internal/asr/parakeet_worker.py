#!/usr/bin/env python3
"""la.logos resident asr worker: parakeet tdt 0.6b v3 int8 via sherpa-onnx.

the brain (go) launches this once and speaks one json object per line on
stdin/stdout:

  {"id":1,"op":"ping"}                          -> {"id":1,"ready":true,"load_ms":3900}
  {"id":2,"op":"transcribe","wav":"/path.wav"}  -> {"id":2,"text":"...","decode_ms":480}
  anything failing                              -> {"id":N,"error":"..."}

model shape is the one measured on the lenovo (eval/lenovo-report.md):
resident, 4 threads, 16khz mono wav in. logs go to stderr.

usage:
  python parakeet_worker.py --model-dir <dir with encoder.int8.onnx etc>
                            [--threads 4]
"""
import argparse
import array
import json
import os
import sys
import time
import wave


# shortest take worth decoding: 0.25s at 16khz. below this the
# pre-encode conv gets zero time frames and onnx raises a raw shape
# error ({0,128}, observed on device 2026-12-26). pre-roll pads every
# real take past this; shorter means capture delivered nothing.
MIN_SAMPLES = 4000


def log(*args):
    print("parakeet_worker:", *args, file=sys.stderr, flush=True)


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
    ap.add_argument("--threads", type=int, default=4)
    args = ap.parse_args()

    import sherpa_onnx

    md = args.model_dir
    t0 = time.perf_counter()
    recognizer = sherpa_onnx.OfflineRecognizer.from_transducer(
        encoder=os.path.join(md, "encoder.int8.onnx"),
        decoder=os.path.join(md, "decoder.int8.onnx"),
        joiner=os.path.join(md, "joiner.int8.onnx"),
        tokens=os.path.join(md, "tokens.txt"),
        num_threads=args.threads,
        model_type="nemo_transducer",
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
                send({"id": req_id, "text": stream.result.text, "decode_ms": decode_ms})
            else:
                send({"id": req_id, "error": "unknown op %r" % (op,)})
        except Exception as exc:  # one bad take must not kill the resident model
            log("request %s failed: %s" % (req_id, exc))
            send({"id": req_id, "error": str(exc)})


if __name__ == "__main__":
    main()
