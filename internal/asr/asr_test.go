package asr

import (
	"context"
	"errors"
	"os/exec"
	"testing"
	"time"
)

func TestWorkerProtocol(t *testing.T) {
	if _, err := exec.LookPath("python3"); err != nil {
		t.Skip("python3 not available")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	w, err := StartWorker(ctx, "python3", "testdata/fake_worker.py")
	if err != nil {
		t.Fatal(err)
	}
	defer w.Close()

	if ready, _ := w.Ready(); !ready {
		t.Fatal("worker not ready after ping")
	}
	res, err := w.Transcribe(ctx, "whatever.wav")
	if err != nil {
		t.Fatal(err)
	}
	if res.Text != "Um the Casu Deck build broke la playa" || res.DecodeMS != 42 {
		t.Fatalf("unexpected result %+v", res)
	}
	// second request stays in sync
	if _, err := w.Transcribe(ctx, "whatever.wav"); err != nil {
		t.Fatal(err)
	}
	// empty_take code maps to the sentinel, not raw worker text,
	// and the protocol stays in sync after it
	if _, err := w.Transcribe(ctx, "empty.wav"); !errors.Is(err, ErrEmptyTake) {
		t.Fatalf("empty take err = %v, want ErrEmptyTake", err)
	}
	if _, err := w.Transcribe(ctx, "whatever.wav"); err != nil {
		t.Fatal(err)
	}
}

// regression 2026-12-26: dictation start sent stream_reset
// to parakeet because Worker itself satisfied
// StreamRecognizer. offline worker must not; wrapper must.
func TestOfflineWorkerIsNotStreaming(t *testing.T) {
	if _, ok := any(&Worker{}).(StreamRecognizer); ok {
		t.Fatal("*Worker satisfies StreamRecognizer; offline workers would get stream ops")
	}
	if _, ok := any(&StreamingWorker{}).(StreamRecognizer); !ok {
		t.Fatal("*StreamingWorker must satisfy StreamRecognizer")
	}
}
