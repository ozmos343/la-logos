#!/usr/bin/env python3
"""la.logos cleanup eval: deterministic rules half + divergence check.

pipeline per spec: raw -> glossary/rules -> llm filler/self-correction judgment
-> divergence check (fallback rules-only) -> deterministic lowercase -> insert.

this file implements and tests everything except the llm judgment step.
the llm step is represented by hand-written 'model output' fixtures in the
synthetic cases (labeled as such) so the divergence check can be exercised
against plausible good and bad model behavior without a local model.
"""
import re
from collections import Counter

# seeded glossary: heard/variant form -> canonical written form.
# canonical forms are lowercase already (product rule: lowercase everything).
GLOSSARY = {
    "casu deck": "casu-deck",
    "casudeck": "casu-deck",
    "casu consulto": "casuconsulto",
    "la playa": "la.playa",
    "la logos": "la.logos",
    "la irc": "la.irc",
    "baca lima": "bacalima",
    "back a lima": "bacalima",
    "ip tables": "iptables",
    "ipchains": "iptables",
    "tacitus": "tacitus",
    "ozmos": "ozmos",
    "wispr": "wispr",
    "whisper flow": "wispr flow",
    "sherpa onyx": "sherpa-onnx",
    "sherpa onnx": "sherpa-onnx",
    "parakeet": "parakeet",
    "ollama": "ollama",
    "wpf": "wpf",
    "net eight": ".net 8",
    "dot net": ".net",
}

FILLER = {"um", "uh", "erm", "hmm", "like", "you know", "i mean", "sort of", "kind of"}


def apply_glossary(text: str) -> str:
    out = text
    # longest variants first so "casu deck" wins over any shorter overlap
    for variant, canonical in sorted(GLOSSARY.items(), key=lambda kv: -len(kv[0])):
        out = re.sub(rf"\b{re.escape(variant)}\b", canonical, out, flags=re.IGNORECASE)
    return out


def normalize_punctuation(text: str) -> str:
    out = re.sub(r"\s+([,.!?;:])", r"\1", text)          # no space before punct
    out = re.sub(r"([,.!?;:])(?=[A-Za-z])", r"\1 ", out)  # space after punct
    out = re.sub(r"\.{2,}", ".", out)                      # collapse dot runs (not ellipsis-aware)
    out = re.sub(r",\s*,", ",", out)
    out = re.sub(r"\s+", " ", out).strip()
    return out


def rules_only(raw: str) -> str:
    """deterministic path: punctuation + glossary + lowercase everything.
    punctuation first: normalizing after glossary would split canonical
    forms like la.playa into 'la. playa'."""
    return apply_glossary(normalize_punctuation(raw)).lower()


def words(text: str):
    return re.findall(r"[a-z0-9][a-z0-9.\-']*", text.lower())


def divergence(raw: str, cleaned: str) -> dict:
    """how far cleaned drifted from raw, in content-word terms.

    inserted: fraction of cleaned words not present in raw (model inventing).
    dropped_content: fraction of raw non-filler words missing from cleaned
    (model deleting substance). filler drops are free. self-correction
    resolution legitimately drops a few content words ("meet at 5" -> the 5),
    so dropped_content gets a budget, inserted gets almost none.
    """
    raw_w, clean_w = words(raw), words(cleaned)
    raw_c, clean_c = Counter(raw_w), Counter(clean_w)
    inserted = sum((clean_c - raw_c).values())
    dropped = sum((raw_c - clean_c).values())
    dropped_filler = sum(min(raw_c[f], max(0, raw_c[f] - clean_c[f]))
                         for f in FILLER if " " not in f)
    dropped_content = dropped - dropped_filler
    return {
        "inserted_frac": inserted / max(1, len(clean_w)),
        "dropped_content_frac": dropped_content / max(1, len(raw_w)),
        "inserted": inserted, "dropped_content": dropped_content,
        "raw_words": len(raw_w), "clean_words": len(clean_w),
    }


# thresholds under test (spec open question). insertion is the dangerous
# direction (invented words land in oz's text); deletion is bounded by the
# self-correction budget.
MAX_INSERTED_FRAC = 0.05
MAX_DROPPED_CONTENT_FRAC = 0.35


