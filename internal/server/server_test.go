package server

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"

	"github.com/casuconsulto/la-logos/internal/asr"
	"github.com/casuconsulto/la-logos/internal/store"
)

func testServer(t *testing.T, rec asr.Recognizer) http.Handler {
	t.Helper()
	dir := t.TempDir()
	st, err := store.Open(dir)
	if err != nil {
		t.Fatal(err)
	}
	srv, err := New(st, rec, filepath.Join(dir, "tmp"))
	if err != nil {
		t.Fatal(err)
	}
	return srv.Handler()
}

func do(t *testing.T, h http.Handler, method, path string, body []byte) (int, map[string]any) {
	t.Helper()
	req := httptest.NewRequest(method, path, bytes.NewReader(body))
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	var out map[string]any
	if err := json.Unmarshal(rec.Body.Bytes(), &out); err != nil {
		t.Fatalf("%s %s: status %d, body not json: %s", method, path, rec.Code, rec.Body)
	}
	return rec.Code, out
}

// wav16k builds a minimal 16khz mono 16-bit wav of the given seconds.
func wav16k(seconds float64) []byte {
	samples := int(16000 * seconds)
	data := make([]byte, samples*2)
	var buf bytes.Buffer
	buf.WriteString("RIFF")
	_ = binary.Write(&buf, binary.LittleEndian, uint32(36+len(data)))
	buf.WriteString("WAVEfmt ")
	_ = binary.Write(&buf, binary.LittleEndian, uint32(16))    // fmt size
	_ = binary.Write(&buf, binary.LittleEndian, uint16(1))     // pcm
	_ = binary.Write(&buf, binary.LittleEndian, uint16(1))     // mono
	_ = binary.Write(&buf, binary.LittleEndian, uint32(16000)) // rate
	_ = binary.Write(&buf, binary.LittleEndian, uint32(32000)) // byte rate
	_ = binary.Write(&buf, binary.LittleEndian, uint16(2))     // block align
	_ = binary.Write(&buf, binary.LittleEndian, uint16(16))    // bits
	buf.WriteString("data")
	_ = binary.Write(&buf, binary.LittleEndian, uint32(len(data)))
	buf.Write(data)
	return buf.Bytes()
}

func TestDictationFlow(t *testing.T) {
	h := testServer(t, asr.Fake{Text: "Um so the Casu Deck build broke the la playa queue"})

	if code, _ := do(t, h, "POST", "/commands/dictation.stop", wav16k(1)); code != http.StatusConflict {
		t.Fatalf("stop without start: %d, want 409", code)
	}
	if code, _ := do(t, h, "POST", "/commands/dictation.start", []byte(`{"mode":"hold","target_app":"test"}`)); code != 200 {
		t.Fatalf("start: %d", code)
	}
	if code, _ := do(t, h, "POST", "/commands/dictation.start", nil); code != http.StatusConflict {
		t.Fatalf("double start: %d, want 409", code)
	}
	code, out := do(t, h, "POST", "/commands/dictation.stop", wav16k(2))
	if code != 200 {
		t.Fatalf("stop: %d %v", code, out)
	}
	if out["text"] != "um so the casu-deck build broke the la.playa queue" {
		t.Fatalf("cleaned text = %q", out["text"])
	}
	if out["cleanup_path"] != "rules-only" {
		t.Fatalf("cleanup_path = %q", out["cleanup_path"])
	}

	code, out = do(t, h, "GET", "/takes", nil)
	takes := out["takes"].([]any)
	if code != 200 || len(takes) != 1 {
		t.Fatalf("takes: %d %v", code, out)
	}
	take := takes[0].(map[string]any)
	if take["raw_text"] != "Um so the Casu Deck build broke the la playa queue" {
		t.Fatalf("raw not kept: %v", take["raw_text"])
	}
	if take["duration_ms"].(float64) != 2000 {
		t.Fatalf("duration_ms = %v, want 2000", take["duration_ms"])
	}
	if take["audio_file"] == "" {
		t.Fatal("audio not stored")
	}

	// cancel discards
	do(t, h, "POST", "/commands/dictation.start", nil)
	if code, _ := do(t, h, "POST", "/commands/dictation.cancel", nil); code != 200 {
		t.Fatalf("cancel: %d", code)
	}
	_, out = do(t, h, "GET", "/status", nil)
	if out["state"] != "idle" || out["asr_ready"] != true {
		t.Fatalf("status: %v", out)
	}
}

func TestPreviewStoresNothing(t *testing.T) {
	h := testServer(t, asr.Fake{Text: "the la playa queue"})
	code, out := do(t, h, "POST", "/commands/dictation.preview", wav16k(1))
	if code != 200 || out["text"] != "the la.playa queue" || out["provisional"] != true {
		t.Fatalf("preview: %d %v", code, out)
	}
	_, out = do(t, h, "GET", "/takes", nil)
	if len(out["takes"].([]any)) != 0 {
		t.Fatal("preview stored a take")
	}
}

