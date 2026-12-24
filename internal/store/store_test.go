package store

import (
	"os"
	"path/filepath"
	"testing"
	"time"
)

func openTemp(t *testing.T) *Store {
	t.Helper()
	s, err := Open(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func TestGlossarySeededAndProposalFlow(t *testing.T) {
	s := openTemp(t)
	entries, version := s.Glossary()
	if entries["casu deck"] != "casu-deck" || version != 1 {
		t.Fatalf("seed glossary wrong: version %d, casu deck -> %q", version, entries["casu deck"])
	}

	p, err := s.Propose("Bownser", "bownser")
	if err != nil {
		t.Fatal(err)
	}
	// proposal alone writes nothing
	entries, version = s.Glossary()
	if _, ok := entries["bownser"]; ok || version != 1 {
		t.Fatal("pending proposal leaked into glossary")
	}

	if _, err := s.DecideProposal(p.ID, true); err != nil {
		t.Fatal(err)
	}
	entries, version = s.Glossary()
	if entries["bownser"] != "bownser" || version != 2 {
		t.Fatalf("after approve: version %d, bownser -> %q", version, entries["bownser"])
	}
	if _, err := s.DecideProposal(p.ID, true); err == nil {
		t.Fatal("double decision should fail")
	}

	p2, _ := s.Propose("hard chats", "hardchats")
	if _, err := s.DecideProposal(p2.ID, false); err != nil {
		t.Fatal(err)
	}
	entries, version = s.Glossary()
	if _, ok := entries["hard chats"]; ok || version != 2 {
		t.Fatal("rejected proposal leaked into glossary")
	}
}

func TestTakeRoundTripAndRetention(t *testing.T) {
	s := openTemp(t)
	now := time.Now().UTC()
	old := now.Add(-8 * 24 * time.Hour)

	fresh, err := s.SaveTake(Take{StartedAt: now, RawText: "hi", CleanedText: "hi"}, []byte("wav"))
	if err != nil {
		t.Fatal(err)
	}
	stale, err := s.SaveTake(Take{StartedAt: old, RawText: "old", CleanedText: "old"}, []byte("wav"))
	if err != nil {
		t.Fatal(err)
	}
	pinned, err := s.SaveTake(Take{StartedAt: old, RawText: "keep", CleanedText: "keep", AudioPinned: true}, []byte("wav"))
	if err != nil {
		t.Fatal(err)
	}

	takes, err := s.Takes(0)
	if err != nil || len(takes) != 3 {
		t.Fatalf("takes = %d, err %v", len(takes), err)
	}
	if takes[0].ID != fresh.ID {
		t.Fatal("takes not newest first")
	}

	deleted, err := s.SweepAudio(now)
	if err != nil || deleted != 1 {
		t.Fatalf("sweep deleted %d, err %v; want 1", deleted, err)
	}
	staleAfter, _ := s.Take(stale.ID)
	if staleAfter.AudioFile != "" || staleAfter.CleanedText != "old" {
		t.Fatal("swept take lost text or kept audio reference")
	}
	if _, err := os.Stat(filepath.Join(s.dir, "audio", stale.ID+".wav")); !os.IsNotExist(err) {
		t.Fatal("swept audio file still on disk")
	}
	pinnedAfter, _ := s.Take(pinned.ID)
	if pinnedAfter.AudioFile == "" {
		t.Fatal("pinned audio was swept")
	}
	freshAfter, _ := s.Take(fresh.ID)
	if freshAfter.AudioFile == "" {
		t.Fatal("fresh audio was swept")
	}
}
