package server

import (
	"net/http"
	"path/filepath"
	"testing"

	"github.com/casuconsulto/la-logos/internal/asr"
	"github.com/casuconsulto/la-logos/internal/store"
)

func TestPipelineEndpoints(t *testing.T) {
	h := testServer(t, asr.Fake{Text: "hello world"})
	code, out := do(t, h, "GET", "/pipelines", nil)
	if code != 200 {
		t.Fatalf("pipelines: %d", code)
	}
	pipes := out["pipelines"].([]any)
	if len(pipes) != 3 {
		t.Fatalf("pipelines = %v", pipes)
	}
	dict := pipes[0].(map[string]any)
	if dict["id"] != "dictation" || dict["insert"] != true || dict["available"] != true {
		t.Fatalf("dictation def: %v", dict)
	}
	phon := pipes[1].(map[string]any)
	if phon["id"] != "phoneme" || phon["insert"] != false || phon["sink"] != "overlay" {
		t.Fatalf("phoneme def: %v", phon)
	}
	_, out = do(t, h, "GET", "/processors", nil)
	if len(out["processors"].([]any)) != 6 {
		t.Fatalf("processors: %v", out)
	}
	_, out = do(t, h, "GET", "/commands", nil)
	// 3 pipelines x start/stop/cancel/preview
	if len(out["commands"].([]any)) != 12 {
		t.Fatalf("commands: %v", out["commands"])
	}
}

func TestUnavailablePipelineFailsLoud(t *testing.T) {
	h := testServer(t, asr.Fake{Text: "h ə l oʊ"})
	if code, out := do(t, h, "POST", "/commands/phoneme.start", nil); code != http.StatusServiceUnavailable || out["error"] == nil {
		t.Fatalf("phoneme start unwired: %d %v, want 503 loud", code, out)
	}
	if code, _ := do(t, h, "POST", "/commands/nope.start", nil); code != http.StatusNotFound {
		t.Fatalf("unknown pipeline: %d, want 404", code)
	}
	if code, _ := do(t, h, "POST", "/commands/dictation.bogus", nil); code != http.StatusNotFound {
		t.Fatalf("unknown verb: %d, want 404", code)
	}
}

// registering a zipa recognizer makes phoneme + ipa-words
// available; overlay sink, per-stage outputs on the take.
func TestPhonemePipelineWithRegisteredModel(t *testing.T) {
	dir := t.TempDir()
	st, err := store.Open(dir)
	if err != nil {
		t.Fatal(err)
	}
	srv, err := New(st, asr.Fake{Text: "words"}, filepath.Join(dir, "tmp"))
	if err != nil {
		t.Fatal(err)
	}
	srv.RegisterModel("zipa", asr.Fake{Text: "h ə l oʊ | w ɜr l d"})
	h := srv.Handler()

	if code, out := do(t, h, "POST", "/commands/phoneme.start", nil); code != 200 || out["insert"] != false {
		t.Fatalf("phoneme start: %d %v", code, out)
	}
	code, out := do(t, h, "POST", "/commands/phoneme.stop", wav16k(2))
	if code != 200 || out["text"] != "h ə l oʊ | w ɜr l d" || out["sink"] != "overlay" {
		t.Fatalf("phoneme stop: %d %v", code, out)
	}
	_, out = do(t, h, "GET", "/takes", nil)
	take := out["takes"].([]any)[0].(map[string]any)
	if take["pipeline_id"] != "phoneme" || len(take["stage_outputs"].([]any)) != 1 {
		t.Fatalf("phoneme take record: %v", take)
	}

	do(t, h, "POST", "/commands/ipa-words.start", nil)
	code, out = do(t, h, "POST", "/commands/ipa-words.stop", wav16k(2))
	if code != 200 || out["text"] != "hello world" {
		t.Fatalf("ipa-words stop: %d %v", code, out)
	}

	// preview renders last stage, stores nothing
	code, out = do(t, h, "POST", "/commands/phoneme.preview", wav16k(1))
	if code != 200 || out["text"] != "h ə l oʊ | w ɜr l d" {
		t.Fatalf("phoneme preview: %d %v", code, out)
	}
}

func TestDictationTakeCarriesStages(t *testing.T) {
	h := testServer(t, asr.Fake{Text: "the Casu Deck"})
	do(t, h, "POST", "/commands/dictation.start", nil)
	code, out := do(t, h, "POST", "/commands/dictation.stop", wav16k(1))
	if code != 200 || out["pipeline"] != "dictation" || len(out["stages"].([]any)) != 4 {
		t.Fatalf("stop: %d %v", code, out)
	}
	_, out = do(t, h, "GET", "/takes", nil)
	take := out["takes"].([]any)[0].(map[string]any)
	if take["pipeline_id"] != "dictation" || len(take["stage_outputs"].([]any)) != 4 {
		t.Fatalf("take: %v", take)
	}
}
