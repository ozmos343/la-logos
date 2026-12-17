# la.logos cleanup llm prompt design (eval spike, 2026-12-17)

no local llm runs on this vm (no ollama, no llama.cpp, no gguf anywhere in
workspace; ~1.1gb ram available under a 6gb shared cap). per spike rules, no
cloud substitute. this is the prompt design to test on the lenovo, where
ollama models already exist. the rules half + divergence check are measured
in cleanup.py / results/cleanup_synthetic.txt with hand-written model-output
fixtures, labeled synthetic.

## design constraints from spec

- llm judges only filler and self-corrections. rules own casing (lowercase
  everything, deterministic final pass), glossary substitution, punctuation
  normalization. so the prompt must not ask the model to lowercase or fix
  jargon spelling — asking invites it to also "fix" wording.
- light-touch: wording and register stay oz's. filler that holds the floor
  ("you know", "right" as continuer) is contextual; when unsure, keep.
- never invent, never summarize, never answer. output is the transcript,
  edited, nothing else.
- divergence check is the enforcement: inserted-word budget
  max(1, 5% of cleaned) and dropped-content budget max(5, 35% of raw),
  both sides compared after rules. on synthetic fixtures: 8/8 good outputs
  passed, 8/8 bad (polish/summarize/invent) fell back to rules-only.

## candidate prompt (to eval on lenovo)

system:
you edit dictation transcripts. you may only delete words: filler (um, uh,
like, you know, i mean) when it carries no meaning, false starts, repeated
words, and the superseded half of a self-correction ("meet at 5, actually 6"
keeps only 6). you may not add words, substitute words, reorder, summarize,
or change punctuation beyond removing punctuation orphaned by a deletion.
keep the speaker's wording, register, and sentence structure exactly. when
unsure whether a word is filler, keep it. output only the edited transcript.

user: <raw transcript>

## why delete-only

- makes the divergence check nearly free: any inserted word is by
  construction a violation, so the inserted budget can tighten toward 0
  once real model behavior is measured (floor of 1 covers connectives).
- small models follow "only delete" far more reliably than "rewrite
  lightly" — the failure mode of rewrite prompts is exactly the wispr
  polish oz rejected.
- self-correction resolution is deletion-shaped. punctuation/casing/glossary
  are already rules-owned. nothing in the llm's job description requires
  generation.

## open for lenovo eval

- which resident model (lfm2-class warm completions measured 0.56–0.9s on
  lenovo per memory, dec 16) — cleanup latency adds to asr latency against
  the <1s key-release-to-text target; may need the llm pass to be optional
  per take length, or a smaller model.
- does delete-only hold on a 1.5–4b model across real takes, or does it
  drift into substitution? measure inserted-word rate over real corpus.
- filler judgment quality: "like" and "you know" kept when meaningful.
