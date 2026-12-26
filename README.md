# la.logos

a local, unlimited dictation tool for windows: hold a key, speak,
release, and lightly cleaned lowercase text lands at the cursor in
whatever app you are using. no word caps and no cloud — audio never
leaves the machine.

**status: brain built and decode-verified on the target laptop;
casu-deck module is the surface, device proof owed.** la.logos is an
injectable casu-deck module with a declared dependency: the go brain
sidecar serves the dictation command endpoints with resident speech
recognition, cleanup, take history, and the glossary, and the module
owns the caps lock gestures, capture, overlay, and text insertion,
driving the brain over `docs/module-contract.md`. both halves build
and test in ci on windows. there is no standalone download — the
module installs through the deck's module channel once that channel
exists deck-side.

## why

commercial dictation tools such as Wispr Flow meter usage by words
per week and run recognition in the cloud. at heavy dictation
volume the free tier lasts minutes, and the audio leaves the
machine. la.logos is the same basic shape — system-wide hold-to-talk
dictation with a cleanup pass — running entirely locally, with no
usage limit.

## how it works

- **module** (`module/la.logos`, casu-deck): caps lock gestures — hold
  to talk, tap to toggle, double-tap for actual caps lock, esc
  cancels — with ~500ms pre-roll, a live overlay preview (windowed
  12s re-decode every ~2s), and text insertion at the cursor via
  clipboard paste with save/restore and a key-injection fallback.
  capture is winmm at 16khz mono, always open into a discarded ring
  buffer so the pre-roll is warm; nothing is stored or sent until a
  take stops. settings are declared rows in deck options; brain
  health rides the bar chip and toasts.
- **brain** (`cmd/logos-brain`, go, loopback only): dictation as
  commands in a registry — press edge is `dictation.start`, release
  edge is `dictation.stop` — plus preview, take history, and glossary
  endpoints.
- **recognition**: parakeet tdt 0.6b v3 int8 via sherpa-onnx, kept
  resident in a python worker process the brain launches
  (`asr/parakeet_worker.py`). benchmarking on the target laptop
  showed roughly 0.5s to transcribe a 5-second take and about 0.9s
  for 10 seconds, using 4 threads and ~0.9gb of ram.
- **cleanup**: light-touch. the synchronous path is deterministic
  rules only — punctuation, glossary terms fixed, everything
  lowercased — because no local language model tested was fast
  enough to run before insertion. an optional model pass for filler
  and self-corrections sits behind a divergence check that falls
  back to rules-only if the model wanders. the raw transcript is
  always kept alongside the cleaned text.
- **data**: every take is a local record under `~/.la-logos` (raw +
  cleaned text, timestamp, target app, cleanup path); text is kept,
  audio is kept on a rolling 7-day basis unless pinned. glossary
  corrections become proposals that get approved, never silent
  writes. nothing is uploaded, no telemetry.

## run it

the module declares the brain as a dependency (deck contract 16):
the host starts it before the module activates, restarts it on crash
while the module runs, and kills it on unload. the module never
spawns or kills it. caps edges arrive as a la.keys hold bind
(`hold-capslock`, seeded into `[keys]` on first activate). settings
(brain url, max take, overlay, model dir, python) are declared rows
in deck options, section `logos`; model dir and python reach the
brain as ini arg placeholders at every restart. updates pull
through the module channel: ci publishes the rolling
`module-la.logos` release (channel manifest + artifact zip), and
the deck merges it over the snapshot like every other module.

```
dotnet publish module/la.logos -c Release
```

publish emits `CasuDeck.LaLogos.dll` + `Logos.Core.dll` +
`module.json` (contract 16, brain dependency declared with its
sha256). the module is a dll riding the deck host's runtime, like
every other deck module; there is no standalone exe.

## run the brain alone

```
go build -o logos-brain ./cmd/logos-brain
./logos-brain -model-dir /path/to/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8
```

the worker needs `sherpa-onnx` in the python named by `-python`
(default `python3`) and the model directory from the sherpa-onnx
asr-models release. without `-model-dir` the brain still serves
cleanup, takes, and glossary, and dictation stops fail loudly with
the audio kept. `-fake-asr "some text"` scripts every transcript,
for trying the module without a model. flags: `-addr` (loopback only,
default `127.0.0.1:47841`), `-data`, `-asr-worker`, `-threads`
(default 4).

```
go test ./...
dotnet test shell/Logos.Core.Tests
```

## structure

- `cmd/logos-brain/` — the brain binary.
- `module/la.logos/` — the casu-deck module: caps hook, capture,
  overlay, insertion, brain dependency declaration.
- `module/CasuDeck.Contracts.Reference/` — compile-only contracts
  subset for building outside the deck repo; never shipped.
- `shell/Logos.Core/` — pure logic shared by module and retired
  shell: gesture state machine, pre-roll/window wav slicing,
  insertion planner, brain client.
- `shell/Logos.Shell/` — retired standalone shell, reference only.
- `shell/Logos.Core.Tests/` — core unit tests.
- `internal/cleanup/` — rules, glossary, divergence check; ported
  from the measured eval code, thresholds unchanged.
- `internal/asr/` — recognizer seam and the resident worker client.
- `internal/store/` — take records, audio retention, glossary file.
- `internal/server/` — command endpoints and registry.
- `asr/parakeet_worker.py` — resident parakeet worker, json lines.
- `docs/module-contract.md` — module + brain dependency contract:
  commands, caps gestures, overlay shape, lifecycle.
- `docs/provenance.md` — rulings and superseded shapes.
- `spec.md` — design spec: decisions, architecture, v1 scope.
- `research.md` — research on Wispr Flow and the clone plan.
- `eval/` — the evaluation spike: benchmark scripts and reports
  (`report.md`, `lenovo-report.md`) with the measured numbers behind
  the model choices.
