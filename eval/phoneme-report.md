# la.logos phoneme model bench — zipa-small-crctc-500k int8

run 2026-12-26 ~04:32–04:45 cst. question: can a phoneme (ipa)
recognizer sit resident beside parakeet and re-decode the overlay's
12s window inside the ~2s preview cadence, as a live ipa overlay toy?

verdict: **pass, with headroom to spare.** on this vm — which is much
slower than the lenovo — a 12s window already decodes in ~1.5s at
2 threads, inside the 2s cadence before any lenovo scaling. estimated
lenovo decode for 12s is ~0.2–0.4s. resident cost is ~135mb over a
bare worker, ~330mb at decode peak, beside parakeet's ~879mb. the
fallback candidate (wav2vec2 phoneme int8, 355mb) was not benched;
nothing here motivates paying 5x the size for it.

## candidate and setup

- `anyspeech/zipa-small-crctc-500k`, `model.int8.onnx` +
  `tokens.txt`, downloaded to /tmp (not in repo). upstream license
  cc-by-4.0. repo commit `dfe87c97662606fa6db90ad06f627d4363314744`.
- model file 70,677,672 bytes (70.7mb); tokens 769 bytes, 127 symbols
  (ipa segments + diacritics, `<blk>`/`<sos/eos>`/`<unk>`/`▁`).
- sherpa-onnx 2.0.4 (same version as the parakeet eval), python
  3.12.3, venv in /tmp. `OfflineRecognizer.from_zipformer_ctc(model,
  tokens, num_threads=N)`, defaults otherwise (16khz, 80-dim fbank,
  greedy search). no preprocessing beyond `accept_waveform` — same
  worker shape as `asr/parakeet_worker.py`.