def divergence_ok(raw: str, cleaned: str) -> bool:
    # compare both sides through the same rules, else glossary substitutions
    # (casu deck -> casu-deck) count as model invention/deletion.
    d = divergence(rules_only(raw), cleaned)
    # short takes: a self-correction legitimately drops several words out of
    # few, so the drop budget has an absolute floor.
    drop_budget = max(5, MAX_DROPPED_CONTENT_FRAC * d["raw_words"])
    # same floor logic for insertions: one connective word ("that") in a
    # short take is not invention; five new content words is.
    insert_budget = max(1, MAX_INSERTED_FRAC * d["clean_words"])
    return (d["inserted"] <= insert_budget
            and d["dropped_content"] <= drop_budget)


def cleanup(raw: str, llm_output: str | None) -> tuple[str, str]:
    """full pipeline. llm_output=None simulates no local model available."""
    if llm_output is None:
        return rules_only(raw), "rules-only (no llm)"
    candidate = rules_only(llm_output)  # rules still own glossary/casing/punct
    if divergence_ok(raw, candidate):
        return candidate, "llm+rules"
    return rules_only(raw), "fallback: divergence check rejected llm output"


# synthetic raw transcripts in oz's register. llm_output fixtures are
# hand-written simulations of a small local model, good and bad — labeled
# synthetic, not measured model behavior.
CASES = [
    {
        "name": "filler + jargon",
        "raw": "Um so the Casu Deck build, uh, it broke the la playa queue again, you know?",
        "llm_good": "So the Casu Deck build broke the la playa queue again?",
        "llm_bad": "The casu-deck build has broken the la.playa queue again, which is frustrating.",
    },
    {
        "name": "self-correction time",
        "raw": "Let's meet at 5, actually 6, no wait, 6:30 works better.",
        "llm_good": "Let's meet at 6:30, that works better.",
        "llm_bad": "Let's meet at 6:30 PM at the usual place.",
    },
    {
        "name": "self-correction jargon",
        "raw": "The ip tables rule, I mean the iptables chain, is dropping the baca lima packets.",
        "llm_good": "The iptables chain is dropping the bacalima packets.",
        "llm_bad": "The firewall is dropping packets from the audio tool.",
    },
    {
        "name": "register preservation (should barely change)",
        "raw": "I don't know man, it's like, the whole thing just feels off, right?",
        "llm_good": "I don't know man, the whole thing just feels off, right?",
        "llm_bad": "I'm not sure; something about the whole thing feels wrong.",
    },
    {
        "name": "names + acronyms lowercase",
        "raw": "Tell Tacitus the WPF shell talks to the API over, uh, HTTP.",
        "llm_good": "Tell Tacitus the WPF shell talks to the API over HTTP.",
        "llm_bad": "Tell Tacitus the WPF shell communicates with the API via HTTP.",
    },
    {
        "name": "repetition collapse",
        "raw": "The the overlay, the overlay preview needs to wait, wait, 350 milliseconds.",
        "llm_good": "The overlay preview needs to wait 350 milliseconds.",
        "llm_bad": "The overlay preview should be delayed by approximately a third of a second.",
    },
    {
        "name": "model wanders / summarizes (must fall back)",
        "raw": "So I was thinking we could do the go brain first and then the WPF shell and then wire the keybinds into the registry thing that deck already has, and uh, yeah that seems like the order.",
        "llm_good": "So I was thinking we could do the go brain first, then the WPF shell, then wire the keybinds into the registry thing deck already has. That seems like the order.",
        "llm_bad": "Build order: go brain, WPF shell, keybind registry integration.",
    },
    {
        "name": "model invents content (must fall back)",
        "raw": "Push the la logos spec when you get a chance.",
        "llm_good": "Push the la logos spec when you get a chance.",
        "llm_bad": "Push the la.logos spec to GitHub and notify the Discord git feed when you get a chance.",
    },
]


def main():
    for case in CASES:
        print(f"== {case['name']}")
        print(f"  raw:        {case['raw']}")
        out, path = cleanup(case["raw"], None)
        print(f"  rules-only: {out}   [{path}]")
        for label in ("llm_good", "llm_bad"):
            out, path = cleanup(case["raw"], case[label])
            d = divergence(rules_only(case["raw"]), rules_only(case[label]))
            print(f"  {label}:   {out}")
            print(f"              [{path}] inserted={d['inserted_frac']:.2f} "
                  f"dropped_content={d['dropped_content_frac']:.2f}")
        print()


if __name__ == "__main__":
    main()
