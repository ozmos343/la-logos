#!/usr/bin/env python3
"""fake asr worker for protocol tests: same line protocol, canned text."""
import json
import sys

for line in sys.stdin:
    line = line.strip()
    if not line:
        continue
    req = json.loads(line)
    if req.get("op") == "ping":
        print(json.dumps({"id": req["id"], "ready": True, "load_ms": 1}), flush=True)
    elif req.get("op") == "transcribe":
        if "empty" in req.get("wav", ""):
            print(json.dumps({"id": req["id"], "error": "empty_take",
                              "code": "empty_take"}), flush=True)
        else:
            print(json.dumps({"id": req["id"], "text": "Um the Casu Deck build broke la playa",
                              "decode_ms": 42}), flush=True)
    else:
        print(json.dumps({"id": req.get("id", 0), "error": "unknown op"}), flush=True)