- speech: the same corpus as the parakeet eval (oz reading "the
  supposedly secret history of everything, section 1", 117.4s),
  converted 48khz stereo → 16khz mono. no espeak-ng/piper on this vm,
  and real speech with known parakeet transcripts beats a synth voice
  for judging ipa output anyway. windows: 5s@5 and 10s@20 (the
  parakeet eval slices) plus 12s@45 (overlay window size).
- method: `eval/bench_phoneme.py`, fresh subprocess per thread count,
  1 warmup decode + 5 timed repeats per window, median reported.
  rss from /proc vmrss; peak from ru_maxrss.

## hardware — vm numbers are a proxy

every timing below ran on this vm, not the lenovo: intel xeon platinum
8321hc @ 1.40ghz, 4 vcpu visible, cgroup-capped at 1.5 cpu, 7.8gb ram,
load average ~3–4 during the run (noisy). the lenovo is a ryzen 5
5500u (6c/12t, 40gb). absolute latencies here do not transfer; the
lenovo estimate below is derived, labeled, and only order-of-magnitude.

thread counts above the 1.5 cpu cap mostly measure contention: at
4 threads zipa got *slower* on the vm. that is a cap artifact, not a
lenovo prediction — parakeet on the lenovo preferred 4 threads over 6.
zipa's lenovo thread count needs a device check; start at 2.

## results (vm, median of 5, warm)

| threads | 5s window | 10s window | 12s window | rtf @12s |
|---------|-----------|------------|------------|----------|
| 1       | 0.61s     | 1.12s      | 1.50s      | 0.125    |
| 2       | 0.60s     | 1.11s      | 1.48s      | 0.123    |
| 4       | 1.17s     | 1.97s      | 1.72s      | 0.143    |

rtf across windows at 1–2 threads: 0.111–0.125, roughly linear in
window length. a first pass (3 repeats, colder) gave 0.80/1.28/1.68s
at 2 threads — same shape, noisier vm. repeat spread within a window
was wide (e.g. 12s@2t: 1.21–1.69s); treat the second digit as soft.

- load time: 5.2s at 1–2 threads, 5.9s at 4 (6.2–6.9s on the cold
  first pass). resident model assumed, same as parakeet.
- rss: 52mb bare worker (python + numpy + sherpa import) → 187mb
  after load (+135mb) → 385mb peak after decoding the 12s window
  (+333mb over bare; onnxruntime arena + activations).
- beside parakeet (~879mb peak on the lenovo): combined ~1.0gb idle,
  ~1.2gb if both decode peaks coincide. unremarkable on 40gb.

## lenovo estimate (derived, not measured)

two routes, both anchored in the parakeet eval numbers
(`eval/report.md`, `eval/lenovo-report.md`):

1. vm→lenovo ratio: parakeet decoded 5s/10s/15s in 3.91/7.29/9.76s
   on the vm vs 0.50/0.94/1.48s on the lenovo — a 6.6–7.9x speedup.
   applying ~7x to zipa's 12s vm decode: 1.48s → ~0.21s.
2. relative cost: zipa vm rtf ~0.12 vs parakeet vm rtf ~0.70, so zipa
   is ~5–6x cheaper per second of audio. parakeet's lenovo 12s
   windowed preview runs ~1.13s, putting zipa at ~0.20s.

caveats: the vm host changed since the parakeet eval (epyc then, xeon
now), both vm runs were load-noisy, and concurrent decode contention
with parakeet's own preview was not measured. allowing generously for
all of that, lenovo 12s decode lands ~0.2–0.4s — 5–10x inside the 2s
cadence. even the raw vm number (1.48s) already fits the cadence.
load time scales similarly (parakeet 11.3s vm → 3.7s lenovo), so zipa
load on the lenovo is probably ~1.5–2s, once, at brain start.

cpu budget in the overlay loop, estimated: parakeet preview ~1.13s
at 4 threads + zipa ~0.2s at 2 threads, every ~2s, on 6c/12t. fits;
staggering the two decodes is available if device numbers disagree.

## ipa output vs spoken text

no ground-truth ipa exists; comparison is against the parakeet
transcripts of the same slices (`eval/results/asr_parakeet.json`),
read qualitatively. output is a continuous phoneme stream: the `▁`
word-boundary token exists in the vocab but was never emitted, and
there are no stress marks in the vocab at all. rhoticity diacritic
`˞` is used. spaces below are added by hand for readability only.

5s@5 — parakeet: "phantom classes and the gentrification of meaning.
section one the architect"
zipa: `ɔ˞st fæntəm klæsəz ənd ə dʒɛnstəfəkeɪʃən ʌv minɪŋ sɛkʃən wʌn
ðə ɑɹkətɛkt` (window opens mid-word). legible throughout;
"gentrification" loses its ɹ.

10s@20 — parakeet: "credit filing cabinet and deduced a subterranean
alien shadow government funded by cia heroin. william bill cooper"
zipa: `kəɹætɪk faɪlɪŋ kæbənət ənd ɹɪdust əz səbtə˞eɪniən eɪliən
tʃænəl ɡʌvə˞mənt fʌndəd baɪ si eɪ hɛɹoʊwɪn wɪljəm bɪl kupə˞`.
the divergences are the interesting part: where parakeet guesses a
word ("credit", "shadow"), zipa reports sounds (`kəɹætɪk`, `tʃænəl`)
that suggest the spoken words were something else. that is the toy
working as intended — it transcribes sound, not vocabulary.

12s@45 — parakeet (15s slice): "you need a photocopier. in 1991, he
published behold a pale horse. he photocopied fringe pamphlets,
forged documents and…"
zipa: `junidə foʊtoʊkɑpiə˞ ɪn naɪntin naɪnti wʌn hi pʌblɪʃt bɪhoʊld ə
peɪl hɔɹs hi foʊtəkɑpid fɹɪndʒ pæmfləts fɔɹdʒ dɑkjəmənts ənd`.
close match, including the year read as words.

limits: one speaker, read prose, no spontaneous dictation, no
filler/self-correction, no jargon. quality on live dictation speech
is a device check, not settled here.

## pass bar

- 12s window decode < 2s cadence: **pass** — 1.48s on the capped vm
  at 2 threads, ~0.2–0.4s estimated on the lenovo.
- resident beside parakeet (~879mb) reasonable: **pass** — +135mb
  idle / +333mb peak, 70.7mb on disk.
- fallback wav2vec2 int8 (355mb): not benched, not needed unless
  device-side ipa quality disappoints.

owed on device before calling it real: lenovo decode latency at
2 vs 4 threads, contention with the parakeet preview running
concurrently, and ipa quality on spontaneous dictation. reproduce
with `eval/bench_phoneme.py` (fetch commands in its docstring).
