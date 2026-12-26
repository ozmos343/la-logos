// Package pipeline is the voice-to-text host core (oz
// 2026-12-26): a pipeline is a definition -- a model, an
// ordered list of named processor stages (text-in/
// text-out), and a sink. dictation is one pipeline, not
// the product. processors and pipelines live in dispatch
// tables populated by declaration, never a hardcoded
// switch: the set is open (phoneme toy, ipa->words, next
// madness), and an unknown pipeline or stage fails loud
// instead of falling through silently.
package pipeline

import (
	"fmt"
	"sort"
	"strings"
	"sync"

	"github.com/casuconsulto/la-logos/internal/cleanup"
)

// Sink is where a pipeline's final text goes.
type Sink string

const (
	// SinkInsert renders in the overlay while talking and
	// inserts at the cursor on release (dictation).
	SinkInsert Sink = "insert"
	// SinkOverlay renders in the overlay only; nothing is
	// inserted anywhere. no built-in pipeline uses it
	// since oz 2026-12-26 (phoneme inserts like regular
	// transcription); kept for future overlay-only toys.
	SinkOverlay Sink = "overlay"
)

// Definition is one pipeline: model + stages + sink.
type Definition struct {
	ID          string   `json:"id"`
	Description string   `json:"description"`
	Model       string   `json:"model"`
	Stages      []string `json:"stages"`
	Sink        Sink     `json:"sink"`
	// Insert mirrors Sink == SinkInsert for clients that
	// only need the boolean.
	Insert bool `json:"insert"`
	// Available is false when the pipeline is defined but
	// its model is not wired/resident (phoneme before its
	// bench passes / model dir is set). starting an
	// unavailable pipeline fails loud with Reason.
	Available bool   `json:"available"`
	Reason    string `json:"reason,omitempty"`
	// Enabled is the runtime control switch (oz
	// 2026-12-26): disable refuses starts without
	// unloading the model; enable restores. distinct
	// from Available (model resident or not).
	Enabled bool `json:"enabled"`
}

// StageOutput is one processor stage's output on a take.
type StageOutput struct {
	Stage string `json:"stage"`
	Text  string `json:"text"`
	Note  string `json:"note,omitempty"`
}

// Input is what a stage sees: the running text plus the
// take's raw model output and glossary, so stages like
// divergence can compare against the source.
type Input struct {
	Text      string
	Raw       string
	LLMOutput string
	Glossary  cleanup.Glossary
}

// Stage is one named processor: text in, text out.
type Stage interface {
	Name() string
	Description() string
	Process(in Input) (text, note string, err error)
}

type stageFunc struct {
	name, desc string
	fn         func(Input) (string, string, error)
}

func (s stageFunc) Name() string        { return s.name }
func (s stageFunc) Description() string { return s.desc }
func (s stageFunc) Process(in Input) (string, string, error) {
	return s.fn(in)
}

// Registry is the dispatch table: pipelines and processor
// stages by name, populated by declaration.
type Registry struct {
	mu        sync.RWMutex
	pipelines map[string]Definition
	order     []string
	stages    map[string]Stage
}

func NewRegistry() *Registry {
	return &Registry{
		pipelines: map[string]Definition{},
		stages:    map[string]Stage{},
	}
}

// RegisterStage adds a processor stage. duplicate names
// are a programming error and fail loud.
func (r *Registry) RegisterStage(s Stage) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	if _, dup := r.stages[s.Name()]; dup {
		return fmt.Errorf("processor stage %q already registered", s.Name())
	}
	r.stages[s.Name()] = s
	return nil
}

