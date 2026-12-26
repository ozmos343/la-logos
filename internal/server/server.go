// Package server is the brain's command surface. Dictation is commands
// in a registry, the same shape casu-deck uses: keybinds, palette, and
// cheatsheet are views of the registry, and hold-to-talk is just the
// press edge bound to dictation.start and the release edge bound to
// dictation.stop. The standalone shell and a future deck module drive
// the identical endpoints. See docs/shell-contract.md.
package server

import (
	"context"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/casuconsulto/la-logos/internal/asr"
	"github.com/casuconsulto/la-logos/internal/pipeline"
	"github.com/casuconsulto/la-logos/internal/store"
)

// Command is one registry entry.
type Command struct {
	Name        string `json:"name"`
	Description string `json:"description"`
	Method      string `json:"method"`
	Path        string `json:"path"`
}

// CommandsFor builds the command registry from pipeline
// definitions: one start/stop/cancel/preview quartet per
// pipeline, so a keybind selects a pipeline by naming its
// commands. dictation.* is the default pipeline's quartet,
// unchanged from the pre-pipeline surface.
func CommandsFor(defs []pipeline.Definition) []Command {
	var out []Command
	for _, def := range defs {
		base := "/commands/" + def.ID
		out = append(out,
			Command{def.ID + ".start", "start a " + def.ID + " take (press edge)", "POST", base + ".start"},
			Command{def.ID + ".stop", "stop the " + def.ID + " take, run its pipeline, return final text (release edge)", "POST", base + ".stop"},
			Command{def.ID + ".cancel", "discard the current " + def.ID + " take (esc)", "POST", base + ".cancel"},
			Command{def.ID + ".preview", "provisional " + def.ID + " output of the last <=12s window, nothing stored", "POST", base + ".preview"},
		)
		if def.Model == "zipformer-streaming" {
			out = append(out, Command{def.ID + ".feed",
				"feed a wav chunk to the streaming recognizer; returns live partial + closed formatted segments",
				"POST", base + ".feed"})
		}
	}
	return out
}

// Server holds brain state: at most one take recording at a time.
type Server struct {
	store *store.Store
	asr   asr.Recognizer
	// pipelines is the definition registry; models is the
	// model dispatch table (model name -> resident
	// recognizer). models swap by task behind the
	// recognizer interface; a pipeline whose model is not
	// registered is unavailable and fails loud at start.
	pipelines *pipeline.Registry
	models    map[string]asr.Recognizer
	// loader + last load config per model: runtime
	// control messages (control.go), no brain restart.
	loader       ModelLoader
	modelConfigs map[string]ModelConfig
	// tmpDir holds wav bodies while the recognizer reads them.
	tmpDir string

	mu        sync.Mutex
	recording *recording
}

type recording struct {
	startedAt time.Time
	mode      string
	targetApp string
	pipeline  string
	// streaming take accumulators: raw/cleaned segment
	// parts inserted so far, per-stage parts for the
	// take record.
	rawParts     []string
	cleanedParts []string
	stageParts   map[string][]string
	decodeMS     int64
}

func New(st *store.Store, rec asr.Recognizer, tmpDir string) (*Server, error) {
	if err := os.MkdirAll(tmpDir, 0o755); err != nil {
		return nil, err
	}
	return &Server{
		store: st, asr: rec, tmpDir: tmpDir,
		pipelines: pipeline.DefaultRegistry(),
		models:    map[string]asr.Recognizer{"parakeet": rec},
	}, nil
}

// RegisterModel wires a resident recognizer under a model
// name and marks every pipeline using it available. this
// is the model-swap seam: phoneme (zipa) registers here
// when its bench passes and a model dir is set.
func (s *Server) RegisterModel(name string, rec asr.Recognizer) {
	s.mu.Lock()
	s.models[name] = rec
	s.mu.Unlock()
	for _, def := range s.pipelines.List() {
		if def.Model == name {
			_ = s.pipelines.SetAvailable(def.ID, true, "")
		}
	}
}

func (s *Server) recognizerFor(def pipeline.Definition) (asr.Recognizer, error) {
	s.mu.Lock()
	rec, ok := s.models[def.Model]
	s.mu.Unlock()
	if !ok {
		return nil, fmt.Errorf("pipeline %q model %q not wired: %s", def.ID, def.Model, def.Reason)
	}
	return rec, nil
}

