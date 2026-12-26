package pipeline

import (
	"testing"

	"github.com/casuconsulto/la-logos/internal/cleanup"
)

// dictation pipeline must preserve pre-pipeline behavior
// exactly: final text == Glossary.Clean, path label same.
func TestDictationPreservesClean(t *testing.T) {
	r := DefaultRegistry()
	g := cleanup.SeedGlossary()
	cases := []struct{ raw, llm string }{
		{"Um, the Casu Deck build broke la playa again.", ""},
		{"biddy poko and the bouncer in hard chat's", ""},
		{"meet at five, actually six", "meet at six"},
		{"hello world this is a test", "completely invented other words here now"},
	}
	for _, c := range cases {
		wantText, wantPath := g.Clean(c.raw, c.llm)
		res, err := r.Run("dictation", c.raw, c.llm, g)
		if err != nil {
			t.Fatal(err)
		}
		if res.Text != wantText || res.CleanupPath != wantPath {
			t.Errorf("raw %q llm %q: got (%q,%q) want (%q,%q)",
				c.raw, c.llm, res.Text, res.CleanupPath, wantText, wantPath)
		}
		if len(res.Stages) != 4 {
			t.Errorf("stages = %d, want 4 per-stage outputs", len(res.Stages))
		}
	}
}

func TestRegistryFailsLoud(t *testing.T) {
	r := DefaultRegistry()
	if _, err := r.Get("nope"); err == nil {
		t.Error("unknown pipeline must fail loud")
	}
	if err := r.Register(Definition{ID: "x", Stages: []string{"nope"}}); err == nil {
		t.Error("unknown stage must fail at declaration")
	}
	if err := r.Register(Definition{ID: "dictation"}); err == nil {
		t.Error("duplicate pipeline must fail")
	}
}

func TestDefinitions(t *testing.T) {
	r := DefaultRegistry()
	d, _ := r.Get("dictation")
	if !d.Available || !d.Insert || d.Sink != SinkInsert || d.Model != "parakeet" {
		t.Errorf("dictation def wrong: %+v", d)
	}
	// oz 2026-12-26: phoneme + ipa-words insert like
	// regular transcription.
	for _, id := range []string{"phoneme", "ipa-words"} {
		p, _ := r.Get(id)
		if !p.Insert || p.Sink != SinkInsert {
			t.Errorf("%s must insert: %+v", id, p)
		}
	}
	if len(r.Stages()) != 6 {
		t.Errorf("stages enumerable: %v", r.Stages())
	}
}

func TestIPAWords(t *testing.T) {
	if got := IPAWords("h ə l oʊ | w ɜr l d"); got != "hello world" {
		t.Errorf("got %q", got)
	}
	if got := IPAWords(""); got != "" {
		t.Errorf("empty: %q", got)
	}
	res, err := DefaultRegistry().Run("ipa-words", "t ɛ s t ɪ ŋ", "", cleanup.SeedGlossary())
	if err != nil || res.Text != "testing" {
		t.Errorf("ipa-words run: %q %v", res.Text, err)
	}
}