func TestASRFailureKeepsAudioAndFailsLoud(t *testing.T) {
	h := testServer(t, asr.Unavailable{Reason: "no model"})
	do(t, h, "POST", "/commands/dictation.start", nil)
	code, out := do(t, h, "POST", "/commands/dictation.stop", wav16k(1))
	if code != http.StatusBadGateway || out["take_id"] == nil {
		t.Fatalf("stop with no asr: %d %v", code, out)
	}
	_, out = do(t, h, "GET", "/takes", nil)
	take := out["takes"].([]any)[0].(map[string]any)
	if take["audio_file"] == "" || take["cleanup_path"] != "asr-failed" {
		t.Fatalf("failed take record: %v", take)
	}
}

// empty and tiny takes must never reach the recognizer: parakeet's
// pre-encode conv raises a raw onnx shape error on zero frames
// (device toast 2026-12-26). structured empty_take, take recorded.
func TestEmptyAndTinyTakesAreStructured(t *testing.T) {
	for _, seconds := range []float64{0, 0.05, 0.24} {
		h := testServer(t, asr.Fake{Text: "should not decode"})
		do(t, h, "POST", "/commands/dictation.start", nil)
		code, out := do(t, h, "POST", "/commands/dictation.stop", wav16k(seconds))
		if code != http.StatusUnprocessableEntity || out["code"] != "empty_take" || out["take_id"] == nil {
			t.Fatalf("%vs stop: %d %v, want 422 empty_take with take_id", seconds, code, out)
		}
		_, out = do(t, h, "GET", "/takes", nil)
		take := out["takes"].([]any)[0].(map[string]any)
		if take["cleanup_path"] != "empty-take" {
			t.Fatalf("%vs take record: %v", seconds, take)
		}
	}
}

// preview of an empty window is empty text, not an error.
func TestEmptyPreviewIsEmptyText(t *testing.T) {
	h := testServer(t, asr.Fake{Text: "should not decode"})
	for _, seconds := range []float64{0, 0.1} {
		code, out := do(t, h, "POST", "/commands/dictation.preview", wav16k(seconds))
		if code != 200 || out["text"] != "" || out["provisional"] != true {
			t.Fatalf("%vs preview: %d %v", seconds, code, out)
		}
	}
}

// silence long enough to decode is a normal take: recognizer runs,
// empty text back, no error.
func TestSilenceTakeDecodes(t *testing.T) {
	h := testServer(t, asr.Fake{Text: ""})
	do(t, h, "POST", "/commands/dictation.start", nil)
	code, out := do(t, h, "POST", "/commands/dictation.stop", wav16k(1))
	if code != 200 || out["text"] != "" || out["take_id"] == nil {
		t.Fatalf("silence stop: %d %v", code, out)
	}
}

func TestCleanupEndpointDivergenceGate(t *testing.T) {
	h := testServer(t, asr.Fake{})
	raw := "Push the la logos spec when you get a chance."
	good := `{"raw":"` + raw + `","llm_output":"` + raw + `"}`
	_, out := do(t, h, "POST", "/cleanup", []byte(good))
	if out["cleanup_path"] != "llm+rules" {
		t.Fatalf("good llm output: %v", out)
	}
	bad := `{"raw":"` + raw + `","llm_output":"Push the la.logos spec to GitHub and notify everyone."}`
	_, out = do(t, h, "POST", "/cleanup", []byte(bad))
	if out["cleanup_path"] != "fallback-divergence" ||
		!strings.Contains(out["text"].(string), "la.logos spec when") {
		t.Fatalf("bad llm output: %v", out)
	}
}

func TestGlossaryProposalEndpoints(t *testing.T) {
	h := testServer(t, asr.Fake{})
	code, out := do(t, h, "POST", "/glossary/proposals", []byte(`{"variant":"hard chats","canonical":"hardchats"}`))
	if code != http.StatusCreated {
		t.Fatalf("propose: %d %v", code, out)
	}
	id := out["id"].(string)
	_, out = do(t, h, "GET", "/glossary", nil)
	if _, ok := out["entries"].(map[string]any)["hard chats"]; ok {
		t.Fatal("pending proposal in glossary")
	}
	if code, _ := do(t, h, "POST", "/glossary/proposals/"+id+"/approve", nil); code != 200 {
		t.Fatalf("approve: %d", code)
	}
	_, out = do(t, h, "POST", "/cleanup", []byte(`{"raw":"the hard chats bouncer"}`))
	if out["text"] != "the hardchats bouncer" {
		t.Fatalf("approved entry not applied: %v", out)
	}
}
