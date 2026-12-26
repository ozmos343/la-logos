package cleanup

import "testing"

// The 8 synthetic cases from eval/cleanup.py, verbatim. llm fixtures are
// hand-written simulations of a small local model, good and bad, labeled
// synthetic there and here. The measured result was 8/8 good passed the
// divergence check and 8/8 bad fell back to rules-only; this port must
// reproduce that exactly.
var cases = []struct {
	name, raw, llmGood, llmBad string
}{
	{
		"filler + jargon",
		"Um so the Casu Deck build, uh, it broke the la playa queue again, you know?",
		"So the Casu Deck build broke the la playa queue again?",
		"The casu-deck build has broken the la.playa queue again, which is frustrating.",
	},
	{
		"self-correction time",
		"Let's meet at 5, actually 6, no wait, 6:30 works better.",
		"Let's meet at 6:30, that works better.",
		"Let's meet at 6:30 PM at the usual place.",
	},
	{
		"self-correction jargon",
		"The ip tables rule, I mean the iptables chain, is dropping the baca lima packets.",
		"The iptables chain is dropping the bacalima packets.",
		"The firewall is dropping packets from the audio tool.",
	},
	{
		"register preservation (should barely change)",
		"I don't know man, it's like, the whole thing just feels off, right?",
		"I don't know man, the whole thing just feels off, right?",
		"I'm not sure; something about the whole thing feels wrong.",
	},
	{
		"names + acronyms lowercase",
		"Tell Tacitus the WPF shell talks to the API over, uh, HTTP.",
		"Tell Tacitus the WPF shell talks to the API over HTTP.",
		"Tell Tacitus the WPF shell communicates with the API via HTTP.",
	},
	{
		"repetition collapse",
		"The the overlay, the overlay preview needs to wait, wait, 350 milliseconds.",
		"The overlay preview needs to wait 350 milliseconds.",
		"The overlay preview should be delayed by approximately a third of a second.",
	},
	{
		"model wanders / summarizes (must fall back)",
		"So I was thinking we could do the go brain first and then the WPF shell and then wire the keybinds into the registry thing that deck already has, and uh, yeah that seems like the order.",
		"So I was thinking we could do the go brain first, then the WPF shell, then wire the keybinds into the registry thing deck already has. That seems like the order.",
		"Build order: go brain, WPF shell, keybind registry integration.",
	},
	{
		"model invents content (must fall back)",
		"Push the la logos spec when you get a chance.",
		"Push the la logos spec when you get a chance.",
		"Push the la.logos spec to GitHub and notify the Discord git feed when you get a chance.",
	},
}

func TestSyntheticCases(t *testing.T) {
	g := SeedGlossary()
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			if _, path := g.Clean(c.raw, c.llmGood); path != PathLLMRules {
				t.Errorf("good fixture: path = %q, want %q", path, PathLLMRules)
			}
			out, path := g.Clean(c.raw, c.llmBad)
			if path != PathFallback {
				t.Errorf("bad fixture: path = %q, want %q", path, PathFallback)
			}
			if want := g.RulesOnly(c.raw); out != want {
				t.Errorf("fallback output = %q, want rules-only %q", out, want)
			}
			if _, path := g.Clean(c.raw, ""); path != PathRulesOnly {
				t.Errorf("no llm: path = %q, want %q", path, PathRulesOnly)
			}
		})
	}
}

func TestRulesOnlyExamples(t *testing.T) {
	g := SeedGlossary()
	tests := []struct{ raw, want string }{
		// examples from eval/report.md
		{
			"Um so the Casu Deck build, uh, it broke the la playa queue again, you know?",
			"um so the casu-deck build, uh, it broke the la.playa queue again, you know?",
		},
		{
			"The ip tables rule, I mean the iptables chain, is dropping the baca lima packets.",
			"the iptables rule, i mean the iptables chain, is dropping the bacalima packets.",
		},
		{
			"Tell Tacitus the WPF shell talks to the API over, uh, HTTP.",
			"tell tacitus the wpf shell talks to the api over, uh, http.",
		},
		// already-canonical dotted forms survive punctuation normalization
		{"the la.playa queue and la.logos spec", "the la.playa queue and la.logos spec"},
		{"built on .net 8", "built on .net 8"},
		// times keep their colon, no space injected before digits
		{"meet at 6:30", "meet at 6:30"},
	}
	for _, tc := range tests {
		if got := g.RulesOnly(tc.raw); got != tc.want {
			t.Errorf("RulesOnly(%q) = %q, want %q", tc.raw, got, tc.want)
		}
	}
}

// oz jargon take 2026-12-26, verbatim transcript as inserted.
func TestJargonTakeFixture(t *testing.T) {
	g := SeedGlossary()
	raw := "um, so the casu-deck build broke la.playa again, and tacitus thinks the la.logos sidecar should own the iptables. sorry, the keybind map, not the shell. biddy poko and bacalima are both in the glossary already. meet at five, actually six, and tell dj the hard chat's bouncer. bouncer, whatever, is chewing ram again. you know how it goes."
	want := "um, so the casu-deck build broke la.playa again, and tacitus thinks the la.logos sidecar should own the iptables. sorry, the keybind map, not the shell. bidipoqo and bacalima are both in the glossary already. meet at five, actually six, and tell dj the hardchats bownser. bownser, whatever, is chewing ram again. you know how it goes."
	if got := g.RulesOnly(raw); got != want {
		t.Errorf("jargon fixture:\n got %q\nwant %q", got, want)
	}
}

func TestFuzzyNoFalsePositives(t *testing.T) {
	g := SeedGlossary()
	for _, raw := range []string{
		"the bouncer at the door said hard chats are banned",
		"a llama and an alpaca walk into a bar",
		"the shell is chewing ram again you know how it goes",
	} {
		got := g.RulesOnly(raw)
		if raw == "the bouncer at the door said hard chats are banned" {
			// seeded rewrite applies by design
			if got != "the bownser at the door said hardchats are banned" {
				t.Errorf("seeded rewrite: %q", got)
			}
			continue
		}
		if got != raw {
			t.Errorf("false positive: %q -> %q", raw, got)
		}
	}
}
