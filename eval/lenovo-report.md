# la.logos lenovo bench — phase a + b report

run 2026-12-21 evening CST on oz's go, direct ssh (grant route deferred by
oz's ruling 2026-12-18). machine: lenovo, ryzen 5 5500u 6c/12t, ~38gb ram.
all timings below are lenovo timings. raw data: `results/asr_lenovo.json`,
`results/cleanup_lenovo.json`. scripts: `bench_lenovo.py`, `cleanup_eval.py`.

## phase b — parakeet tdt 0.6b v3 int8 (sherpa-onnx 2.0.4)

warm decode, median of 3, november reading slices:

| take | 4 threads | 6 threads |
|------|-----------|-----------|
| 5s   | 0.50s     | 0.55s     |
| 10s  | 0.92–0.95s| 1.02–1.10s|
| 15s  | 1.45–1.51s| 1.55–1.56s|

- realtime factor ~0.10 at 4 threads. 4 threads beats 6 (thermal/smt
  contention); use 4.
- model load 3.7–4.2s — resident model mandatory, as spec assumed.
- rss ~879mb peak after load + 15s decode. fine on 38gb; budget ~0.9gb
  resident for the brain.
- transcripts clean, punctuation/casing built in (lowercase pass is ours).

verdict vs <1s key-release-to-text: met for takes up to ~10s on asr alone
(5s take = 0.5s). a 15s take is ~1.5s asr-only, so <1s end-to-end needs
either shorter-take norms, chunked/streaming decode overlapping capture, or
accepting ~1.5s on long takes. cleanup llm does not fit in the remaining
budget at all (below).

## overlay preview cost (30s simulated take, preview every 1s, 26 previews)

| shape          | 4 threads total | last preview | 6 threads total |
|----------------|-----------------|--------------|-----------------|
| naive prefix   | 46.5s cpu       | 3.22s        | 48.8s           |
| windowed 12s   | 26.9s cpu       | 1.15s        | 29.5s           |

windowed wins as predicted, but even windowed is ~1.15s per preview at
steady state — a 1s-cadence preview saturates >1 core continuously and
lags. shape that fits: windowed 12s re-decode at reduced cadence (every
2s, or on pause/vad boundary), preview text treated as provisional. naive
full-prefix is out, confirmed on real hardware.

## phase a — ollama cleanup (delete-only prompt, 8 synthetic + 2 extra)

chat endpoint, temperature 0, warm:

| model      | latency median (min–max) | divergence pass | behavior |
|------------|--------------------------|-----------------|----------|
| lfm2       | 3.16s (2.54–5.43)        | 3/10            | edits, but over-deletes/summarizes; divergence check caught 7/10 and fell back to rules-only |
| liquid-lfm | 3.68s (3.04–6.62)        | 10/10           | near copy-through on chat endpoint; passes divergence by barely editing — filler and self-corrections mostly survive |

generate endpoint probe (2 cases): both ~1.9–2.4s, edits better
(liquid-lfm resolved "meet at 5, actually 6, no wait 6:30" correctly;
lfm2 mangled numbers to words). think=false changed nothing.

verdict: no resident ollama model fits the <1s budget — best case ~2s
generate, ~3s+ chat, before asr time. cleanup model pick: none for the
synchronous path. v1 ships rules-only cleanup (lowercase, glossary,
punctuation — measured good in vm spike) with the llm pass optional/async:
long takes, or post-insert refinement, liquid-lfm via generate endpoint if
used (best adherence when it does edit). divergence thresholds
(inserted ≤ max(1, 5%), dropped content ≤ max(5, 35%), post-rules) held up
against real model output: lfm2's wanderings were caught, liquid-lfm's
timidity passed harmlessly. keep thresholds.

## settled / still open

- asr: parakeet tdt 0.6b v3 int8, 4 threads, resident. settled.
- <1s target: met ≤10s takes asr-only; long takes need streaming/chunked
  decode or a relaxed budget. design call for build.
- overlay: windowed 12s, reduced cadence. settled shape.
- cleanup: rules-only synchronous; llm optional async (liquid-lfm/generate
  candidate). settled for v1.
- divergence thresholds: keep as spec'd. settled.
- still open: jargon dictation sample from oz (parakeet no-prompt-biasing
  vs glossary post-correction on real mangling), shell publish size.