func stageOutputs(res pipeline.Result) []store.StageOutput {
	out := make([]store.StageOutput, len(res.Stages))
	for i, st := range res.Stages {
		out[i] = store.StageOutput{Stage: st.Stage, Text: st.Text, Note: st.Note}
	}
	return out
}

// Handler returns the brain's http routes. The brain binds loopback only;
// there is no auth because nothing off-machine can reach it, and audio
// never leaves the machine.
func (s *Server) Handler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /status", s.handleStatus)
	mux.HandleFunc("GET /commands", s.handleCommands)
	mux.HandleFunc("GET /pipelines", s.handlePipelines)
	mux.HandleFunc("GET /processors", s.handleProcessors)
	// one generic command route: {pipeline}.start|stop|
	// cancel|preview. dictation.* resolves through the
	// same dispatch table as every other pipeline.
	mux.HandleFunc("POST /commands/{command}", s.handleCommand)
	mux.HandleFunc("POST /cleanup", s.handleCleanup)
	mux.HandleFunc("POST /control", s.handleControl)
	mux.HandleFunc("GET /takes", s.handleTakes)
	mux.HandleFunc("GET /takes/{id}", s.handleTake)
	mux.HandleFunc("POST /takes/{id}/pin", s.handlePin)
	mux.HandleFunc("GET /glossary", s.handleGlossary)
	mux.HandleFunc("POST /glossary/proposals", s.handlePropose)
	mux.HandleFunc("GET /glossary/proposals", s.handleProposals)
	mux.HandleFunc("POST /glossary/proposals/{id}/approve", s.decide(true))
	mux.HandleFunc("POST /glossary/proposals/{id}/reject", s.decide(false))
	return mux
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func writeError(w http.ResponseWriter, status int, err error) {
	writeJSON(w, status, map[string]string{"error": err.Error()})
}

func (s *Server) handleStatus(w http.ResponseWriter, r *http.Request) {
	ready, asrState := s.asr.Ready()
	_, version := s.store.Glossary()
	s.mu.Lock()
	state := "idle"
	if s.recording != nil {
		state = "recording"
	}
	s.mu.Unlock()
	writeJSON(w, http.StatusOK, map[string]any{
		"state":            state,
		"asr_ready":        ready,
		"asr":              asrState,
		"glossary_version": version,
		"pipelines":        s.pipelines.List(),
		"processors":       s.pipelines.Stages(),
	})
}

func (s *Server) handleCommands(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, map[string]any{"commands": CommandsFor(s.pipelines.List())})
}

func (s *Server) handlePipelines(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, map[string]any{"pipelines": s.pipelines.List()})
}

func (s *Server) handleProcessors(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, map[string]any{"processors": s.pipelines.Stages()})
}

// handleCommand dispatches {pipeline}.{verb} through the
// pipeline registry. unknown pipeline or verb fails loud.
func (s *Server) handleCommand(w http.ResponseWriter, r *http.Request) {
	command := r.PathValue("command")
	id, verb, ok := strings.Cut(command, ".")
	if !ok {
		writeError(w, http.StatusNotFound, fmt.Errorf("unknown command %q", command))
		return
	}
	def, err := s.pipelines.Get(id)
	if err != nil {
		writeError(w, http.StatusNotFound, err)
		return
	}
	switch verb {
	case "start":
		s.handleStart(w, r, def)
	case "stop":
		s.handleStop(w, r, def)
	case "cancel":
		s.handleCancel(w, r, def)
	case "preview":
		s.handlePreview(w, r, def)
	case "feed":
		s.handleFeed(w, r, def)
	default:
		writeError(w, http.StatusNotFound, fmt.Errorf("unknown command %q", command))
	}
}

type startRequest struct {
	Mode      string `json:"mode"` // hold | toggle
	TargetApp string `json:"target_app,omitempty"`
	Pipeline  string `json:"pipeline,omitempty"`
}

