# la.logos — spec v0.1

name: la.logos (oz, 2026-12-17 16:19 CST, from his list: la.voce, la.mund, la.spreek,
la.prat, la.steno, la.logia, la.logos). standalone v1 is la.logos; deck module is la.logos.
same name both lives, no rename at port time.

drafted 2026-12-17 from oz/tacitus discussion. research + decision log: `research.md`.
status: building. open questions settled by the lenovo bench (below); oz said
make it happen 2026-12-24. slice 1 (the go brain) is built and vm-tested.
slice 2 (the wpf shell against `docs/shell-contract.md`: caps gestures,
winmm capture with pre-roll, overlay preview, paste insertion, tray +
settings, brain attach-or-spawn) is built and ci-tested on windows.
still owed: device proof on the lenovo (gesture feel, insertion in real
apps, first real decode), oz's jargon dictation sample.

## what this is

a local, unlimited, system-wide dictation tool for the lenovo/windows: hold a key, speak,
release, light-touch cleaned text lands at the cursor in any app. inspired by wispr flow,
built because wispr's metered words-per-week model is unacceptable at oz's dictation volume
and its engine is cloud/proprietary.

v1 is the simple clone. the stateful/context-aware layer (content vs aside vs command,
"scratch that" scope, speaker awareness, verbatim mode — oz's 2026-12-01 spec) is roadmap
for this same project, not a separate one. v1 must keep clean seams for it.

ultimate home will probably be casu-deck as a `la.<something>` module. sequencing: standalone
v1 first, port into deck later. portable parts (asr choice, cleanup brain as its own local
service, take records, glossary) are designed deck-shaped from the start so the port is a
move, not a rewrite. the standalone shell is disposable.

phone is later. phone dictation is a keyboard-replacement problem, a second product.

## decisions (oz, 2026-12-17)

- platform: lenovo/windows first, phone later.
- cleanup: light-touch by default — filler out, punctuation in, self-corrections resolved,
  glossary terms fixed, wording and register stay oz's. no wispr-style polish toward generic
  professional prose.
- casing: lowercase everything, no exceptions — proper nouns and acronyms included.
  deterministic final pass, guaranteed regardless of upstream models. raw transcript keeps
  original casing.
- cleanup engine: hybrid. deterministic rules own casing, glossary substitution, punctuation
  normalization. a small local llm only judges filler and self-corrections. a divergence
  check falls back to rules-only output if the model wanders too far from the raw.
- take control: hold-to-talk by default, toggle also supported.
- insertion shape: batch — process on release, insert once — with a live overlay preview
  while talking. nothing touches the target app until release.
- retention: text + metadata kept forever, audio kept 7 days rolling with per-take pin to
  keep longer (oz, 2026-12-17 16:21 CST). all local.
- glossary: seeded + manual + learns from corrections. corrections become proposed
  additions oz approves, never silent writes.
- integration: standalone v1, port into casu-deck later (probably; oz's qualifier kept).
- shell: our own shell from the start. no handy fork, no handy probe.
- stack (oz, 2026-12-17 16:21 CST): go brain + wpf shell, deck-shaped. a rust brain is a
  someday option if it ends up faster; the brain is a sidecar behind command endpoints, so
  swapping its implementation language doesn't touch the shell or the registry.
- command model (oz, 2026-12-17 16:12 CST): decouple keybinds from everything else —
  keybinds are a map to command endpoints. dictation adds commands to the registry, exposed
  to the keybind map and palette like everything else; the commands drive the dictation
  sidecar brain. verified against deck code: the registry already exists (pure data,
  keybinds/palette/settings/cheatsheet are views of it), dispatch is a shell switch keyed
  by action. hold-to-talk resolution (oz, 2026-12-17 16:13 CST): start and stop dictation
  are commands; hold-to-speak is just button-pressed and button-released commands — the
  keybind layer maps press edge -> dictation.start, release edge -> dictation.stop. toggle
  is the same pair driven by alternating presses. no special lifecycle machinery in the
  command model; edges are binds. standalone shell implements the same registry shape
  so the deck port is registration, not rewiring.

## architecture

three layers, same as research.md, with layer 3 as roadmap:

1. capture + insertion (shell, disposable)
   - global hotkey; hold-to-talk default, toggle supported. tap-vs-hold on one key
     (short tap = toggle take, press-and-hold = push-to-talk) is a proposal to evaluate,
     not decided.
   - pre-roll buffer (~500ms) so the first word isn't clipped.
   - live overlay preview: partial transcript + level meter + unmistakable recording
     indicator. esc cancels and discards. generous max-take cap stops rather than records
     forever.
   - insertion: clipboard paste with clipboard save/restore, key-injection fallback per app.
     insertion failure must be loud and recoverable (text stays available), never silent loss.
   - hotkey must live peacefully next to casu-deck binds (double-alt prompt, ctrl+alt+win
     semantic layer) even while standalone, so the deck port forces no relearn.

2. asr + cleanup (the brain, portable, own local service)
   - local asr, resident model, never loaded per take. parakeet tdt 0.6b v3 int8
     via sherpa-onnx on the lenovo cpu (ryzen 5 5500u, 40gb ram, no discrete gpu),
     settled by bench. runs as a python worker process the brain launches
     (`asr/parakeet_worker.py`, json lines), not sherpa-onnx go bindings: the
     bindings are cgo and would tie the brain's windows build to a C toolchain
     and per-platform shared libraries; the python package is the measured
     shape. recognizer sits behind an interface in the brain, swappable.
     whisper small.en is the fallback. model choice gets settled by a hands-on eval on oz's
     real speech and vocabulary, not by spec fiat.
   - known parakeet weakness: no prompt/glossary biasing. jargon is fixed post-asr:
     rules substitution + glossary in the cleanup model's context.
   - cleanup pipeline: raw -> glossary/rules -> llm filler/self-correction judgment ->
     divergence check (fallback: rules-only) -> deterministic lowercase -> insert.
   - latency target: key-release to inserted text under ~1s for a short take.
   - raw transcript always kept alongside cleaned. cleanup is a view, not a replacement.

3. state (roadmap, oz's layer)
   - utterance classification: content / aside / command / correction / reaction / self-talk.
   - "scratch that" operates on scope, not transcribed. side log: nothing deleted silently,
     dropped segments restorable, straight transcript always viewable.
   - speaker awareness: voiceprint gate so other voices in the room don't enter the text.
   - modes: verbatim, cleaned (default), command. gibberish/phoneme engine (bacalima) as a
     later mode on the same capture layer.
   - destination context: which app/field, deck prompt window as a first-class destination.

## data

- every take is a structured record: audio ref, raw transcript, cleaned text, timestamp,
  target app, mode, cleanup path taken (llm vs fallback), glossary version.
- text + metadata: kept forever, local, searchable.
- audio: 7-day rolling retention, per-take pin keeps it longer, then deleted.
- glossary: plain inspectable file, seeded from oz's projects/people/vocabulary, hand-editable.
  correction-derived additions are proposals oz approves.
- nothing leaves the machine. no cloud asr, no cloud cleanup, no telemetry.

## v1 scope

in: hotkey capture (hold + toggle), overlay preview, local asr, hybrid light-touch cleanup,
lowercase output, paste insertion with fallback, take history (text), seeded glossary,
esc-cancel, recording indicator.

out: state layer, speaker awareness, phone, per-app styles, snippets, verbatim/command modes
beyond what falls out naturally, casu-deck integration, streaming insertion into apps.

## open questions

- the actual hotkey: caps lock (oz, 2026-12-17 16:14 CST: almost never uses caps lock for
  caps). gesture map, revised by oz 16:16 CST superseding the 16:15/16:16 version:
  hold caps = push-to-talk (press -> start, release -> stop); single tap caps = toggle
  dictation; double-tap caps = toggle caps. gesture disambiguation (oz, 16:17 CST):
  single tap fires instantly — capture starts immediately — but the overlay delays 350ms
  before showing, until it's certain the tap was single. a second tap inside the window
  cancels the just-started take and toggles caps instead; the overlay never appeared, so
  there's no flicker and no fragment. hold never flips caps state; the hook swallows caps
  presses so no gesture leaks a caps toggle except the deliberate double-tap.
- shell size: settled 2026-12-25, measured in ci. framework-dependent
  `logos-shell.exe` is 0.21mb (8.04mb folder with the brain beside it) and
  needs the .net 8 desktop runtime present; self-contained single-file
  compressed is 64.78mb (72.65mb with native dlls), no runtime needed —
  the casu-deck ~70mb shape, because it is the .net runtime. trimming wpf
  is not safely supported (reflection/xaml), don't. framework-dependent
  is the default; runtime presence on the lenovo is a device check.
- asr model: settled 2026-12-21 lenovo bench (eval/lenovo-report.md). parakeet tdt 0.6b
  v3 int8 via sherpa-onnx, 4 threads (beats 6), resident (~879mb rss, load ~3.7s).
  warm decode: 5s take 0.50s, 10s ~0.92s, 15s ~1.45s. <1s key-release-to-text met for
  takes ≤10s asr-only; long takes need chunked/streaming decode or relaxed budget.
- cleanup model: settled for v1. no resident ollama model fits <1s (lfm2/liquid-lfm
  ~2s generate, ~3s+ chat on lenovo; lfm2 over-deletes, liquid-lfm copy-through on chat,
  better via generate). v1 synchronous cleanup is rules-only; llm pass optional/async
  (liquid-lfm via generate endpoint is the candidate).
- overlay preview: settled shape. windowed 12s re-decode at reduced cadence (every ~2s
  or vad pause); naive full-prefix out (46.5s cpu vs 26.9s windowed over 26 previews,
  lenovo). preview text provisional.
- divergence-check threshold: settled. inserted ≤ max(1, 5%), dropped content
  ≤ max(5, 35%), post-rules — held against real lfm2/liquid-lfm output 2026-12-21.
- jargon sample from oz still owed (parakeet no-prompt-biasing vs glossary
  post-correction on real mangling).
