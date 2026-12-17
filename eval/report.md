# la.logos asr/cleanup eval spike — report

run 2026-12-17 ~16:22–16:45 CST, authorized by oz 16:22 CST. spec:
`~/workspace/wispr-clone/spec.md`. this spike builds the eval, not the product.

## hardware — read this before the timings

every timing below ran on this vm, not the lenovo: amd epyc 9d64, 4 vcpu
visible but cgroup-capped at 1.5 cpu, 7.8gb ram (~1.1gb available during the
run), python 3.12.3, 4 inference threads. the cpu cap throttles everything
hard; absolute latencies here will not transfer to the lenovo (ryzen 5
5500u, 6c/12t, 40gb). what transfers: relative comparisons between models on
identical slices, accuracy on oz's voice, model sizes, memory shape, and the
cleanup/divergence behavior. lenovo numbers are still owed and are the only
numbers that can settle the <1s key-release-to-text target.

## corpus

oz reading "the supposedly secret history of everything, section 1",
117.4s wav (48khz stereo, converted to 16khz mono), verified present at
`~/workspace/user/files/`. slices: 5s@5, 10s@20, 15s@45, 10s@70, 15s@95,
plus full-file decode. limits, stated plainly: read prose, not spontaneous
dictation; no filler, no self-corrections, no project jargon; the essay text
was not findable as a document in workspace (only conversation mentions), so
there is no ground truth and no wer — transcripts are compared side by side
qualitatively. jargon handling is tested text-side only, labeled synthetic.

## asr: parakeet tdt 0.6b v3 int8 vs whisper small

setup: parakeet via sherpa-onnx 2.0.4, model tarball 488mb from k2-fsa
github releases, 642mb extracted (encoder.int8.onnx 653mb). whisper via
faster-whisper, int8, beam 1 — note: the weights already cached on this vm
are whisper small multilingual (462mb), not small.en; close enough for
latency/shape, small.en would likely be slightly better on english accuracy.
both resident, warm, second pass reported.

latency per take, vm (1.5 cpu cap):

| take | parakeet | whisper small |
|------|----------|---------------|
| 5s   | 3.91s    | 9.07s         |
| 10s  | 7.50s / 7.09s | 8.49s / 13.70s |
| 15s  | 9.91s / 9.61s | 12.61s / 12.19s |
| full 117s | 116.1s | 85.9s     |

parakeet realtime factor on short takes: 0.64–0.78 under the cap, roughly
linear in take length. whisper has heavy fixed cost per take (30s window
padding): worst exactly where dictation lives, short takes, and highly
variable (8.5s vs 13.7s on two 10s slices). whisper wins only on the full
117s file, which is not the dictation shape. model load: parakeet 11.3s,
whisper 9.8s (vm, cold-ish) — resident model is mandatory, as spec assumed.
resident rss after load: parakeet 820mb, whisper 620mb. peak rss decoding
the full 117s: parakeet 2.38gb (activations scale with audio length;
short takes far less), whisper 635mb. on the lenovo's 40gb neither matters;
parakeet's length-scaling peak is worth a chunking guard for very long
toggle takes.

accuracy on oz's voice, same slices, no ground truth — errors spotted by
reading both:

- parakeet: "gentrification of meaning", "cia heroin", "stockpiling beans",
  "foundational or text" (ur-text), "william bell cooper" (bill),
  "secrecy? just mouse with a security clearance" (myth, likely),
  "timothy mcvay", "a fringe pamphlets". built-in punctuation and casing
  are clean and consistent.
- whisper: "gentrification is meaning", "cia heroine", "stockpiling beings",
  "foundational uritext", "royal anti-government militiamen",
  "to the mcveigh reddit, tupac reddit" (read it), "wu-tang claim",
  dropped clause starts on two slices ("credit filing cabinet..." and
  "william bill cooper" both clipped differently). punctuation present but
  sentence casing inconsistent.
- both nail the hard vocabulary in this essay (epistemological, subterranean,
  photocopier passage) and both mangle ur-text. parakeet's errors are fewer
  and shallower; whisper's include meaning-changing ones (heroine, beings,
  reddit). longer context visibly helps parakeet ("underground state" on a
  10s slice vs "underground staple" in full decode).

verdict: leaning strongly parakeet tdt 0.6b v3 int8 as primary — faster on
dictation-shaped takes, cleaner output, punctuation free. whisper small
stays the fallback, and its one structural advantage remains prompt biasing
for jargon, which this corpus cannot test (no jargon in it). settled only
after lenovo latency + a jargon dictation sample from oz.

## cleanup: rules half measured, llm half designed only

no local llm runs on this vm: no ollama, no llama.cpp, no gguf anywhere in
workspace, ~1.1gb ram free. per spike rules, no cloud substitute was used
and none is reported as the local candidate. what ran: the deterministic
rules + divergence check in `cleanup.py`, against 8 synthetic raw
transcripts in oz's register, each with a hand-written good and bad
"model output" fixture (labeled synthetic, not measured model behavior).
full output: `results/cleanup_synthetic.txt`. prompt design:
`cleanup_prompt.md` — delete-only editing (filler, false starts, repeats,
superseded half of self-corrections), because rules already own casing,
glossary, and punctuation, and delete-only makes divergence enforcement
nearly free.