func (s *Server) handleStart(w http.ResponseWriter, r *http.Request, def pipeline.Definition) {
	var req startRequest
	if r.ContentLength > 0 {
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			writeError(w, http.StatusBadRequest, err)
			return
		}
	}
	if req.Mode == "" {
		req.Mode = "hold"
	}
	if req.Mode != "hold" && req.Mode != "toggle" {
		writeError(w, http.StatusBadRequest, fmt.Errorf("mode must be hold or toggle"))
		return
	}
	if req.Pipeline != "" && req.Pipeline != def.ID {
		writeError(w, http.StatusBadRequest, fmt.Errorf("pipeline %q does not match command pipeline %q", req.Pipeline, def.ID))
		return
	}
	if !def.Enabled {
		writeError(w, http.StatusServiceUnavailable, fmt.Errorf("pipeline %q disabled by control message; enable it to start", def.ID))
		return
	}
	if !def.Available {
		writeError(w, http.StatusServiceUnavailable, fmt.Errorf("pipeline %q unavailable: %s", def.ID, def.Reason))
		return
	}
	recog, err := s.recognizerFor(def)
	if err != nil {
		writeError(w, http.StatusServiceUnavailable, err)
		return
	}
	// reset only streaming pipelines: offline workers
	// (parakeet/zipa) don't implement stream ops.
	if def.Model == "zipformer-streaming" {
		sr, ok := recog.(asr.StreamRecognizer)
		if !ok {
			writeError(w, http.StatusServiceUnavailable, fmt.Errorf("pipeline %q model %q is not a streaming recognizer; check the streaming model directory", def.ID, def.Model))
			return
		}
		ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
		err := sr.StreamReset(ctx)
		cancel()
		if err != nil {
			writeError(w, http.StatusBadGateway, fmt.Errorf("pipeline %q model %q stream reset failed: %v; check the streaming model directory", def.ID, def.Model, err))
			return
		}
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.recording != nil {
		writeError(w, http.StatusConflict, fmt.Errorf("a take is already recording"))
		return
	}
	s.recording = &recording{startedAt: time.Now().UTC(), mode: req.Mode, targetApp: req.TargetApp, pipeline: def.ID}
	writeJSON(w, http.StatusOK, map[string]any{
		"state": "recording", "mode": req.Mode,
		"pipeline": def.ID, "sink": def.Sink, "insert": def.Insert,
	})
}

func (s *Server) handleCancel(w http.ResponseWriter, r *http.Request, def pipeline.Definition) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.recording == nil {
		writeError(w, http.StatusConflict, fmt.Errorf("no take is recording"))
		return
	}
	s.recording = nil
	writeJSON(w, http.StatusOK, map[string]any{"state": "idle", "discarded": true, "pipeline": def.ID})
}

// readWavBody stores the request's wav body in a temp file for the
// recognizer and returns its path, bytes, and duration.
func (s *Server) readWavBody(r *http.Request) (path string, audio []byte, durationMS int64, err error) {
	audio, err = io.ReadAll(io.LimitReader(r.Body, 256<<20))
	if err != nil {
		return "", nil, 0, err
	}
	if len(audio) == 0 {
		return "", nil, 0, fmt.Errorf("request body must be the take's wav audio")
	}
	f, err := os.CreateTemp(s.tmpDir, "take-*.wav")
	if err != nil {
		return "", nil, 0, err
	}
	if _, err := f.Write(audio); err != nil {
		f.Close()
		return "", nil, 0, err
	}
	if err := f.Close(); err != nil {
		return "", nil, 0, err
	}
	return f.Name(), audio, wavDurationMS(audio), nil
}

