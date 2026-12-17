# wispr flow — research + clone plan

researched 2026-12-17. oz's verdict up front: at his dictation volume a weekly word cap is
unacceptable, so build our own variant. this file is what it is, how it works, and the clone.

## what wispr flow is

- system-wide dictation: hold/toggle a hotkey, speak, polished text lands at the cursor in
  any app, no plugins. mac/windows/linux/iphone/ipad/android.
- the differentiator vs built-in dictation is the cleanup pass: filler removed, punctuation
  and formatting added, mid-sentence self-corrections resolved ("meet at 5, actually 6" ->
  "meet at 6"), repetitions collapsed. text that reads like you wrote it, not like you spoke it.
- personal dictionary: learns names/jargon automatically or added manually, fed to the model
  as context while dictating. snippets: speak a shortcut, expand to saved text. per-app styles
  (formal/casual/very casual). 100+ languages with auto-detect.
- engine: proprietary Canto-2 speech model, cloud. context (dictionary terms, file names when
  coding) fed in during dictation. privacy pitch: never sold, opt-out of training, SOC 2 /
  ISO 27001 / HIPAA-ready. still cloud: audio leaves the machine.
- pricing (checked against secondary sources reading wispr's pages nov–dec 2026): free =
  2,000-word weekly allowance on mac/windows, slows past it, hard cap 5,000, resets sunday
  midnight PT; smaller pooled mobile allowance. pro = $15/mo or $144/yr, unlimited.
  at oz's volume the free tier is ~15 minutes a week. dead on arrival, as oz said.

## the clone: architecture

the shape is three layers, and oz already specced the interesting one on 2026-12-01
(stateful dictation: content vs asides, "scratch that" as a command with scope, batch
processing with lookahead). wispr is proof the market wants layer 2. oz's spec is layer 3,
which wispr doesn't have.

1. capture + insertion (the boring, load-bearing layer)
   - global hotkey, hold-to-talk and toggle modes. pre-roll buffer (~500ms) so first word
     isn't clipped. VAD (silero) to segment.
   - insertion: clipboard paste with clipboard save/restore (what Handy does), key-injection
     fallback per app. this is the part that breaks in weird apps; budget real time for it.
   - resident model, never load per take. model load is seconds; decode is the budget.

2. ASR + cleanup (the wispr layer)
   - ASR on the lenovo (ryzen 5 5500u, no discrete gpu, 40gb ram): NVIDIA Parakeet TDT 0.6B v3
     int8 via sherpa-onnx / onnx-asr, resident. measured elsewhere: ~0.3–0.7s for a short take
     on laptop cpu, built-in punctuation/casing, english + german among its 25 languages.
     whisper large-v3-turbo is not a cpu dictation model (tens of seconds per take on cpu);
     whisper small.en is the fallback where parakeet lacks prompt biasing.
   - known parakeet weakness: no prompt/glossary biasing, so jargon (casu-deck, la.playa,
     iptables, names) can't be steered at the ASR layer. fix at layer 2b: dictionary
     post-correction + cleanup model with the glossary in context. whisper-turbo with
     initial-prompt boosting is the jargon-safe path if a gpu ever enters the picture.
   - cleanup pass: small local llm (ollama, 1.5–4b class) with a tight prompt: remove filler,
     resolve self-corrections, punctuate, apply per-app style, expand snippets, never invent.
     raw transcript always kept alongside; cleanup is a view, not a replacement.
     latency target: key-release to text <1s with cleanup, ~300–500ms without.

3. state (oz's layer, the actual product)
   - utterance classification: content / aside / command / correction, per the 2026-12-01 spec.
     asides go to a side log, not the text. "scratch that" operates on scope, not transcribed.
   - speaker awareness: voiceprint gate so roommate/other voices don't enter the transcript
     (oz, 2026-12-08). enrollment sample + embedding match per segment; unmatched speech is
     aside-class by default.
   - modes: verbatim (raw, for lyrics/poetry/gibberish work), cleaned (default), command.
     the gibberish/phoneme engine (2026-12-16) is a fourth mode later, same capture layer.

## build vs fork

- Handy (cjpais/Handy, MIT, tauri/rust) already does layer 1 + parakeet/whisper + experimental
  llm cleanup via custom openai-compatible endpoint. OpenWhispr (MIT, electron) similar plus
  meetings. both windows-capable, fully local.
- recommendation: don't rebuild layer 1 from zero. fork or extend Handy, or run Handy as the
  capture/insertion shell and put our state layer behind its cleanup endpoint: the "cleanup
  model" it calls is actually our local service doing classification + scratch-that + glossary
  + style. that gets a working clone in days, and the state layer is ours and portable.
- own-repo rule applies either way: fork under ozmos343, discord git feed evaluation.

## decision (oz, 2026-12-17 16:01 CST)

v1 is the latter: a simple unlimited local wispr-style clone first. the former — the
stateful/context-aware layer (content vs aside vs command, scratch-that scope, speaker
awareness, verbatim mode) — is on the roadmap for this same project, not a separate one.
so v1 architecture must keep a clean seam where layer 3 plugs in later; no v1 choices that
paint layer 3 into a corner. discussion/spec first, no build until spec settled.
platform (oz, 2026-12-17 16:02 CST): lenovo/windows first, phone later.
cleanup (oz, 2026-12-17 16:02 CST): light-touch by default — filler out, punctuation,
self-corrections resolved, glossary fixed, wording/register his. raw transcript always kept.
casing (oz, 2026-12-17 16:06 CST): lowercase everything, no exceptions — proper nouns and
acronyms included. (tacitus proposed lowercase-except-proper-nouns; oz chose stronger.)
integration (oz, 2026-12-17 16:03 CST): this will ultimately probably be integrated into
casu-deck — i.e. a la.<something> module in the deck (go daemon + wpf/.net ui), not a
forever-standalone app. "probably" is oz's qualifier, kept.
sequencing (oz, 2026-12-17 16:04 CST): standalone v1 first, port into deck later. portable
parts (asr choice, cleanup brain as own service, take records, glossary) designed deck-shaped
from the start so the port is a move, not a rewrite.
take control (oz, 2026-12-17 16:05 CST): hold-to-talk by default, toggle also supported.
(tacitus recommended toggle-default; oz overruled, recorded not relitigated.)
cleanup engine (oz, 2026-12-17 16:06 CST): hybrid — deterministic rules own casing,
glossary, punctuation normalization; small local llm only judges filler/self-corrections;
divergence check falls back to rules-only output if the model wanders from raw.
insertion shape (oz, 2026-12-17 16:07 CST): batch — process on release, insert once —
with a live overlay preview while talking. nothing touches the target app until release.
retention (oz, 2026-12-17 16:08 CST): keep text + metadata forever, audio short retention.
(30-day rolling + per-take pin was tacitus's proposal; exact window not yet confirmed.)
glossary (oz, 2026-12-17 16:09 CST): seeded + manual + learns from corrections.
corrections become proposed additions oz approves, never silent writes (tacitus's shape,
inside the option oz picked).
spec v0.1 drafted 2026-12-17 from the decisions above: ~/workspace/wispr-clone/spec.md
shell (oz, 2026-12-17 16:10 CST): spec assumes our own shell. no handy fork, no probe.
command model (oz, 2026-12-17 16:12 CST): keybinds decoupled, a map to command endpoints;
dictation commands register like everything else and drive the sidecar brain. verified:
deck registry exists (CommandRegistry.cs, pure data, views = keybinds/palette/settings),
dispatch = shell switch by action. gap: no press/release lifecycle for hold-to-talk.

## open questions for oz

- hotkey choice and hold-vs-toggle default.
- cleanup aggressiveness default: wispr-style polished, or light-touch (filler out, wording his)?
  his dictation register is the raw material for everything; over-cleaning destroys signal.
- phone side: android keyboard replacement is a separate build; defer or scope now?
- name. (not wispr. something in the casu/la. namespace, or its own thing.)

## relation to the context-aware dictation thread (oz, 2026-12-17)

oz flagged: this lands right next to the context-aware transcription/dictation thing.
correct, and stronger than adjacent — it's the same project seen from two ends. wispr is
context-aware in the shallow sense: dictionary terms and file names fed to the model, style
per app. oz's december threads are context-aware in the deep sense:

- conversational context: content vs aside vs command, scratch-that scope (2026-12-01 spec).
- speaker context: whose voice is this (2026-12-08).
- register context: dictation speech vs people speech, filler that holds the floor (2026-12-10).
- destination context: which app, which field, what text already surrounds the cursor —
  wispr's per-app style is the commercial shadow of this.
- vocabulary context: the glossary of names/projects that generic ASR mangles.

so the clone isn't "wispr but free." it's the context-aware dictation system, with wispr as
the existence proof for the capture/cleanup layers and the market. layer 3 is the product.
