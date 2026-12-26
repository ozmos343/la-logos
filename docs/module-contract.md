# la.logos module contract

la.logos is a casu-deck module (`module/la.logos`, assembly
`CasuDeck.LaLogos.dll`, id `la.logos`) with a declared dependency: the
brain (`logos-brain`, go, loopback `127.0.0.1:47841`). the module owns
caps gestures, capture, overlay, and insertion. the brain owns resident
asr, cleanup, take records, and the glossary. daemon/shell split, like
the deck itself.

## dependency declaration + lifecycle

the module manifest (`module.json`, schema `casu-deck-module/v1`)
declares the brain in a `dependencies` array:

- `id`: `logos-brain`, `kind`: `sidecar`
- command: `logos-brain.exe` beside the module, with `-model-dir` /
  `-python` from the module's settings rows
- health: `GET http://127.0.0.1:47841/status`
- lifecycle: start when the module loads, restart if it goes down while
  the module runs, kill when the module unloads or goes down

host-side dependency supervision does not exist in casu-deck yet
(verified 2026-12-25: no dependency declaration in the module manifest
schema or host context; the only respawn precedent is the deck daemon's
own supervisor). until it lands, the module attach-or-spawns the brain
itself — attach if `/status` answers, spawn beside the module if not,
kill only a brain it spawned on drain, never an attached one. the
declaration is already in the manifest so the host can take over
without a module change. the parakeet model directory and python
interpreter are settings, not artifact contents; the model (~640mb)
and sherpa-onnx venv are provisioned on the machine, not shipped in
the module channel.

## commands

dictation is commands in the deck registry, declared by the module:
`dictation.toggle`, `dictation.cancel`, `dictation.status` — palette
and cheatsheet presence, dispatch through the module. the caps gestures
below are the primary surface; they drive the brain endpoints directly:

| brain command | call | body | returns |
|---|---|---|---|
| `dictation.start` | `POST /commands/dictation.start` | `{"mode":"hold"\|"toggle","target_app":"..."}` | `{"state":"recording"}`; 409 if a take is already recording |
| `dictation.stop` | `POST /commands/dictation.stop` | the take's wav (16khz mono 16-bit) | `{"text","raw_text","cleanup_path","decode_ms","take_id"}` — insert `text` |
| `dictation.cancel` | `POST /commands/dictation.cancel` | — | `{"state":"idle","discarded":true}` |
| `dictation.preview` | `POST /commands/dictation.preview` | wav of the last <=12s window | `{"text","provisional":true}`; nothing stored |

stop with asr down returns 502 with a `take_id`: the audio is kept in
the take record, nothing is silently lost, and the module says so
loudly (toast). insertion is the module's: clipboard paste with
save/restore, key injection fallback per app, failure loud and
recoverable (the text is in the stop response and in `GET /takes`).

## caps lock gestures (module-owned hook)

the deck's la.keybinds contract is press-only chords that never
suppress a key (verified in deck source 2026-12-25), so hold/release/
swallow cannot be a bind yet. the module owns a low-level hook
swallowing caps edges only — the la.keybinds precedent of a headless
module owning its hook — and esc only while a take is recording.
drain unhooks before the next generation activates.

- hold caps = push-to-talk: press edge starts, release edge stops.
- single tap caps = toggle dictation. capture starts instantly; the
  overlay delays 350ms before showing, until the tap is known single.
- double-tap caps = toggle caps. the second tap inside the window
  cancels the just-started take (`dictation.cancel`) and toggles caps;
  the overlay never appeared.
- hold never flips caps state; the hook swallows caps presses so no
  gesture leaks a caps toggle except the deliberate double-tap.
- esc during a take cancels and discards. generous max-take cap stops
  rather than records forever. ~500ms pre-roll so the first word is not
  clipped.

known seam: palette keybind capture suspends la.keybinds chords, not
this hook; capturing a caps bind would still toggle dictation. closing
that is deck-side (capture suspend covering module hooks, or
press/release binds in la.keybinds).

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

- `GET /status` — `state` (idle/recording), `asr_ready`, glossary version.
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