// handleStop is the release edge: wav in, cleaned text out, take stored.
// Insertion failure handling is the shell's; the text is in the response
// and in the take record either way, never silently lost.
func (s *Server) handleStop(w http.ResponseWriter, r *http.Request, def pipeline.Definition) {
	s.mu.Lock()
	rec := s.recording
	s.recording = nil
	s.mu.Unlock()
	if rec == nil {
		writeError(w, http.StatusConflict, fmt.Errorf("no take is recording; send %s.start first", def.ID))
		return
	}
	if rec.pipeline != def.ID {
		writeError(w, http.StatusConflict, fmt.Errorf("recording pipeline is %q, stop named %q", rec.pipeline, def.ID))
		return
	}
	path, audio, durationMS, err := s.readWavBody(r)
	if err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	defer os.Remove(path)

	// empty/near-empty audio never reaches the recognizer: parakeet's
	// pre-encode conv raises a raw onnx shape error on zero frames.
	// structured empty_take instead; module says it in plain language.
	if wavSamples(audio) < asr.MinSamples {
		s.saveEmptyTake(w, rec, audio, durationMS)
		return
	}

	if def.Model == "zipformer-streaming" {
		s.handleStopStreaming(w, r, rec, def, path, audio, durationMS)
		return
	}

	// chunked final decode (option, default off module-side):
	// ?chunked=1 streams ndjson segment lines as each silence-
	// bounded segment decodes, then a done line with the joined
	// text. the module inserts segments in order as they land.
	if r.URL.Query().Get("chunked") == "1" {
		s.handleStopChunked(w, r, rec, def, audio, durationMS)
		return
	}

	recog, err := s.recognizerFor(def)
	if err != nil {
		writeError(w, http.StatusServiceUnavailable, err)
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 120*time.Second)
	defer cancel()
	result, err := recog.Transcribe(ctx, path)
	if errors.Is(err, asr.ErrEmptyTake) {
		s.saveEmptyTake(w, rec, audio, durationMS)
		return
	}
	if err != nil {
		// Loud failure, audio kept in the take record so nothing is lost.
		take, saveErr := s.store.SaveTake(store.Take{
			StartedAt: rec.startedAt, StoppedAt: time.Now().UTC(),
			Mode: rec.mode, TargetApp: rec.targetApp, PipelineID: def.ID,
			CleanupPath: "asr-failed", DurationMS: durationMS,
		}, audio)
		if saveErr != nil {
			writeError(w, http.StatusInternalServerError, saveErr)
			return
		}
		writeJSON(w, http.StatusBadGateway, map[string]any{
			"error": err.Error(), "take_id": take.ID,
		})
		return
	}

	glossary, version := s.store.Glossary()
	run, err := s.pipelines.Run(def.ID, result.Text, "", glossary)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	cleaned, cleanupPath := run.Text, run.CleanupPath
	take, err := s.store.SaveTake(store.Take{
		StartedAt: rec.startedAt, StoppedAt: time.Now().UTC(),
		Mode: rec.mode, TargetApp: rec.targetApp, PipelineID: def.ID,
		StageOutputs: stageOutputs(run),
		RawText:      result.Text, CleanedText: cleaned, CleanupPath: cleanupPath,
		GlossaryVersion: version, DurationMS: durationMS, ASRDecodeMS: result.DecodeMS,
	}, audio)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]any{
		"take_id":      take.ID,
		"pipeline":     def.ID,
		"sink":         def.Sink,
		"insert":       def.Insert,
		"stages":       run.Stages,
		"text":         cleaned,
		"raw_text":     result.Text,
		"cleanup_path": cleanupPath,
		"decode_ms":    result.DecodeMS,
	})
}

