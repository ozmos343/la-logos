package server

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/casuconsulto/la-logos/internal/asr"
)

// speechSilence builds samples: loud sine-ish blocks and silence.
func speechSilence(parts ...float64) []int16 {
	// alternating speech/silence durations in seconds, speech first
	var out []int16
	for i, secs := range parts {
		n := int(secs * 16000)
		for j := 0; j < n; j++ {
			if i%2 == 0 {
				out = append(out, 8000)
			} else {
				out = append(out, 0)
			}
		}
	}
	return out
}

func TestSplitSegmentsAtSilence(t *testing.T) {
	// 3s speech, 1s silence, 3s speech
	segs := splitSegments(speechSilence(3, 1, 3))
	if len(segs) != 2 {
		t.Fatalf("segments = %d, want 2: %v", len(segs), segs)
	}
	if segs[0].start != 0 || segs[1].end != 7*16000 {
		t.Fatalf("coverage: %v", segs)
	}
	// seam sits in the silence (3s..4s)
	if segs[0].end < 3*16000 || segs[0].end > 4*16000 {
		t.Fatalf("first segment end %d outside silence", segs[0].end)
	}
}

func TestSplitSegmentsShortSpeechMergesAndSilenceIsOne(t *testing.T) {
	// 0.5s speech, 1s silence, 3s speech: short merges forward
	if segs := splitSegments(speechSilence(0.5, 1, 3)); len(segs) != 1 {
		t.Fatalf("short-merge segments = %d, want 1", len(segs))
	}
	// brief pause does not split
	if segs := splitSegments(speechSilence(3, 0.2, 3)); len(segs) != 1 {
		t.Fatalf("brief-pause segments = %d, want 1", len(segs))
	}
	// pure silence: one segment, recognizer answers empty
	if segs := splitSegments(make([]int16, 16000)); len(segs) != 1 {
		t.Fatalf("silence segments = %d, want 1", len(segs))
	}
	// 40s unbroken speech force-splits under the cap
	segs := splitSegments(speechSilence(40))
	if len(segs) < 3 {
		t.Fatalf("force-split segments = %d, want >=3", len(segs))
	}
	for _, s := range segs {
		if s.end-s.start > (chunkMaxSegment+2*chunkPad)*16 {
			t.Fatalf("segment over cap: %d samples", s.end-s.start)
		}
	}
}

type seqRecognizer struct{ n int }

func (s *seqRecognizer) Transcribe(_ context.Context, _ string) (asr.Result, error) {
	s.n++
	return asr.Result{Text: fmt.Sprintf("Segment %d here.", s.n), DecodeMS: 10}, nil
}
func (s *seqRecognizer) Ready() (bool, string) { return true, "seq" }
func (s *seqRecognizer) Close() error          { return nil }

func TestChunkedStopStreamsSegmentsInOrder(t *testing.T) {
	h := testServer(t, &seqRecognizer{})
	do(t, h, "POST", "/commands/dictation.start", nil)
	audio := encodeWav16(speechSilence(3, 1, 3, 1, 3))
	req := httptest.NewRequest("POST", "/commands/dictation.stop?chunked=1",
		bytes.NewReader(audio))
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	if rec.Code != http.StatusOK {
		t.Fatalf("chunked stop: %d %s", rec.Code, rec.Body)
	}
	var lines []map[string]any
	sc := bufio.NewScanner(strings.NewReader(rec.Body.String()))
	for sc.Scan() {
		var line map[string]any
		if err := json.Unmarshal(sc.Bytes(), &line); err != nil {
			t.Fatalf("ndjson line: %v", err)
		}
		lines = append(lines, line)
	}
	if len(lines) != 4 { // 3 segments + done
		t.Fatalf("lines = %d: %v", len(lines), lines)
	}
	joined := ""
	for i := 0; i < 3; i++ {
		if lines[i]["type"] != "segment" || int(lines[i]["index"].(float64)) != i {
			t.Fatalf("line %d out of order: %v", i, lines[i])
		}
		joined += lines[i]["text"].(string)
	}
	want := "segment 1 here. segment 2 here. segment 3 here."
	if joined != want {
		t.Fatalf("insertion-order join = %q, want %q", joined, want)
	}
	done := lines[3]
	if done["type"] != "done" || done["text"] != want || done["take_id"] == nil {
		t.Fatalf("done line: %v", done)
	}
	_, out := do(t, h, "GET", "/takes", nil)
	take := out["takes"].([]any)[0].(map[string]any)
	if take["cleaned_text"] != want || take["cleanup_path"] != "chunked" {
		t.Fatalf("take record: %v", take)
	}
}
