package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/casuconsulto/la-logos/internal/asr"
)

func TestWorkerCandidatesOrder(t *testing.T) {
	got := workerCandidates("", "/deck/modules/la.logos", "/cwd", "/home")
	want := []string{
		filepath.Join("/deck/modules/la.logos", "asr", "parakeet_worker.py"),
		filepath.Join("/deck/modules", "asr", "parakeet_worker.py"),
		filepath.Join("/deck", "asr", "parakeet_worker.py"),
		filepath.Join("/cwd", "asr", "parakeet_worker.py"),
		filepath.Join("/home", "Documents", "la-logos",
			"asr", "parakeet_worker.py"),
		filepath.Join("/home", "Documents", "la-logos-eval",
			"asr", "parakeet_worker.py"),
	}
	if len(got) != len(want) {
		t.Fatalf("got %v want %v", got, want)
	}
	for i := range want {
		if got[i] != want[i] {
			t.Fatalf("candidate %d: got %q want %q", i, got[i], want[i])
		}
	}
}

func TestWorkerCandidatesExplicitOnly(t *testing.T) {
	got := workerCandidates("/named/worker.py", "/mod", "/cwd", "/home")
	if len(got) != 1 || got[0] != "/named/worker.py" {
		t.Fatalf("explicit must be sole candidate, got %v", got)
	}
}

func TestResolveWorkerExplicitMissingFails(t *testing.T) {
	_, searched, err := resolveWorkerScript(
		filepath.Join(t.TempDir(), "nope.py"), t.TempDir())
	if err == nil {
		t.Fatal("missing explicit worker must fail")
	}
	if len(searched) != 1 {
		t.Fatalf("searched %v", searched)
	}
}

func TestExtractEmbeddedWorker(t *testing.T) {
	path := filepath.Join(t.TempDir(), "asr", "parakeet_worker.py")
	if err := extractEmbeddedWorker(path); err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if string(data) != string(asr.EmbeddedWorker) {
		t.Fatal("extracted worker differs from embedded")
	}
	// stale copy is overwritten, current copy left alone
	if err := os.WriteFile(path, []byte("stale"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := extractEmbeddedWorker(path); err != nil {
		t.Fatal(err)
	}
	data, _ = os.ReadFile(path)
	if !strings.Contains(string(data), "parakeet") &&
		string(data) != string(asr.EmbeddedWorker) {
		t.Fatal("stale worker not refreshed")
	}
}

func TestEmbeddedWorkerMatchesRepoScript(t *testing.T) {
	repo, err := os.ReadFile(filepath.Join(
		"..", "..", "asr", "parakeet_worker.py"))
	if err != nil {
		t.Fatal(err)
	}
	if string(repo) != string(asr.EmbeddedWorker) {
		t.Fatal("internal/asr/parakeet_worker.py drifted " +
			"from asr/parakeet_worker.py; copy the repo " +
			"script over the embedded one")
	}
}

func TestEmbeddedZipaWorkerMatchesRepoScript(t *testing.T) {
	repo, err := os.ReadFile(filepath.Join(
		"..", "..", "asr", "zipa_worker.py"))
	if err != nil {
		t.Fatal(err)
	}
	if string(repo) != string(asr.EmbeddedZipaWorker) {
		t.Fatal("internal/asr/zipa_worker.py drifted " +
			"from asr/zipa_worker.py; copy the repo " +
			"script over the embedded one")
	}
}

func TestEmbeddedStreamingWorkerMatchesRepoScript(t *testing.T) {
	repo, err := os.ReadFile(filepath.Join(
		"..", "..", "asr", "streaming_worker.py"))
	if err != nil {
		t.Fatal(err)
	}
	if string(repo) != string(asr.EmbeddedStreamingWorker) {
		t.Fatal("internal/asr/streaming_worker.py drifted " +
			"from asr/streaming_worker.py; copy the repo " +
			"script over the embedded one")
	}
}
