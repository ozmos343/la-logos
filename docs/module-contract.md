# la.logos module contract

la.logos is a casu-deck module (`module/la.logos`, assembly
`CasuDeck.LaLogos.dll`, id `la.logos`) with a declared dependency: the
brain (`logos-brain`, go, loopback `127.0.0.1:47841`). the module owns
caps gestures, capture, overlay, and insertion. the brain owns resident
asr, cleanup, take records, and the glossary. daemon/shell split, like
the deck itself.

## dependency declaration + lifecycle (contract 16)

the brain is declared twice, and the two carriers must agree or the
host refuses the generation before cutover:

- code: `ICasuModule.Dependencies` in `LogosModule`, values from
  `Logos.Core.BrainDependency`, sha256 injected at compile time.
- manifest: `module.json` `dependencies` array, same values, same
  sha256. ci builds the brain first and injects one computed hash
  into both; packaging asserts the agreement.

declaration: id `brain`, executable `logos-brain.exe` (plain file
name beside the module), required, restart `on-failure` (max 5 in
60s, backoff 500ms doubling), stop timeout 3000ms, health
`GET http://127.0.0.1:47841/status`, args `-model-dir
{ini:logos.model_dir=} -python {ini:logos.python=python} -threads 4`.
model directory and python interpreter are settings, never artifact
contents; the model (~640mb) and sherpa-onnx venv are provisioned
on the machine. the asr worker script ships in the artifact at
`asr/parakeet_worker.py`, beside the brain, and is also embedded in
the brain binary: the host may stage the dependency exe apart from
the module files, so the brain searches exe-dir/parent/cwd/legacy
layouts and falls back to extracting the embedded copy into its
data dir. `/status` names the searched paths when resolution fails.

host lifecycle: hash-verify before every (re)start, start after the
old generation drains and before `Activate()`, required-start
failure rolls the swap back, crash restart with backoff + cap, stop
is stdin EOF (the brain shuts down gracefully when host-supervised)
then kill tree after the stop timeout. the module never spawns,
attaches to, or kills the brain; it reads process state from
`GetDependencyState("brain")` and asr readiness from `/status`.

first activate seeds, write-only-when-absent: `[keys]
logos.hold=hold-capslock`, and `[logos] model_dir` / `python`
migrated from the retired standalone shell's
`%AppData%\la-logos\settings.json` when the ini has none. existing
ini values always win.

## channel publish

ci publishes the rolling github release `module-la.logos`:
`module-la.logos.json` (channel manifest) +
`casu-deck-module-la.logos.zip` (dll, `Logos.Core.dll`, brain,
worker, `module.json`; per-file hashes cover all of them). the deck
snapshot pointer (`up.casuconsulto.click/deck/module-la.logos.json`
mirror, github fallback) merges the channel component over the
snapshot; mirror sync flips after verifying the artifact. contracts
are a vendored compile-only subset with a ci drift gate against the
deck contracts source (`deploy/check-contracts-drift.ps1`); the
reference assembly never ships in the artifact.

## commands

la.logos is a voice-to-text pipeline host (oz 2026-12-26): a
pipeline is a definition — model + named processor stages
(text-in/text-out) + sink — and a keybind selects a pipeline by
naming its hold command. declared module commands: one hold
command per pipeline (`logos.hold` dictation, `logos.phoneme`,
`logos.ipa-words`) plus `logos.toggle`, `logos.cancel`,
`logos.status` — deck command ids carry the
module prefix (`logos.`); host refuses the generation otherwise — palette and cheatsheet
presence, dispatch through the module. the caps gestures below are
the primary surface; they drive the brain endpoints directly:

| brain command | call | body | returns |
|---|---|---|---|
| `dictation.start` | `POST /commands/dictation.start` | `{"mode":"hold"\|"toggle","target_app":"..."}` | `{"state":"recording"}`; 409 if a take is already recording |
| `dictation.stop` | `POST /commands/dictation.stop` | the take's wav (16khz mono 16-bit) | `{"text","raw_text","cleanup_path","decode_ms","take_id"}` — insert `text` |
| `dictation.cancel` | `POST /commands/dictation.cancel` | — | `{"state":"idle","discarded":true}` |
| `dictation.preview` | `POST /commands/dictation.preview` | wav of the last <=12s window | `{"text","provisional":true}`; nothing stored |

every pipeline gets the same quartet: `POST
/commands/{pipeline}.start|stop|cancel|preview`, dispatched
through the pipeline registry (unknown pipeline/verb 404,
unavailable pipeline 503 with reason). `GET /pipelines` lists
definitions (model, stages, sink, insert, available), `GET
/processors` lists stages. stop/preview responses carry
`pipeline`, `sink`, `insert`, and per-stage `stages`; take
records carry `pipeline_id` + `stage_outputs`. dictation
(parakeet → cleanup → glossary → lowercase → divergence, sink
insert) is the default and preserves pre-pipeline behavior
exactly. phoneme (zipa → ipa, sink overlay) and ipa-words
(zipa → ipa → nearest english words, sink overlay) insert
nothing; bench passed 2026-12-26 (zipa int8 70.7mb, 12s window
~1.5s on the slow vm, est 0.2-0.4s lenovo; `eval/phoneme-report.md`);
wired via `[logos] phoneme_model_dir`, unavailable until set.

