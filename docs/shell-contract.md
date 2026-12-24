# la.logos shell contract

the brain (`logos-brain`) is the portable half: resident asr, cleanup,
take records, glossary. the shell is the disposable half: hotkey,
capture, overlay, insertion. standalone shell and a future casu-deck
module drive the identical endpoints, so the deck port is registration,
not rewiring. brain binds loopback only, default `127.0.0.1:47841`.

## commands

dictation is commands in a registry (`GET /commands`), same shape as
casu-deck: keybinds and palette are views of it. hold-to-talk is edges:
press -> `dictation.start`, release -> `dictation.stop`. toggle is the
same pair on alternating presses. no special lifecycle machinery.

| command | call | body | returns |
|---|---|---|---|
| `dictation.start` | `POST /commands/dictation.start` | `{"mode":"hold"\|"toggle","target_app":"..."}` | `{"state":"recording"}`; 409 if a take is already recording |
| `dictation.stop` | `POST /commands/dictation.stop` | the take's wav (16khz mono 16-bit) | `{"text","raw_text","cleanup_path","decode_ms","take_id"}` — insert `text` |
| `dictation.cancel` | `POST /commands/dictation.cancel` | — | `{"state":"idle","discarded":true}` |
| `dictation.preview` | `POST /commands/dictation.preview` | wav of the last <=12s window | `{"text","provisional":true}`; nothing stored |

stop with asr down returns 502 with a `take_id`: the audio is kept in
the take record, nothing is silently lost, and the shell says so loudly.
insertion is the shell's: clipboard paste with save/restore, key
injection fallback per app, failure loud and recoverable (the text is in
the stop response and in `GET /takes`).

## caps lock gestures (shell-owned)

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

## overlay

live preview while talking: partial transcript + level meter +
unmistakable recording indicator. preview shape is settled by the
lenovo bench: windowed 12s re-decode at reduced cadence (every ~2s or
on pause/vad boundary), never naive full-prefix (46.5s cpu over a 30s
take) and not 1s cadence (saturates a core). the shell slices the last
<=12s of capture and posts it to `dictation.preview`; preview text is
provisional and revises itself, overlay must tolerate rewrites.
nothing touches the target app until release.

## state and history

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
behind an interface, swappable without touching the shell contract.
