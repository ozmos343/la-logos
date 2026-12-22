# la.logos

a planned local, unlimited dictation tool for Windows: hold a key,
speak, release, and lightly cleaned lowercase text lands at the
cursor in whatever app you are using. no word caps and no cloud —
audio never leaves the machine.

**status: spec and evaluation only.** this repo currently contains
the design spec, the research behind it, and speech-recognition /
text-cleanup benchmark results. there is no runnable app here yet;
the design below is what is planned, not what you can download.

## why

commercial dictation tools such as Wispr Flow meter usage by words
per week and run recognition in the cloud. at heavy dictation
volume the free tier lasts minutes, and the audio leaves the
machine. la.logos is the same basic shape — system-wide hold-to-talk
dictation with a cleanup pass — running entirely locally, with no
usage limit.

## planned design

- **shell** (Windows, WPF): global hotkey (hold Caps Lock to talk,
  tap to toggle), a live overlay preview while speaking, and text
  insertion at the cursor via clipboard paste with a key-injection
  fallback. the shell is disposable by design.
- **brain** (a local sidecar service, planned in Go): speech
  recognition plus cleanup, behind command endpoints so the shell
  (or a future host app) just sends start/stop commands.
- **recognition**: Parakeet TDT 0.6B v3 (int8, via sherpa-onnx),
  kept resident in memory. benchmarking on the target laptop
  showed roughly 0.5s to transcribe a 5-second take and about 0.9s
  for 10 seconds, using 4 threads and ~0.9 GB of RAM.
- **cleanup**: light-touch. the synchronous path is deterministic
  rules only — punctuation, glossary terms fixed, everything
  lowercased — because no local language model tested was fast
  enough to run before insertion; filler removal and
  self-correction handling would come from an optional model pass
  afterwards. the raw transcript is always kept alongside the
  cleaned text.
- **data**: every take is a local record (raw + cleaned text,
  timestamp, target app); text is kept, audio is kept on a rolling
  7-day basis unless pinned. nothing is uploaded, no telemetry.
- later, possibly: a stateful layer that distinguishes content
  from asides and commands ("scratch that" with scope), and a port
  into casu-deck (the author's Windows companion app) as a module —
  the standalone version comes first.

## structure

- `spec.md` — the design spec: decisions, architecture, v1 scope,
  open questions.
- `research.md` — research on Wispr Flow and the clone plan it led
  to.
- `eval/` — the evaluation spike: benchmark scripts
  (`bench_asr.py`, `bench_lenovo.py`, `cleanup.py`,
  `cleanup_eval.py`), reports (`report.md`, `lenovo-report.md`,
  `lenovo-plan.md`), and raw results in `eval/results/`.

## reading order

start with `spec.md` for what will be built and why, then
`eval/lenovo-report.md` for the measured numbers behind the model
choices. `research.md` is background on the commercial tool that
prompted the project.
