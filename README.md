# la.logos

a local, unlimited dictation tool for windows: hold a key, speak,
release, and lightly cleaned lowercase text lands at the cursor in
whatever app you are using. no word caps and no cloud — audio never
leaves the machine.

**status: brain and shell are built; device proof is owed.** the go
brain serves the dictation command endpoints with resident speech
recognition, cleanup, take history, and the glossary. the wpf shell
owns the caps lock gestures, capture, overlay, and text insertion,
driving the brain over `docs/shell-contract.md`. both halves build
and test in ci on windows; neither has run on the target laptop yet,
so there is no download — build from source below.

## why

commercial dictation tools such as Wispr Flow meter usage by words
per week and run recognition in the cloud. at heavy dictation
volume the free tier lasts minutes, and the audio leaves the
machine. la.logos is the same basic shape — system-wide hold-to-talk
dictation with a cleanup pass — running entirely locally, with no
usage limit.

## how it works

- **shell** (`shell/`, windows, wpf): caps lock gestures — hold to
  talk, tap to toggle, double-tap for actual caps lock, esc cancels —
  with ~500ms pre-roll, a live overlay preview (windowed 12s
  re-decode every ~2s), and text insertion at the cursor via
  clipboard paste with save/restore and a key-injection fallback.
  capture is winmm at 16khz mono, always open into a discarded ring
  buffer so the pre-roll is warm; nothing is stored or sent until a
  take stops. the shell is disposable by design; a future casu-deck
  module drives the same brain endpoints.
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

the shell attaches to a brain already answering on
`http://127.0.0.1:47841`, or spawns `logos-brain.exe` sitting beside
it. settings (brain url, max take, overlay, model dir, python) live
in `%AppData%\la-logos\settings.json`, editable from the tray icon.

publish sizes, measured in ci (windows, net8.0):

- framework-dependent: `logos-shell.exe` 0.21mb; the whole folder
  with `logos-brain.exe` beside it is 8.04mb. needs the .net 8
  desktop runtime installed — check with `dotnet --list-runtimes`
  for `Microsoft.WindowsDesktop.App 8.x`; if it is missing the shell
  will not start, use the self-contained build instead.
- self-contained single-file, compressed: `logos-shell.exe`
  64.78mb, 72.65mb with its native dlls. no runtime needed. the
  size is the .net runtime, same as casu-deck's ~70mb; there is no
  trimming wpf safely, so framework-dependent is the default.

```
dotnet publish shell/Logos.Shell -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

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
for trying a shell without a model. flags: `-addr` (loopback only,
default `127.0.0.1:47841`), `-data`, `-asr-worker`, `-threads`
(default 4).

```
go test ./...
dotnet test shell/Logos.Core.Tests
```

## structure

- `cmd/logos-brain/` — the brain binary.
- `shell/Logos.Shell/` — the wpf shell: caps hook, capture, overlay,
  insertion, tray, settings.
- `shell/Logos.Core/` — pure shell logic: gesture state machine,
  pre-roll/window wav slicing, insertion planner, brain client.
- `shell/Logos.Core.Tests/` — core unit tests.
- `internal/cleanup/` — rules, glossary, divergence check; ported
  from the measured eval code, thresholds unchanged.
- `internal/asr/` — recognizer seam and the resident worker client.
- `internal/store/` — take records, audio retention, glossary file.
- `internal/server/` — command endpoints and registry.
- `asr/parakeet_worker.py` — resident parakeet worker, json lines.
- `docs/shell-contract.md` — what the shell drives: commands, caps
  gestures, overlay shape.
- `spec.md` — design spec: decisions, architecture, v1 scope.
- `research.md` — research on Wispr Flow and the clone plan.
- `eval/` — the evaluation spike: benchmark scripts and reports
  (`report.md`, `lenovo-report.md`) with the measured numbers behind
  the model choices.
