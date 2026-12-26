// Package store persists la.logos state as plain inspectable files under
// one data directory: one JSON file per take, one wav per take while its
// audio is retained, and the glossary as a single JSON document. Text and
// metadata are kept forever; audio is kept 7 days rolling unless pinned
// (spec decision, 2026-12-17). Nothing leaves the machine.
package store

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"

	"github.com/casuconsulto/la-logos/internal/cleanup"
)

// AudioRetention is how long unpinned take audio is kept.
const AudioRetention = 7 * 24 * time.Hour

// StageOutput is one processor stage's output on a take
// (pipeline model, oz 2026-12-26). duplicated from
// internal/pipeline to keep store dependency-free of it;
// json shape is the contract.
type StageOutput struct {
	Stage string `json:"stage"`
	Text  string `json:"text"`
	Note  string `json:"note,omitempty"`
}

// Take is one dictation record. RawText is always kept alongside the
// cleaned text; cleanup is a view, not a replacement.
type Take struct {
	ID              string        `json:"id"`
	PipelineID      string        `json:"pipeline_id,omitempty"`
	StageOutputs    []StageOutput `json:"stage_outputs,omitempty"`
	StartedAt       time.Time     `json:"started_at"`
	StoppedAt       time.Time     `json:"stopped_at"`
	Mode            string        `json:"mode"` // hold | toggle
	TargetApp       string        `json:"target_app,omitempty"`
	RawText         string        `json:"raw_text"`
	CleanedText     string        `json:"cleaned_text"`
	CleanupPath     string        `json:"cleanup_path"`
	GlossaryVersion int           `json:"glossary_version"`
	AudioFile       string        `json:"audio_file,omitempty"` // basename under audio/, empty once swept
	AudioPinned     bool          `json:"audio_pinned"`
	DurationMS      int64         `json:"duration_ms,omitempty"`
	ASRDecodeMS     int64         `json:"asr_decode_ms,omitempty"`
}

// Proposal is a glossary addition waiting for oz's approval. Corrections
// become proposals, never silent writes.
type Proposal struct {
	ID        string    `json:"id"`
	Variant   string    `json:"variant"`
	Canonical string    `json:"canonical"`
	Status    string    `json:"status"` // pending | approved | rejected
	CreatedAt time.Time `json:"created_at"`
	DecidedAt time.Time `json:"decided_at,omitempty"`
}

type glossaryDoc struct {
	Version   int              `json:"version"`
	Entries   cleanup.Glossary `json:"entries"`
	Proposals []Proposal       `json:"proposals"`
}

// Store is the data directory. Safe for concurrent use.
type Store struct {
	dir string
	mu  sync.Mutex
	doc glossaryDoc
}

// Open creates the data directory layout if needed and loads (or seeds)
// the glossary.
func Open(dir string) (*Store, error) {
	for _, sub := range []string{"takes", "audio"} {
		if err := os.MkdirAll(filepath.Join(dir, sub), 0o755); err != nil {
			return nil, err
		}
	}
	s := &Store{dir: dir}
	path := filepath.Join(dir, "glossary.json")
	data, err := os.ReadFile(path)
	switch {
	case err == nil:
		if err := json.Unmarshal(data, &s.doc); err != nil {
			return nil, fmt.Errorf("glossary.json: %w", err)
		}
		if s.doc.Entries == nil {
			s.doc.Entries = cleanup.SeedGlossary()
		}
		// Seed merge: new seeded rules reach existing installs; entries
		// already present (oz-approved or edited) are never overwritten.
		merged := false
		for variant, canonical := range cleanup.SeedGlossary() {
			if _, ok := s.doc.Entries[variant]; !ok {
				s.doc.Entries[variant] = canonical
				merged = true
			}
		}
		if merged {
			s.doc.Version++
			if err := s.saveGlossaryLocked(); err != nil {
				return nil, err
			}
		}
	case os.IsNotExist(err):
		s.doc = glossaryDoc{Version: 1, Entries: cleanup.SeedGlossary()}
		if err := s.saveGlossaryLocked(); err != nil {
			return nil, err
		}
	default:
		return nil, err
	}
	return s, nil
}

func (s *Store) saveGlossaryLocked() error {
	data, err := json.MarshalIndent(s.doc, "", "  ")
	if err != nil {
		return err
	}
	return writeAtomic(filepath.Join(s.dir, "glossary.json"), append(data, '\n'))
}

func writeAtomic(path string, data []byte) error {
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, data, 0o644); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

func newID(prefix string) string {
	var b [6]byte
	_, _ = rand.Read(b[:])
	return prefix + time.Now().UTC().Format("20060102-150405") + "-" + hex.EncodeToString(b[:])
}

// Glossary returns a copy of the current entries and their version.
func (s *Store) Glossary() (cleanup.Glossary, int) {
	s.mu.Lock()
	defer s.mu.Unlock()
	out := make(cleanup.Glossary, len(s.doc.Entries))
	for k, v := range s.doc.Entries {
		out[k] = v
	}
	return out, s.doc.Version
}

