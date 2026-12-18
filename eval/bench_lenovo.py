#!/usr/bin/env python3
"""phase b: parakeet latency/overlay on lenovo (windows)."""
import ctypes, json, os, sys, time, wave
import numpy as np
import sherpa_onnx

TAKES = ["take_5s_5s.wav", "take_20s_10s.wav", "take_45s_15s.wav",
         "take_70s_10s.wav", "take_95s_15s.wav"]

def rss_mb():
    class PMC(ctypes.Structure):
        _fields_ = [("cb", ctypes.c_ulong), ("PageFaultCount", ctypes.c_ulong),
                    ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                    ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t), ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                    ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t)]
    pmc = PMC(); pmc.cb = ctypes.sizeof(pmc)
    ctypes.windll.psapi.GetProcessMemoryInfo(
        ctypes.windll.kernel32.GetCurrentProcess(), ctypes.byref(pmc), pmc.cb)
    return pmc.WorkingSetSize / 1048576, pmc.PeakWorkingSetSize / 1048576

def read_wav(path):
    with wave.open(path) as w:
        return np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16).astype(np.float32) / 32768.0

def make(threads):
    md = os.path.join("models", "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8")
    t0 = time.perf_counter()
    rec = sherpa_onnx.OfflineRecognizer.from_transducer(
        encoder=os.path.join(md, "encoder.int8.onnx"),
        decoder=os.path.join(md, "decoder.int8.onnx"),
        joiner=os.path.join(md, "joiner.int8.onnx"),
        tokens=os.path.join(md, "tokens.txt"),
        num_threads=threads, model_type="nemo_transducer")
    return rec, time.perf_counter() - t0

def decode(rec, samples):
    s = rec.create_stream(); t0 = time.perf_counter()
    s.accept_waveform(16000, samples); rec.decode_stream(s)
    return time.perf_counter() - t0, s.result.text

out = {}
for threads in [int(x) for x in sys.argv[1:]] or [6]:
    rec, load = make(threads)
    r = {"load_s": load, "rss_mb_after_load": rss_mb()[0], "takes": {}}
    for take in TAKES: decode(rec, read_wav(os.path.join("audio", take)))
    for take in TAKES:
        lats = [decode(rec, read_wav(os.path.join("audio", take))) for _ in range(3)]
        r["takes"][take] = {"latency_s_median": sorted(x[0] for x in lats)[1],
                            "latencies": [x[0] for x in lats], "text": lats[0][1]}
        print(f"t={threads} {take}: median {r['takes'][take]['latency_s_median']:.3f}s", flush=True)
    # overlay: simulate 30s take, preview every 1s. naive = decode whole prefix;
    # windowed = decode last 12s only. use full16k first 30s.
    full = read_wav(os.path.join("audio", "full16k.wav"))[:30*16000]
    for mode in ("naive_prefix", "windowed_12s"):
        total, per = 0.0, []
        for sec in range(5, 31):
            seg = full[:sec*16000] if mode == "naive_prefix" else full[max(0, sec-12)*16000:sec*16000]
            lat, _ = decode(rec, seg); total += lat; per.append(round(lat, 3))
        r[mode] = {"total_cpu_s_over_26_previews": total, "per_preview_s": per}
        print(f"t={threads} overlay {mode}: total {total:.2f}s last {per[-1]}s", flush=True)
    r["rss_mb_peak"] = rss_mb()[1]
    out[str(threads)] = r
    del rec
json.dump(out, open("asr_lenovo.json", "w"), indent=2)
print("wrote asr_lenovo.json")