// handleStopChunked decodes silence-bounded segments in order,
// streaming one ndjson line per segment (flushed) so the module can
// insert as text lands instead of waiting out the whole decode.
// non-final segment text carries its trailing space. the take record
// is the joined text, same as the one-block path. a mid-stream asr
// failure saves what decoded, names the error in a final line, and
// never pretends the take completed.
func (s *Server) handleStopChunked(w http.ResponseWriter, r *http.Request, rec *recording, def pipeline.Definition, audio []byte, durationMS int64) {
	samples := wavSamples16(audio)
	segments := splitSegments(samples)
	flusher, _ := w.(http.Flusher)
	w.Header().Set("Content-Type", "application/x-ndjson")
	w.WriteHeader(http.StatusOK)
	enc := json.NewEncoder(w)
	emit := func(v map[string]any) {
		_ = enc.Encode(v)
		if flusher != nil {
			flusher.Flush()
		}
	}

	recog, err := s.recognizerFor(def)
	if err != nil {
		writeError(w, http.StatusServiceUnavailable, err)
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 300*time.Second)
	defer cancel()
	glossary, version := s.store.Glossary()
	var rawParts, cleanedParts []string
	stageParts := map[string][]string{}
	var totalDecodeMS int64
	var decodeErr error
	for i, seg := range segments {
		segAudio := encodeWav16(samples[seg.start:seg.end])
		f, err := os.CreateTemp(s.tmpDir, "segment-*.wav")
		if err != nil {
			decodeErr = err
			break
		}
		_, _ = f.Write(segAudio)
		_ = f.Close()
		result, err := recog.Transcribe(ctx, f.Name())
		os.Remove(f.Name())
		if err != nil {
			decodeErr = err
			break
		}
		totalDecodeMS += result.DecodeMS
		run, err := s.pipelines.Run(def.ID, result.Text, "", glossary)
		if err != nil {
			decodeErr = err
			break
		}
		cleaned := run.Text
		for _, st := range run.Stages {
			stageParts[st.Stage] = append(stageParts[st.Stage], strings.TrimSpace(st.Text))
		}
		rawParts = append(rawParts, strings.TrimSpace(result.Text))
		cleanedParts = append(cleanedParts, strings.TrimSpace(cleaned))
		text := strings.TrimSpace(cleaned)
		if text != "" && i < len(segments)-1 {
			text += " "
		}
		emit(map[string]any{
			"type": "segment", "index": i, "segments": len(segments),
			"pipeline": def.ID, "sink": def.Sink, "insert": def.Insert,
			"stages": run.Stages,
			"text":   text, "raw_text": result.Text,
			"decode_ms": result.DecodeMS,
		})
	}
	rawText := strings.Join(nonEmpty(rawParts), " ")
	cleanedText := strings.Join(nonEmpty(cleanedParts), " ")
	cleanupPath := "chunked"
	if decodeErr != nil {
		cleanupPath = "asr-failed"
	}
	var takeStages []store.StageOutput
	for _, name := range def.Stages {
		takeStages = append(takeStages, store.StageOutput{
			Stage: name, Text: strings.Join(nonEmpty(stageParts[name]), " "),
		})
	}
	take, saveErr := s.store.SaveTake(store.Take{
		StartedAt: rec.startedAt, StoppedAt: time.Now().UTC(),
		Mode: rec.mode, TargetApp: rec.targetApp, PipelineID: def.ID,
		StageOutputs: takeStages,
		RawText:      rawText, CleanedText: cleanedText, CleanupPath: cleanupPath,
		GlossaryVersion: version, DurationMS: durationMS, ASRDecodeMS: totalDecodeMS,
	}, audio)
	if saveErr != nil {
		emit(map[string]any{"type": "error", "error": saveErr.Error()})
		return
	}
	if decodeErr != nil {
		emit(map[string]any{
			"type": "error", "error": decodeErr.Error(),
			"take_id": take.ID, "text": cleanedText,
		})
		return
	}
	emit(map[string]any{
		"type": "done", "take_id": take.ID, "text": cleanedText,
		"pipeline": def.ID, "sink": def.Sink, "insert": def.Insert,
		"stages":   takeStages,
		"raw_text": rawText, "cleanup_path": cleanupPath,
		"decode_ms": totalDecodeMS, "segments": len(segments),
	})
}

func nonEmpty(parts []string) []string {
	out := parts[:0]
	for _, p := range parts {
		if p != "" {
			out = append(out, p)
		}
	}
	return out
}

// saveEmptyTake records the empty take and answers the structured
// empty_take error (422, code field) instead of raw worker text.
func (s *Server) saveEmptyTake(w http.ResponseWriter, rec *recording, audio []byte, durationMS int64) {
	take, err := s.store.SaveTake(store.Take{
		StartedAt: rec.startedAt, StoppedAt: time.Now().UTC(),
		Mode: rec.mode, TargetApp: rec.targetApp, PipelineID: rec.pipeline,
		CleanupPath: "empty-take", DurationMS: durationMS,
	}, audio)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	writeJSON(w, http.StatusUnprocessableEntity, map[string]any{
		"error": "empty_take", "code": "empty_take", "take_id": take.ID,
	})
}

// formatSegments runs raw streaming segments through the
// pipeline stages and accumulates them on the recording.
// returns formatted segment texts (trailing space each:
// more speech follows).
func (s *Server) formatSegments(rec *recording, def pipeline.Definition, rawSegments []string) ([]string, error) {
	glossary, _ := s.store.Glossary()
	out := []string{}
	if rec.stageParts == nil {
		rec.stageParts = map[string][]string{}
	}
	for _, raw := range rawSegments {
		raw = strings.TrimSpace(raw)
		if raw == "" {
			continue
		}
		run, err := s.pipelines.Run(def.ID, raw, "", glossary)
		if err != nil {
			return nil, err
		}
		for _, st := range run.Stages {
			rec.stageParts[st.Stage] = append(rec.stageParts[st.Stage], strings.TrimSpace(st.Text))
		}
		rec.rawParts = append(rec.rawParts, raw)
		cleaned := strings.TrimSpace(run.Text)
		rec.cleanedParts = append(rec.cleanedParts, cleaned)
		if cleaned != "" {
			out = append(out, cleaned+" ")
		}
	}
	return out, nil
}

