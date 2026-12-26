# la.logos streaming bench — streaming zipformer en 2023-06-26 int8

run 2026-12-26 ~05:18–05:23 cst. question: can a true streaming
transducer sit resident beside parakeet and emit tokens live, for a
dictation-streaming pipeline (overlay partials live, formatted
insertion on endpoint segment boundaries, optional final replace)?

verdict: **pass.** on this vm — much slower than the lenovo, 1.5 cpu
cap — 1 thread decodes at rtf 0.177, first text after 1.8s of audio
fed (chunk-16 encoder + endpoint rules; that is audio latency, not
compute), resident ~182mb beside parakeet's ~879mb. accuracy is the
trade: ~18% word divergence from parakeet's transcript of the same
corpus, uppercase, no punctuation — formatting is the processor
stages' job, and final-replace exists for when accuracy matters
more than liveness.

## candidate and setup

- `csukuangfj/sherpa-onnx-streaming-zipformer-en-2023-06-26`,
  chunk-16-left-128 int8 encoder/decoder/joiner + tokens.txt,
  72,654,782 bytes total (encoder 71,083,163). apache-2.0,
  librispeech-trained. downloaded to a scratch dir, not in repo.
- sherpa-onnx 2.0.4, python 3.12, same venv as the phoneme bench.
  `OnlineRecognizer.from_transducer`, greedy search, endpoint
  detection rules 2.4/1.2/20s.
- speech: same corpus as parakeet/phoneme evals (oz reading "the
  supposedly secret history of everything, section 1", 117.4s,
  16khz mono), fed in 100ms chunks like a live mic, decode whenever
  ready. method: `eval/bench_streaming.py`, fresh subprocess per
  thread count, 5s warmup.
- accuracy proxy: word error vs the parakeet transcript
  (`eval/results/asr_parakeet.json` full text, 288 words).
  parakeet is the reference, not ground truth — read it as
  divergence from the shipped dictation model. **jargon accuracy
  unmeasured**: no jargon audio exists (oz's jargon take was scored
  as text on device); glossary stages run on segments either way,
  and the device jargon hold is owed.

## results (vm, warm)

| threads | load | rss | rtf | first text | segments | partials | wer vs parakeet |
|---------|------|-----|-----|------------|----------|----------|-----------------|
| 1 | 5.9s | 182mb | 0.177 | 1.8s audio | 7 | 311 | 0.181 |
| 2 | 5.2s | 182mb | 0.625 | 1.8s audio | 7 | 309 | 0.188 |
| 4 | 10.4s | 181mb | 1.234 | 1.8s audio | 7 | 310 | 0.181 |

thread counts above the vm's 1.5 cpu cap measure contention, same
artifact as the zipa bench — 2/4 threads getting slower is the cap,
not a lenovo prediction. default 1 thread: rtf 0.177 on the capped
vm leaves the lenovo (ryzen 5 5500u) ample headroom, and streaming
shares the box with parakeet (4 threads) and zipa (2). device check
owed for 1 vs 2.

## what the text looks like

uppercase, no punctuation, endpoint segments at silence:
"THE SUPPOSEDLY SECRET HISTORY OF EVERYTHING ON BEHOLD A PALE HORSE
PHANTOM CLASSES AND THE GENTIFICATION OF MEANING…" — legible,
occasional librispeech-isms ("DEERCRATIC", "SIP NUMBER",
"GENTIFICATION" for gentrification). numbers spelled out
("NINETEEN NINETY ONE"). the cleanup/glossary/lowercase stages
format segments at insertion; they cannot invent punctuation the
model never emitted beyond rules normalization, so streaming text
reads plainer than parakeet dictation. that is the mode's trade,
named in spec.

## wiring

`asr/streaming_worker.py` (embedded in brain like the other
workers), brain `-streaming-model-dir` / `-streaming-threads 1`,
module settings rows `streaming_model_dir` +
`streaming_final_replace`, keybind command `logos.streaming`.
unavailable until oz sets the dir + downloads the model (72.7mb,
not in artifact): encoder/decoder/joiner
`-epoch-99-avg-1-chunk-16-left-128.int8.onnx` + `tokens.txt` from
the hf repo above into one directory.
