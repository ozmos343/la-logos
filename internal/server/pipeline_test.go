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
	if len(pipes) != 4 {
		t.Fatalf("pipelines = %v", pipes)
	}
	dict := pipes[0].(map[string]any)
	if dict["id"] != "dictation" || dict["insert"] != true || dict["available"] != true {
		t.Fatalf("dictation def: %v", dict)
	}
	phon := pipes[2].(map[string]any)
	if phon["id"] != "phoneme" || phon["insert"] != true || phon["sink"] != "insert" {
		t.Fatalf("phoneme def: %v", phon)
	}
	_, out = do(t, h, "GET", "/processors", nil)
	if len(out["processors"].([]any)) != 6 {
		t.Fatalf("processors: %v", out)
	}
	_, out = do(t, h, "GET", "/commands", nil)
	// 4 pipelines x start/stop/cancel/preview + streaming.feed
	if len(out["commands"].([]any)) != 17 {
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
// available; insert sink (oz 2026-12-26), per-stage
// outputs on the take.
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

	if code, out := do(t, h, "POST", "/commands/phoneme.start", nil); code != 200 || out["insert"] != true {
		t.Fatalf("phoneme start: %d %v", code, out)
	}
	code, out := do(t, h, "POST", "/commands/phoneme.stop", wav16k(2))
	if code != 200 || out["text"] != "h ə l oʊ | w ɜr l d" || out["sink"] != "insert" {
		t.Fatalf("phoneme stop: %d %v", code, out)
	}
	_, out = do(t, h, "GET", "/takes", nil)
	take := out["takes"].([]any)[0].(map[string]any)
	if take["pipeline_id"] != "phoneme" || len(take["stage_outputs"].([]any)) != 1 {
		t.Fatalf("phoneme take record: %v", take)
	}

	do(t, h, "POST", "/commands/ipa-words.start", nil)
	code, out = do(t, h, "POST", "/commands/ipa-words.stop", wav16k(2))
	if code != 200 || out["text"] != "hello world" || out["sink"] != "insert" || out["insert"] != true {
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

// streaming: feed returns formatted partial live, stop
// flushes final segment, take carries pipeline + stages,
// final_replace runs parakeet over the full wav.
func TestStreamingPipelineFeedStopReplace(t *testing.T) {
	dir := t.TempDir()
	st, err := store.Open(dir)
	if err != nil {
		t.Fatal(err)
	}
	srv, err := New(st, asr.Fake{Text: "Accurate Final Text"}, filepath.Join(dir, "tmp"))
	if err != nil {
		t.Fatal(err)
	}
	srv.RegisterModel("zipformer-streaming", &asr.FakeStream{
		Partials: []string{"HELLO STREAMING", "HELLO STREAMING WORLD"},
	})
	h := srv.Handler()

	if code, out := do(t, h, "POST", "/commands/streaming.feed", wav16k(1)); code != http.StatusConflict {
		t.Fatalf("feed before start: %d %v, want 409", code, out)
	}
	if code, out := do(t, h, "POST", "/commands/streaming.start", nil); code != 200 || out["insert"] != true {
		t.Fatalf("streaming start: %d %v", code, out)
	}
	code, out := do(t, h, "POST", "/commands/streaming.feed", wav16k(1))
	if code != 200 || out["partial"] != "hello streaming" {
		t.Fatalf("feed partial formatted lowercase: %d %v", code, out)
	}
	code, out = do(t, h, "POST", "/commands/streaming.feed", wav16k(1))
	if code != 200 || out["partial"] != "hello streaming world" {
		t.Fatalf("feed 2: %d %v", code, out)
	}
	code, out = do(t, h, "POST", "/commands/streaming.stop?final_replace=1", wav16k(2))
	if code != 200 || out["text"] != "hello streaming world" ||
		out["cleanup_path"] != "streaming" ||
		out["replace_text"] != "accurate final text" {
		t.Fatalf("streaming stop: %d %v", code, out)
	}
	segs := out["segments"].([]any)
	if len(segs) != 1 || segs[0] != "hello streaming world " {
		t.Fatalf("final segment: %v", segs)
	}
	_, out = do(t, h, "GET", "/takes", nil)
	take := out["takes"].([]any)[0].(map[string]any)
	if take["pipeline_id"] != "streaming" || len(take["stage_outputs"].([]any)) != 4 {
		t.Fatalf("streaming take record: %v", take)
	}
	// feed on a non-streaming pipeline fails loud
	do(t, h, "POST", "/commands/dictation.start", nil)
	if code, _ := do(t, h, "POST", "/commands/dictation.feed", wav16k(1)); code != http.StatusBadRequest {
		t.Fatalf("dictation feed: %d, want 400", code)
	}
}