// handleFeed is the streaming pipeline's live edge: a wav
// chunk of new audio in, live partial (formatted through
// the stages, overlay only) plus any endpoint-closed
// formatted segments out. the module inserts segments as
// they land; nothing here is stored until stop.
func (s *Server) handleFeed(w http.ResponseWriter, r *http.Request, def pipeline.Definition) {
	s.mu.Lock()
	rec := s.recording
	s.mu.Unlock()
	if rec == nil || rec.pipeline != def.ID {
		writeError(w, http.StatusConflict, fmt.Errorf("no %s take is recording; send %s.start first", def.ID, def.ID))
		return
	}
	recog, err := s.recognizerFor(def)
	if err != nil {
		writeError(w, http.StatusServiceUnavailable, err)
		return
	}
	sr, ok := recog.(asr.StreamRecognizer)
	if !ok {
		writeError(w, http.StatusBadRequest, fmt.Errorf("pipeline %q model %q is not a streaming recognizer", def.ID, def.Model))
		return
	}
	path, _, _, err := s.readWavBody(r)
	if err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	defer os.Remove(path)
	ctx, cancel := context.WithTimeout(r.Context(), 30*time.Second)
	defer cancel()
	res, err := sr.StreamFeed(ctx, path)
	if err != nil {
		writeError(w, http.StatusBadGateway, err)
		return
	}
	rec.decodeMS += res.DecodeMS
	segments, err := s.formatSegments(rec, def, res.Segments)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	partial := ""
	if strings.TrimSpace(res.Partial) != "" {
		glossary, _ := s.store.Glossary()
		run, err := s.pipelines.Run(def.ID, res.Partial, "", glossary)
		if err == nil {
			partial = strings.TrimSpace(run.Text)
		}
	}
	joined := strings.Join(nonEmpty(append(
		append([]string{}, rec.cleanedParts...), partial)), " ")
	writeJSON(w, http.StatusOK, map[string]any{
		"pipeline": def.ID, "sink": def.Sink, "insert": def.Insert,
		"partial": partial, "segments": segments,
		"text": joined, "provisional": true,
		"decode_ms": res.DecodeMS,
	})
}

