# la.logos — spec v0.1

name: la.logos (oz, 2026-12-17 16:19 CST, from his list: la.voce, la.mund, la.spreek,
la.prat, la.steno, la.logia, la.logos).

drafted 2026-12-17 from oz/tacitus discussion. research + decision log: `research.md`.
module-first redesign ruled by oz 2026-12-25; provenance: `docs/provenance.md`.
status: building. open questions settled by the lenovo bench (below); oz said
make it happen 2026-12-24. slice 1 (the go brain) is built and vm-tested;
first real decode verified on the lenovo 2026-12-25. slice 2 built a
standalone wpf shell, retired by the module-first ruling; its pure logic
(`shell/Logos.Core`) carries into the casu-deck module (`module/la.logos`),
which is the surface now. still owed: device proof on the lenovo (gesture
feel, insertion in real apps), oz's jargon dictation sample.

## what this is

a voice-to-text pipeline host for the lenovo/windows: capture → model →
processors → overlay render + optional insertion. la.logos does not care
what kind of text a pipeline produces or what kind of voice it receives;
it owns the overlay, the capture, sending voice to a model, receiving
text, running it through named processor stages, and rendering the last
stage's output. dictation is one pipeline, not the product: hold a key,
speak, release, light-touch cleaned text lands at the cursor in any app.
inspired by wispr flow, built because wispr's metered words-per-week
model is unacceptable at oz's dictation volume and its engine is
cloud/proprietary.

