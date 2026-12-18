#!/usr/bin/env python3
"""phase a: ollama cleanup adherence/latency on lenovo. delete-only prompt."""
import json, sys, time, urllib.request
sys.path.insert(0, ".")
from cleanup import CASES, cleanup, divergence, rules_only

SYSTEM = ("you edit dictation transcripts. you may only delete words: filler (um, uh, "
"like, you know, i mean) when it carries no meaning, false starts, repeated "
"words, and the superseded half of a self-correction (\"meet at 5, actually 6\" "
"keeps only 6). you may not add words, substitute words, reorder, summarize, "
"or change punctuation beyond removing punctuation orphaned by a deletion. "
"keep the speaker's wording, register, and sentence structure exactly. when "
"unsure whether a word is filler, keep it. output only the edited transcript.")

EXTRA = [
 {"name": "jargon script line", "raw": "um so the casu-deck build broke la.playa again, and tacitus thinks the la.logos sidecar should own the iptables, sorry, the keybind map, not the shell. you know how it goes."},
 {"name": "floor-holding you know", "raw": "it is like, you know, the thing where it just stops responding, right?"},
]

def ask(model, raw):
    body = json.dumps({"model": model, "stream": False, "options": {"temperature": 0},
        "messages": [{"role": "system", "content": SYSTEM},
                     {"role": "user", "content": raw}]}).encode()
    req = urllib.request.Request("http://127.0.0.1:11434/api/chat", data=body,
                                 headers={"Content-Type": "application/json"})
    t0 = time.perf_counter()
    with urllib.request.urlopen(req, timeout=180) as r:
        out = json.load(r)
    return time.perf_counter() - t0, out["message"]["content"].strip()

results = {}
for model in sys.argv[1:]:
    print(f"== {model}", flush=True)
    ask(model, "warm up, um, please.")  # load model
    rows = []
    for case in CASES + EXTRA:
        lat, llm = ask(model, case["raw"])
        final, path = cleanup(case["raw"], llm)
        d = divergence(rules_only(case["raw"]), rules_only(llm))
        rows.append({"case": case["name"], "raw": case["raw"], "llm": llm,
                     "final": final, "path": path, "latency_s": lat, **d})
        print(f"{case['name']}: {lat:.2f}s [{path}] ins={d['inserted']} "
              f"dropc={d['dropped_content']} llm={llm!r}", flush=True)
    results[model] = rows
json.dump(results, open("cleanup_lenovo.json", "w"), indent=2)
print("wrote cleanup_lenovo.json")