// handleStopStreaming closes a streaming take: flush the
// recognizer tail, format the final segment, save the take
// (joined segments), return final segment for insertion.
// ?final_replace=1 additionally runs parakeet dictation
// over the full wav and returns replace_text: the module
// may swap the streamed insertion for the accurate one.
func (s *Server) handleStopStreaming(w http.ResponseWriter, r *http.Request, rec *recording, def pipeline.Definition, path string, audio []byte, durationMS int64) {
	recog, err := s.recognizerFor(def)
	if err != nil {
		writeError(w, http.StatusServiceUnavailable, err)
		return
	}
	sr, ok := recog.(asr.StreamRecognizer)
	if !ok {
		writeError(w, http.StatusBadRequest, fmt.Errorf("pipeline %q model %q is not a streaming recognizer", def.ID, def.Model))
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 120*time.Second)
	defer cancel()
	res, err := sr.StreamFlush(ctx)
	if err != nil {
		take, saveErr := s.store.SaveTake(store.Take{
			StartedAt: rec.startedAt, StoppedAt: time.Now().UTC(),
			Mode: rec.mode, TargetApp: rec.targetApp, PipelineID: def.ID,
			CleanupPath: "asr-failed", DurationMS: durationMS,
		}, audio)
		if saveErr != nil {
			writeError(w, http.StatusInternalServerError, saveErr)
			return
		}
		writeJSON(w, http.StatusBadGateway, map[string]any{
			"error": err.Error(), "take_id": take.ID,
		})
		return
	}
	rec.decodeMS += res.DecodeMS
	segments, err := s.formatSegments(rec, def, res.Segments)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	// final segment carries no trailing space requirement;
	// keep the space shape uniform for the inserter.
	rawText := strings.Join(nonEmpty(rec.rawParts), " ")
	cleanedText := strings.Join(nonEmpty(rec.cleanedParts), " ")
	var takeStages []store.StageOutput
	for _, name := range def.Stages {
		takeStages = append(takeStages, store.StageOutput{
			Stage: name, Text: strings.Join(nonEmpty(rec.stageParts[name]), " "),
		})
	}
	_, version := s.store.Glossary()
	take, err := s.store.SaveTake(store.Take{
		StartedAt: rec.startedAt, StoppedAt: time.Now().UTC(),
		Mode: rec.mode, TargetApp: rec.targetApp, PipelineID: def.ID,
		StageOutputs: takeStages,
		RawText:      rawText, CleanedText: cleanedText,
		CleanupPath: "streaming", GlossaryVersion: version,
		DurationMS: durationMS, ASRDecodeMS: rec.decodeMS,
	}, audio)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	out := map[string]any{
		"take_id": take.ID, "pipeline": def.ID,
		"sink": def.Sink, "insert": def.Insert,
		"stages": takeStages, "segments": segments,
		"text": cleanedText, "raw_text": rawText,
		"cleanup_path": "streaming", "decode_ms": rec.decodeMS,
	}
	if r.URL.Query().Get("final_replace") == "1" {
		if dictDef, err := s.pipelines.Get("dictation"); err == nil {
			if parakeet, err := s.recognizerFor(dictDef); err == nil {
				if result, err := parakeet.Transcribe(ctx, path); err == nil {
					glossary, _ := s.store.Glossary()
					if run, err := s.pipelines.Run("dictation", result.Text, "", glossary); err == nil {
						out["replace_text"] = strings.TrimSpace(run.Text)
						out["replace_raw_text"] = result.Text
					}
				}
			}
		}
	}
	writeJSON(w, http.StatusOK, out)
}

// handlePreview decodes the shell's last-<=12s window for the overlay.
// Provisional text, nothing stored, no cleanup beyond the rules pass so
// the preview reads like the final text will. Cadence is the shell's
// (every ~2s or on pause; 1s cadence saturates a core, measured).
func (s *Server) handlePreview(w http.ResponseWriter, r *http.Request, def pipeline.Definition) {
	if !def.Enabled {
		writeError(w, http.StatusServiceUnavailable, fmt.Errorf("pipeline %q disabled by control message; enable it to start", def.ID))
		return
	}
	if !def.Available {
		writeError(w, http.StatusServiceUnavailable, fmt.Errorf("pipeline %q unavailable: %s", def.ID, def.Reason))
		return
	}
	path, audio, _, err := s.readWavBody(r)
	if err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	defer os.Remove(path)
	if wavSamples(audio) < asr.MinSamples {
		// preview of nothing is empty text, not an error.
		writeJSON(w, http.StatusOK, map[string]any{
			"text": "", "raw_text": "", "provisional": true, "decode_ms": 0,
		})
		return
	}
	recog, err := s.recognizerFor(def)
	if err != nil {
		writeError(w, http.StatusServiceUnavailable, err)
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 30*time.Second)
	defer cancel()
	result, err := recog.Transcribe(ctx, path)
	if errors.Is(err, asr.ErrEmptyTake) {
		writeJSON(w, http.StatusOK, map[string]any{
			"text": "", "raw_text": "", "provisional": true, "decode_ms": 0,
		})
		return
	}
	if err != nil {
		writeError(w, http.StatusBadGateway, err)
		return
	}
	glossary, _ := s.store.Glossary()
	run, err := s.pipelines.Run(def.ID, result.Text, "", glossary)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]any{
		"pipeline":    def.ID,
		"sink":        def.Sink,
		"insert":      def.Insert,
		"stages":      run.Stages,
		"text":        run.Text,
		"raw_text":    result.Text,
		"provisional": true,
		"decode_ms":   result.DecodeMS,
	})
}

type cleanupRequest struct {
	Raw       string `json:"raw"`
	LLMOutput string `json:"llm_output,omitempty"`
}