// Propose records a pending glossary addition. It changes nothing until
// approved.
func (s *Store) Propose(variant, canonical string) (Proposal, error) {
	variant = strings.ToLower(strings.TrimSpace(variant))
	canonical = strings.ToLower(strings.TrimSpace(canonical))
	if variant == "" || canonical == "" {
		return Proposal{}, fmt.Errorf("variant and canonical are both required")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	p := Proposal{
		ID:        newID("prop-"),
		Variant:   variant,
		Canonical: canonical,
		Status:    "pending",
		CreatedAt: time.Now().UTC(),
	}
	s.doc.Proposals = append(s.doc.Proposals, p)
	if err := s.saveGlossaryLocked(); err != nil {
		return Proposal{}, err
	}
	return p, nil
}

// Proposals lists glossary proposals, oldest first.
func (s *Store) Proposals() []Proposal {
	s.mu.Lock()
	defer s.mu.Unlock()
	return append([]Proposal(nil), s.doc.Proposals...)
}

// DecideProposal approves or rejects a pending proposal. Approval is the
// only path that writes a glossary entry, and it bumps the version takes
// are stamped with.
func (s *Store) DecideProposal(id string, approve bool) (Proposal, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.doc.Proposals {
		p := &s.doc.Proposals[i]
		if p.ID != id {
			continue
		}
		if p.Status != "pending" {
			return Proposal{}, fmt.Errorf("proposal %s is already %s", id, p.Status)
		}
		p.DecidedAt = time.Now().UTC()
		if approve {
			p.Status = "approved"
			s.doc.Entries[p.Variant] = p.Canonical
			s.doc.Version++
		} else {
			p.Status = "rejected"
		}
		if err := s.saveGlossaryLocked(); err != nil {
			return Proposal{}, err
		}
		return *p, nil
	}
	return Proposal{}, fmt.Errorf("proposal %s not found", id)
}

// SaveTake writes a take record and, when audio is given, its wav.
// The take's ID is assigned here if empty.
func (s *Store) SaveTake(t Take, audio []byte) (Take, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if t.ID == "" {
		t.ID = newID("take-")
	}
	if len(audio) > 0 {
		name := t.ID + ".wav"
		if err := writeAtomic(filepath.Join(s.dir, "audio", name), audio); err != nil {
			return Take{}, err
		}
		t.AudioFile = name
	}
	if err := s.writeTakeLocked(t); err != nil {
		return Take{}, err
	}
	return t, nil
}

func (s *Store) writeTakeLocked(t Take) error {
	data, err := json.MarshalIndent(t, "", "  ")
	if err != nil {
		return err
	}
	return writeAtomic(filepath.Join(s.dir, "takes", t.ID+".json"), append(data, '\n'))
}

// Take returns one take by id.
func (s *Store) Take(id string) (Take, error) {
	if strings.ContainsAny(id, `/\`) {
		return Take{}, fmt.Errorf("take %s not found", id)
	}
	data, err := os.ReadFile(filepath.Join(s.dir, "takes", id+".json"))
	if err != nil {
		return Take{}, err
	}
	var t Take
	if err := json.Unmarshal(data, &t); err != nil {
		return Take{}, fmt.Errorf("take %s: %w", id, err)
	}
	return t, nil
}

// Takes lists takes newest first, capped at limit (<=0 means all).
func (s *Store) Takes(limit int) ([]Take, error) {
	entries, err := os.ReadDir(filepath.Join(s.dir, "takes"))
	if err != nil {
		return nil, err
	}
	var takes []Take
	for _, e := range entries {
		if e.IsDir() || !strings.HasSuffix(e.Name(), ".json") {
			continue
		}
		t, err := s.Take(strings.TrimSuffix(e.Name(), ".json"))
		if err != nil {
			return nil, err
		}
		takes = append(takes, t)
	}
	sort.Slice(takes, func(i, j int) bool {
		return takes[i].StartedAt.After(takes[j].StartedAt)
	})
	if limit > 0 && len(takes) > limit {
		takes = takes[:limit]
	}
	return takes, nil
}

// PinTake sets whether a take's audio is kept past the retention window.
func (s *Store) PinTake(id string, pinned bool) (Take, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	t, err := s.Take(id)
	if err != nil {
		return Take{}, err
	}
	t.AudioPinned = pinned
	if err := s.writeTakeLocked(t); err != nil {
		return Take{}, err
	}
	return t, nil
}

// SweepAudio deletes unpinned audio older than AudioRetention and clears
// the reference on the take record. Text and metadata stay. Returns how
// many audio files were deleted.
func (s *Store) SweepAudio(now time.Time) (int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	takes, err := s.Takes(0)
	if err != nil {
		return 0, err
	}
	deleted := 0
	for _, t := range takes {
		if t.AudioFile == "" || t.AudioPinned {
			continue
		}
		if now.Sub(t.StartedAt) <= AudioRetention {
			continue
		}
		if err := os.Remove(filepath.Join(s.dir, "audio", t.AudioFile)); err != nil && !os.IsNotExist(err) {
			return deleted, err
		}
		t.AudioFile = ""
		if err := s.writeTakeLocked(t); err != nil {
			return deleted, err
		}
		deleted++
	}
	return deleted, nil
}