before/after examples (rules-only path, no llm):

- "Um so the Casu Deck build, uh, it broke the la playa queue again, you
  know?" -> "um so the casu-deck build, uh, it broke the la.playa queue
  again, you know?" (glossary + lowercase; filler survives without llm)
- "The ip tables rule, I mean the iptables chain, is dropping the baca lima
  packets." -> "the iptables rule, i mean the iptables chain, is dropping
  the bacalima packets."
- "Tell Tacitus the WPF shell talks to the API over, uh, HTTP." ->
  "tell tacitus the wpf shell talks to the api over, uh, http."
  (lowercase everything, no exceptions, holds)

with a good llm fixture the same cases come out filler-free and
self-correction-resolved ("let's meet at 6:30, that works better."). with
bad fixtures — wispr-style polish, summarizing, inventing content ("push
the la.logos spec to github and notify the discord git feed") — the
divergence check rejected all 8 and fell back to rules-only. all 8 good
fixtures passed. thresholds that achieved that: inserted words
<= max(1, 5% of cleaned), dropped content words <= max(5, 35% of raw),
both sides compared after rules so glossary substitutions don't count as
model invention.

bugs the eval caught in the first draft, fixed and re-measured:
punctuation normalization after glossary split "la.playa" into "la. playa"
(order swapped: punctuation first, then glossary); divergence compared
pre-glossary raw against post-glossary cleaned, so every glossary fix
looked like invention (both sides now go through rules); pure-fraction
budgets rejected legitimate short-take self-corrections (absolute floors
added). divergence threshold verdict: leaning — the shape works on
synthetic fixtures; real threshold needs real model outputs on real takes
on the lenovo, especially inserted-word rate under the delete-only prompt.

## overlay streaming partials cost

measured, vm, parakeet re-decoding growing prefixes of a 10s take:
2s->3.41s, 4s->4.87s, 6s->6.21s, 8s->6.91s, 10s->8.00s decode time
(`results/overlay_prefix_cost.txt`). decode cost is roughly linear in audio
length (~0.55s per audio-second under the cap, plus fixed cost), and
prefix transcripts visibly revise themselves ("the tax" -> "the tactical
bible", "antique" -> "anti-government") — normal, overlay must tolerate
rewrites. naive full-prefix re-decode every second is quadratic total work
and will not fit alongside capture on any cpu once takes get long.
verdict: leaning windowed re-decode (last ~10–15s window, stitch) or a
streaming parakeet variant via sherpa-onnx (different model, untested
here); plain batch + meter remains the fallback per spec. settle on lenovo
with real thread counts.

## verdicts per spec open question

- asr model: leaning parakeet tdt 0.6b v3 int8. settles with lenovo
  latency + oz dictating jargon (casu-deck, la.playa, la.logos, bacalima,
  iptables, names) to test the no-prompt-biasing weakness against glossary
  post-correction.
- cleanup model: still open. rules half + divergence check measured and
  working on synthetic fixtures; llm half is prompt design only because
  this vm has no local llm. settles on lenovo with ollama: delete-only
  prompt adherence, inserted-word rate, cleanup latency against the <1s
  budget (lfm2-class warm completions were 0.56–0.9s there per dec 16
  memory — cleanup may need to be optional on short takes or a smaller
  model).
- divergence threshold: leaning (inserted <= max(1, 5%), dropped content
  <= max(5, 35%), post-rules comparison). settles with real model outputs.
- overlay preview cost: leaning windowed re-decode or streaming model,
  not naive full-prefix. settles on lenovo.
- shell size: untouched by this spike, measure at build time per spec.

## reproduction

```
cd ~/workspace/wispr-clone/eval
python3 -m venv .venv && .venv/bin/pip install sherpa-onnx faster-whisper
# corpus slices (source wav in ~/workspace/user/files/)
ffmpeg -i "<section 1 wav>" -ac 1 -ar 16000 audio/full16k.wav
ffmpeg -ss 5 -t 5 -i audio/full16k.wav audio/take_5s_5s.wav   # etc: 20/10, 45/15, 70/10, 95/15
# parakeet model (488mb)
cd models && curl -LO https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2
tar xjf parakeet.tar.bz2 --no-same-owner
cd .. && .venv/bin/python bench_asr.py parakeet
.venv/bin/python bench_asr.py whisper   # uses cached faster-whisper small weights
python3 cleanup.py                     # synthetic cleanup + divergence tests
```

artifacts: `bench_asr.py`, `cleanup.py`, `cleanup_prompt.md`,
`results/asr_parakeet.json`, `results/asr_whisper.json`,
`results/cleanup_synthetic.txt`, `results/overlay_prefix_cost.txt`,
`audio/` slices, `models/` parakeet int8. nothing left the machine; the
only downloads were the parakeet model and pip packages.