// handleCleanup runs the cleanup pipeline over supplied text. With
// llm_output present it exercises the divergence gate the optional async
// llm pass will use; without it, the v1 synchronous rules-only path.
func (s *Server) handleCleanup(w http.ResponseWriter, r *http.Request) {
	var req cleanupRequest
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	glossary, version := s.store.Glossary()
	run, err := s.pipelines.Run("dictation", req.Raw, req.LLMOutput, glossary)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]any{
		"text": run.Text, "cleanup_path": run.CleanupPath, "glossary_version": version,
		"pipeline": "dictation", "stages": run.Stages,
	})
}

func (s *Server) handleTakes(w http.ResponseWriter, r *http.Request) {
	limit := 50
	if v := r.URL.Query().Get("limit"); v != "" {
		n, err := strconv.Atoi(v)
		if err != nil || n < 0 {
			writeError(w, http.StatusBadRequest, fmt.Errorf("limit must be a non-negative integer"))
			return
		}
		limit = n
	}
	takes, err := s.store.Takes(limit)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err)
		return
	}
	if takes == nil {
		takes = []store.Take{}
	}
	writeJSON(w, http.StatusOK, map[string]any{"takes": takes})
}

func (s *Server) handleTake(w http.ResponseWriter, r *http.Request) {
	take, err := s.store.Take(r.PathValue("id"))
	if err != nil {
		writeError(w, http.StatusNotFound, err)
		return
	}
	writeJSON(w, http.StatusOK, take)
}

func (s *Server) handlePin(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Pinned bool `json:"pinned"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	take, err := s.store.PinTake(r.PathValue("id"), req.Pinned)
	if err != nil {
		writeError(w, http.StatusNotFound, err)
		return
	}
	writeJSON(w, http.StatusOK, take)
}

func (s *Server) handleGlossary(w http.ResponseWriter, r *http.Request) {
	entries, version := s.store.Glossary()
	writeJSON(w, http.StatusOK, map[string]any{"version": version, "entries": entries})
}

func (s *Server) handlePropose(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Variant   string `json:"variant"`
		Canonical string `json:"canonical"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	p, err := s.store.Propose(req.Variant, req.Canonical)
	if err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	writeJSON(w, http.StatusCreated, p)
}

func (s *Server) handleProposals(w http.ResponseWriter, r *http.Request) {
	proposals := s.store.Proposals()
	if proposals == nil {
		proposals = []store.Proposal{}
	}
	writeJSON(w, http.StatusOK, map[string]any{"proposals": proposals})
}

func (s *Server) decide(approve bool) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		p, err := s.store.DecideProposal(r.PathValue("id"), approve)
		if err != nil {
			writeError(w, http.StatusConflict, err)
			return
		}
		writeJSON(w, http.StatusOK, p)
	}
}

// wavChunks reads byte rate and data size from a RIFF wav header.
func wavChunks(audio []byte) (byteRate, dataBytes uint32) {
	if len(audio) < 44 || string(audio[0:4]) != "RIFF" || string(audio[8:12]) != "WAVE" {
		return 0, 0
	}
	for off := 12; off+8 <= len(audio); {
		chunkID := string(audio[off : off+4])
		chunkSize := binary.LittleEndian.Uint32(audio[off+4 : off+8])
		switch chunkID {
		case "fmt ":
			if off+8+12 <= len(audio) {
				byteRate = binary.LittleEndian.Uint32(audio[off+8+8 : off+8+12])
			}
		case "data":
			// trust bytes actually present over the declared size
			present := uint32(len(audio) - (off + 8))
			dataBytes = chunkSize
			if present < dataBytes {
				dataBytes = present
			}
		}
		off += 8 + int(chunkSize)
		if chunkSize%2 == 1 {
			off++
		}
	}
	return byteRate, dataBytes
}

// wavDurationMS reads duration from a RIFF wav header; 0 if unparseable.
func wavDurationMS(audio []byte) int64 {
	byteRate, dataBytes := wavChunks(audio)
	if byteRate == 0 {
		return 0
	}
	return int64(dataBytes) * 1000 / int64(byteRate)
}

// wavSamples counts 16-bit mono samples in the data chunk; 0 if
// unparseable, which the empty-take guard treats as empty.
func wavSamples(audio []byte) int {
	_, dataBytes := wavChunks(audio)
	return int(dataBytes) / 2
}

// DataDir resolves the default data directory: ~/.la-logos.
func DataDir() (string, error) {
	home, err := os.UserHomeDir()
	if err != nil {
		return "", err
	}
	return filepath.Join(home, ".la-logos"), nil
}
