# la.logos lenovo eval — prepared plan (2026-12-17, awaiting oz go)

status: prepared while oz at iop, nothing sent to the lenovo, no proposal
created. vm spike verdicts in `report.md`; this settles what the vm could not:
real latency, ollama cleanup adherence, overlay cost at real thread counts.
jargon sample still needs oz's voice (script at bottom, one take).

## phase a — cleanup only, no downloads

- uses ollama already on the lenovo; first step is inventory (`ollama list`),
  pick the smallest resident instruct model that fits the latency budget
  (lfm2-class warm completions were 0.56–0.9s, dec 16 memory).
- run the delete-only prompt from `cleanup_prompt.md` over the 8 synthetic
  cases in `cleanup.py` plus filler/self-correction lines from the script
  below (text-side, no audio needed).
- measure per case: wall latency (warm), inserted-word rate, dropped-content
  rate, divergence pass/fallback, filler judgment ("like"/"you know" kept
  when meaningful).
- settles: cleanup model choice, whether llm pass fits the <1s
  key-release-to-text budget or goes optional on short takes, divergence
  thresholds against real model output instead of fixtures.

## phase b — asr latency, downloads involved

- python venv + sherpa-onnx, parakeet tdt 0.6b v3 int8 model (~488mb
  download, ~642mb extracted) — this is the part that changes disk state,
  so it is a separate yes from phase a.
- same slices as vm spike (5/10/15s from the november reading; audio has to
  reach the lenovo — transfer route decided with the proposal, not assumed).
- measure: warm decode latency per take length, model load time, resident
  rss, windowed overlay re-decode cost (last 10–15s window) vs naive prefix.
- settles: <1s target feasibility, overlay shape, thread count.

## proposal scope shape (when oz says go)

exec is a program allowlist, never a shell; exact programs/argv/cwd/limits
get written into the proposal oz signs with passkey. phase a and phase b are
separate proposals so the download decision is never bundled into the
no-download one. one pending proposal at a time, 5-minute expiry — send it
when oz is looking at his phone, not into the void.

## jargon dictation script (oz, one take, ~45s, read naturally)

dictate this however it comes out — filler and stumbles are data, not errors:

> um so the casu-deck build broke la.playa again, and tacitus thinks the
> la.logos sidecar should own the iptables— sorry, the keybind map, not the
> shell. bidipoqo and bacalima are both in the glossary already. meet at
> five, actually six, and tell dj the hardchats bouncer— bownser, whatever,
> is chewing ram again. you know how it goes.

covers: casu-deck, la.playa, la.logos, tacitus, iptables, bidipoqo,
bacalima, hardchats/bownser, dj — plus two self-corrections and floor-holding
"you know" for the cleanup judge. parakeet has no prompt biasing, so this
tests glossary post-correction against real mangling.