// Register adds a pipeline definition. every named stage
// must already be registered; an unknown stage fails
// here, at declaration, not mid-take.
func (r *Registry) Register(def Definition) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	if def.ID == "" {
		return fmt.Errorf("pipeline id is required")
	}
	if _, dup := r.pipelines[def.ID]; dup {
		return fmt.Errorf("pipeline %q already registered", def.ID)
	}
	for _, name := range def.Stages {
		if _, ok := r.stages[name]; !ok {
			return fmt.Errorf("pipeline %q names unknown processor stage %q", def.ID, name)
		}
	}
	def.Insert = def.Sink == SinkInsert
	def.Enabled = true
	r.pipelines[def.ID] = def
	r.order = append(r.order, def.ID)
	return nil
}

// SetAvailable flips a pipeline's availability (model
// wired or not) with the reason clients surface.
func (r *Registry) SetAvailable(id string, available bool, reason string) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	def, ok := r.pipelines[id]
	if !ok {
		return fmt.Errorf("unknown pipeline %q", id)
	}
	def.Available = available
	def.Reason = reason
	r.pipelines[id] = def
	return nil
}

// SetEnabled flips the runtime control switch.
func (r *Registry) SetEnabled(id string, enabled bool) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	def, ok := r.pipelines[id]
	if !ok {
		return fmt.Errorf("unknown pipeline %q", id)
	}
	def.Enabled = enabled
	r.pipelines[id] = def
	return nil
}

// Get resolves a pipeline by id. unknown ids fail loud.
func (r *Registry) Get(id string) (Definition, error) {
	r.mu.RLock()
	defer r.mu.RUnlock()
	def, ok := r.pipelines[id]
	if !ok {
		return Definition{}, fmt.Errorf("unknown pipeline %q (known: %s)",
			id, strings.Join(r.order, ", "))
	}
	return def, nil
}

// List returns pipeline definitions in declaration order.
func (r *Registry) List() []Definition {
	r.mu.RLock()
	defer r.mu.RUnlock()
	out := make([]Definition, 0, len(r.order))
	for _, id := range r.order {
		out = append(out, r.pipelines[id])
	}
	return out
}

// StageInfo is the enumerable view of a processor stage.
type StageInfo struct {
	Name        string `json:"name"`
	Description string `json:"description"`
}

// Stages returns registered processor stages, name-sorted.
func (r *Registry) Stages() []StageInfo {
	r.mu.RLock()
	defer r.mu.RUnlock()
	out := make([]StageInfo, 0, len(r.stages))
	for _, s := range r.stages {
		out = append(out, StageInfo{s.Name(), s.Description()})
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Name < out[j].Name })
	return out
}

// Result is one pipeline run over model output.
type Result struct {
	Pipeline string
	Text     string
	Stages   []StageOutput
	// CleanupPath is the dictation-era path label the
	// divergence stage reports (rules-only / llm+rules /
	// fallback-divergence); empty for pipelines without
	// that stage.
	CleanupPath string
}

// Run executes a pipeline's stages in order over raw model
// output. llmOutput, when present, is the optional async
// cleanup model's edit: the cleanup stage starts from it
// and the divergence stage gates it, exactly the
// pre-pipeline Clean() behavior.
func (r *Registry) Run(id, raw, llmOutput string, glossary cleanup.Glossary) (Result, error) {
	def, err := r.Get(id)
	if err != nil {
		return Result{}, err
	}
	text := raw
	if llmOutput != "" {
		text = llmOutput
	}
	res := Result{Pipeline: def.ID}
	for _, name := range def.Stages {
		r.mu.RLock()
		stage := r.stages[name]
		r.mu.RUnlock()
		out, note, err := stage.Process(Input{
			Text: text, Raw: raw, LLMOutput: llmOutput, Glossary: glossary,
		})
		if err != nil {
			return Result{}, fmt.Errorf("pipeline %q stage %q: %w", id, name, err)
		}
		text = out
		res.Stages = append(res.Stages, StageOutput{Stage: name, Text: out, Note: note})
		if name == StageDivergence {
			res.CleanupPath = note
		}
	}
	res.Text = text
	return res, nil
}