v1 is the simple clone. the stateful/context-aware layer (content vs aside vs command,
"scratch that" scope, speaker awareness, verbatim mode — oz's 2026-12-01 spec) is roadmap
for this same project, not a separate one. v1 must keep clean seams for it.

home is casu-deck, as an injectable `la.logos` module from day one — the same
shape as every other deck module, not a standalone shell that ports later.
the module declares the brain as a dependency: the host starts the sidecar
when the module loads, restarts it if it goes down while the module runs,
and kills it when the module unloads. daemon/shell split, like the deck
itself. updates pull through the module channel; installing own software
never needs an ssh grant. host dependency supervision landed deck-side
(contract 16, 2026-12-25); the module declares the brain and never
spawns or kills it. shape in `docs/module-contract.md`.

phone is later. phone dictation is a keyboard-replacement problem, a second product.

## pipelines

a pipeline is a definition: a model plus an ordered list of named
processor stages (text-in/text-out) plus a sink. the brain's endpoints
are pipeline definitions, not dictation endpoints; processors are named
stages the registry can enumerate; the overlay renders whatever the
last stage emits; insertion is optional per pipeline. a keybind selects
a pipeline, not just start/stop — press/release/esc/enter gestures drive
whichever pipeline the bind names.

- dictation (default, built): parakeet → cleanup (glossary/rules,
  divergence check, deterministic lowercase) → overlay preview +
  insert at cursor on release.
- streaming (built 2026-12-26, bench passed
  `eval/streaming-report.md`): streaming zipformer transducer →
  cleanup/glossary/lowercase → overlay partials live, formatted
  segments insert at endpoint (silence) boundaries as they close.
  keybind `logos.streaming`, model dir `[logos]
  streaming_model_dir`. trade named: ~18% word divergence from
  parakeet, uppercase/no-punctuation raw, numbers spelled out;
  formatting stages run per segment with partial context.
  `[logos] streaming_final_replace` (default off): on release,
  swap the streamed insertion span for parakeet's full-take
  decode. audio feeds in delta chunks during the take
  (`streaming.feed`); dictation pipeline unchanged.
- phoneme toy (first alternate, proves the model): phoneme recognizer →
  ipa → overlay preview + insert at cursor on release, like regular
  transcription (oz 2026-12-26). live phoneme stream as oz speaks,
  bacalima-shaped but realtime. pure toy; bench passed
  (`eval/phoneme-report.md`). pipeline host built 2026-12-26:
  registry, stages, per-pipeline commands, take stage outputs;
  phoneme/ipa-words wired via `[logos] phoneme_model_dir`.
- ipa→words (alternate): phoneme model → ipa → nearest-english-words
  processor → overlay preview + insert at cursor on release. the
  madness is the point; no accuracy claim.
- caps gesture is scoped to the caps bind (dictation pipeline):
  double-tap caps cancels the take and flips caps; double-tap on any
  other pipeline bind (f9 phoneme) cancels its take and never touches
  caps (oz device defect 2026-12-26).
- processors compose freely: any stage's text output is the next
  stage's input, stages are swappable without touching capture or
  overlay, models swap by task behind the recognizer interface.
- take records carry the pipeline id and per-stage outputs; retention
  rules below apply per pipeline.
- brain control messages (oz 2026-12-26): `POST /control`
  load/unload/enable/disable pipelines and models at runtime, no
  brain restart. a model dir set in settings sends load and the
  pipeline becomes available live; clearing it unloads; enable/
  disable gates starts without unloading the model. failed load
  leaves prior state untouched; load/unload under a running take
  on that model refuses. module syncs model dirs on activate and
  on settings change.
- failed pipeline start resets gesture/session state (oz
  2026-12-26): a start failure on any pipeline aborts the take
  state (key still down: release swallowed; toggle: idle) so the
  next press — caps dictation included — starts clean instead of
  stopping the dead take.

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
  while talking. nothing touches the target app until release. chunked final decode is an
  option (`[logos] chunked_decode`, default off, oz 2026-12-26): the take splits at silence
  boundaries, segments decode in order and insert as each lands, instead of one block after
  the full decode. parakeet offline decode does not stream tokens; silence seams are the
  streaming shape. take record is the joined text either way.
- retention: text + metadata kept forever, audio kept 7 days rolling with per-take pin to
  keep longer (oz, 2026-12-17 16:21 CST). all local.
- glossary: seeded + manual + learns from corrections. corrections become proposed
  additions oz approves, never silent writes.
- integration: casu-deck module, injectable from day one, brain as declared
  dependency with host-owned lifecycle (start on load, restart on crash while
  running, kill on unload).
- surface: our own module from the start. no handy fork, no handy probe.
- stack (oz, 2026-12-17 16:21 CST): go brain + wpf module. a rust brain is a
  someday option if it ends up faster; the brain is a sidecar behind command endpoints, so
  swapping its implementation language doesn't touch the module or the registry.
- command model (oz, 2026-12-17 16:12 CST): decouple keybinds from everything else —
  keybinds are a map to command endpoints. dictation adds commands to the registry, exposed
  to the keybind map and palette like everything else; the commands drive the dictation
  sidecar brain. verified against deck code: the registry already exists (pure data,
  keybinds/palette/settings/cheatsheet are views of it), dispatch is a shell switch keyed
  by action. hold-to-talk resolution (oz, 2026-12-17 16:13 CST): start and stop dictation
  are commands; hold-to-speak is just button-pressed and button-released commands — the
  keybind layer maps press edge -> dictation.start, release edge -> dictation.stop. toggle
  is the same pair driven by alternating presses. no special lifecycle machinery in the
  command model; edges are binds. landed 2026-12-25: la.keybinds renamed
  la.keys and grew hold binds (hold-<key>: press/release raw edges, key
  swallowed, conditional esc while armed, synthetic releases before
  capture suspend). caps is `[keys] logos.hold=hold-capslock`;
  gesture timing stays module-side. no module-owned hook.

## architecture

three layers, same as research.md, with layer 3 as roadmap:

1. capture + insertion (casu-deck module, `module/la.logos`)
   - caps lock gestures: hold = push-to-talk, tap = toggle, double-tap = caps,
     esc cancels, enter ends + sends (gesture map below). caps edges arrive as la.keys hold-bind
     dispatches; deck binds (double-alt prompt, ctrl+alt+win semantic layer)
     untouched.
   - pre-roll buffer (~500ms) so the first word isn't clipped.
   - live overlay preview: partial transcript + level meter + unmistakable recording
     indicator, code-built window registered with the shell (click-through,
     ceremony/fullscreen policy shell-owned). generous max-take cap stops rather
     than records forever.
   - insertion: clipboard paste with clipboard save/restore, key-injection fallback per app.
     insertion failure must be loud and recoverable (text stays available), never silent loss.
   - settings are declared rows in the deck options surface; status rides the
     bar chip + toasts. no tray icon, no settings window of its own.
   - brain dependency declared in code + module manifest (contract 16,
     the two carriers must agree, sha256 pinned) with host-supervised
     lifecycle: start before activate, restart on crash, kill on unload.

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
   - modes: verbatim, cleaned (default), command — pipeline definitions,
     not modes bolted on. gibberish/phoneme engine (bacalima) is the
     phoneme pipeline above, same capture layer.
   - destination context: which app/field, deck prompt window as a first-class destination.

## data

- every take is a structured record: pipeline id, per-stage outputs, audio ref, raw transcript, cleaned text, timestamp,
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
beyond what falls out naturally, streaming insertion into apps, standalone shell,
phoneme/ipa pipelines (spec'd above, build after dictation device proof +
phoneme model bench).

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
- module size: the module is a dll riding the deck host's runtime, like
  every other module — no runtime of its own to ship. the retired standalone
  shell measured 0.21mb framework-dependent / 64.78mb self-contained in ci
  2026-12-25, and the lenovo has no shared .net runtime, which is part of
  why standalone was the wrong shape.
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