stop with asr down returns 502 with a `take_id`: the audio is kept in
the take record, nothing is silently lost, and the module says so
loudly (toast). a take under 0.25s (4000 samples) never reaches the
recognizer — parakeet's pre-encode conv dies on zero frames — stop
returns 422 `{"code":"empty_take","take_id":...}`, preview of an
empty window returns empty provisional text, and the module discards
too-short takes client-side with a plain-language toast. insertion is the module's: clipboard paste with
save/restore, key injection fallback per app, failure loud and
recoverable (the text is in the stop response and in `GET /takes`).

## caps lock gestures (la.keys hold bind)

caps is a la.keys hold bind: `[keys] logos.hold=hold-capslock`.
la.keys owns the hook, swallows the key, and dispatches raw edges —
press `logos-hold`, release `logos-hold-release`, conditional esc
`logos-hold-esc` while armed. auto-repeat is swallowed silent;
synthetic releases precede capture suspend / rebind / drain, so no
take sticks held. gesture timing stays module-side
(`Logos.Core.HoldEdges` + `GestureMachine`). conditional esc is
armed via `SetHoldEscArmed("logos.hold", ...)` exactly while a
take records. there is no module-owned keyboard hook.

- hold caps = push-to-talk: press edge starts, release edge stops.
- single tap caps = toggle dictation. capture starts instantly; the
  overlay delays 350ms before showing, until the tap is known single.
- double-tap caps = toggle caps. the second tap inside the window
  cancels the just-started take (`dictation.cancel`) and toggles caps
  (injected flip; la.keys ignores injected events); the overlay
  never appeared.
- hold never flips caps state; the bind swallows caps so no gesture
  leaks a caps toggle except the deliberate double-tap.
- esc during a take cancels and discards. generous max-take cap stops
  rather than records forever. ~500ms pre-roll so the first word is not
  clipped.

## overlay

live preview while talking: partial transcript + level meter +
unmistakable recording indicator (label + striped border + block
meter, never color alone). code-built window, no xaml (collectible
context unload trap), registered with the shell as click-through;
topmost/ceremony/fullscreen policy is shell-owned. preview shape is
settled by the lenovo bench: windowed 12s re-decode at reduced cadence
(every ~2s or on pause/vad boundary), never naive full-prefix (46.5s
cpu over a 30s take) and not 1s cadence (saturates a core). the module
slices the last <=12s of capture and posts it to
`dictation.preview`; preview text is provisional and revises itself,
overlay must tolerate rewrites. nothing touches the target app until
release.

## settings + status

declared settings rows, section `logos`, rendered by deck options:
`brain_url`, `max_take_seconds`, `overlay_enabled`, `model_dir`,
`python`. brain health rides the bar status chip; failures toast.
no tray icon, no settings window of its own.

## state and history (brain)

- `GET /status` — `state` (idle/recording), `asr_ready`, glossary
  version, pipeline definitions, processor stages.
- `GET /takes?limit=N`, `GET /takes/{id}` — take history, newest first.
  raw and cleaned text, cleanup path, glossary version, audio reference.
- `POST /takes/{id}/pin` `{"pinned":true}` — keep audio past 7 days.
- `GET /glossary`, `POST /glossary/proposals` `{"variant","canonical"}`,
  `GET /glossary/proposals`, `POST /glossary/proposals/{id}/approve|reject`
  — corrections become proposals oz approves, never silent writes.
- `POST /cleanup` `{"raw","llm_output"?}` — the cleanup pipeline over
  supplied text; with `llm_output` it runs the divergence gate the
  optional async llm pass uses.

## asr worker

the brain launches `asr/parakeet_worker.py` once and keeps it resident
(parakeet tdt 0.6b v3 int8, 4 threads; model load measured 3.7-4.2s,
~0.9gb rss). one json object per line on stdin/stdout; protocol is in
the worker's docstring. python worker instead of sherpa-onnx go
bindings: the bindings are cgo and would tie the brain's windows build
to a C toolchain and per-platform shared libraries, while the python
package is the shape the lenovo bench measured. the brain stays a
pure-go binary (windows build ~11mb) and the recognizer is an adapter
behind an interface, swappable without touching the module contract.

## build shape

the module builds in this repo against a vendored compile-only subset
of `CasuDeck.Contracts` (`module/CasuDeck.Contracts.Reference`,
assembly identity pinned `0.1.0.0`, never shipped; the host's assembly
is truth at runtime). that subset exists because contracts is not
published for external module repos yet — deck-side relay item, along
with host dependency supervision and a module channel for `la.logos`.
`Logos.Core.dll` ships beside the module dll as a private dependency.