// built-in stage names.
const (
	StageCleanup    = "cleanup"
	StageGlossary   = "glossary"
	StageLowercase  = "lowercase"
	StageDivergence = "divergence"
	StageIPA        = "ipa"
	StageIPAWords   = "ipa-words"
)

// DefaultRegistry declares the built-in stages and
// pipelines. dictation is available (parakeet is the
// brain's resident model); phoneme and ipa-words are
// defined but unavailable until the phoneme model bench
// passes and a model dir is wired -- starting them fails
// loud with the reason, never silently.
func DefaultRegistry() *Registry {
	r := NewRegistry()
	stages := []Stage{
		stageFunc{StageCleanup,
			"punctuation normalization (rules own punctuation)",
			func(in Input) (string, string, error) {
				return cleanup.NormalizePunctuation(in.Text), "", nil
			}},
		stageFunc{StageGlossary,
			"glossary substitution + fuzzy phonetic matching",
			func(in Input) (string, string, error) {
				return in.Glossary.ApplyGlossary(in.Text), "", nil
			}},
		stageFunc{StageLowercase,
			"deterministic lowercase everything, no exceptions",
			func(in Input) (string, string, error) {
				return strings.ToLower(in.Text), "", nil
			}},
		stageFunc{StageDivergence,
			"llm divergence gate: fall back to rules-only if the model wandered",
			func(in Input) (string, string, error) {
				if in.LLMOutput == "" {
					return in.Text, cleanup.PathRulesOnly, nil
				}
				if in.Glossary.DivergenceOK(in.Raw, in.Text) {
					return in.Text, cleanup.PathLLMRules, nil
				}
				return in.Glossary.RulesOnly(in.Raw), cleanup.PathFallback, nil
			}},
		stageFunc{StageIPA,
			"ipa passthrough: phoneme model output is already ipa; trim only",
			func(in Input) (string, string, error) {
				return strings.TrimSpace(in.Text), "", nil
			}},
		stageFunc{StageIPAWords,
			"ipa -> nearest english words (madness pipeline; lexicon stage)",
			func(in Input) (string, string, error) {
				return IPAWords(in.Text), "", nil
			}},
	}
	for _, s := range stages {
		if err := r.RegisterStage(s); err != nil {
			panic(err)
		}
	}
	defs := []Definition{
		{
			ID:          "dictation",
			Description: "hold caps, speak, release: cleaned lowercase text at the cursor",
			Model:       "parakeet",
			Stages:      []string{StageCleanup, StageGlossary, StageLowercase, StageDivergence},
			Sink:        SinkInsert,
			Available:   true,
		},
		{
			ID:          "streaming",
			Description: "tokens stream live to the overlay, formatted segments insert at silence boundaries",
			Model:       "zipformer-streaming",
			Stages:      []string{StageCleanup, StageGlossary, StageLowercase, StageDivergence},
			Sink:        SinkInsert,
			Available:   false,
			Reason:      "streaming model dir not set: set [logos] streaming_model_dir (bench passed, eval/streaming-report.md)",
		},
		{
			ID:          "phoneme",
			Description: "live ipa phoneme stream in the overlay, phonemes insert at cursor on release (toy)",
			Model:       "zipa",
			Stages:      []string{StageIPA},
			Sink:        SinkInsert,
			Available:   false,
			Reason:      "phoneme model dir not set: set [logos] phoneme_model_dir (zipa bench passed, eval/phoneme-report.md)",
		},
		{
			ID:          "ipa-words",
			Description: "phoneme model -> ipa -> nearest english words, insert at cursor on release",
			Model:       "zipa",
			Stages:      []string{StageIPA, StageIPAWords},
			Sink:        SinkInsert,
			Available:   false,
			Reason:      "phoneme model dir not set: set [logos] phoneme_model_dir (zipa bench passed, eval/phoneme-report.md)",
		},
	}
	for _, def := range defs {
		if err := r.Register(def); err != nil {
			panic(err)
		}
	}
	return r
}
