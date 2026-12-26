package server

// brain control messages (oz 2026-12-26): load / unload
// / enable / disable pipelines and models at runtime, no
// brain restart. a model dir set in settings reaches the
// running brain as a load control message and the
// pipeline becomes available live; clearing it unloads.
// enable/disable is the lighter switch: starts refuse,
// model stays resident.

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"strings"
	"time"

	"github.com/casuconsulto/la-logos/internal/asr"
	"github.com/casuconsulto/la-logos/internal/pipeline"
)

// ModelLoader builds a resident recognizer for a model
// name from a model dir. injected by main, which owns
// worker scripts/python/threads defaults; the server
// owns when loading happens.
type ModelLoader func(ctx context.Context, model, modelDir, python string, threads int) (asr.Recognizer, error)

// ModelConfig is the last load parameters for a model,
// so a bare load control message can reload it.
type ModelConfig struct {
	ModelDir string
	Python   string
	Threads  int
}

// RegisterModelLoader wires the runtime loader and the
// boot-time model configs (dirs from spawn args), so
// control load/unload works from the first message.
func (s *Server) RegisterModelLoader(loader ModelLoader, configs map[string]ModelConfig) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.loader = loader
	if s.modelConfigs == nil {
		s.modelConfigs = map[string]ModelConfig{}
	}
	for name, cfg := range configs {
		s.modelConfigs[name] = cfg
	}
}

type controlRequest struct {
	Action   string `json:"action"` // load|unload|enable|disable
	Pipeline string `json:"pipeline,omitempty"`
	Model    string `json:"model,omitempty"`
	ModelDir string `json:"model_dir,omitempty"`
	Python   string `json:"python,omitempty"`
	Threads  int    `json:"threads,omitempty"`
}

// resolveModel names the model a control message acts
// on: explicit model, else the named pipeline's model.
func (s *Server) resolveModel(req controlRequest) (string, error) {
	if req.Model != "" {
		return req.Model, nil
	}
	if req.Pipeline == "" {
		return "", fmt.Errorf("control %q needs a pipeline or a model", req.Action)
	}
	def, err := s.pipelines.Get(req.Pipeline)
	if err != nil {
		return "", err
	}
	return def.Model, nil
}

func (s *Server) pipelinesForModel(model string) []pipeline.Definition {
	var out []pipeline.Definition
	for _, def := range s.pipelines.List() {
		if def.Model == model {
			out = append(out, def)
		}
	}
	return out
}

// modelBusy refuses load/unload under a running take on
// a pipeline using that model.
func (s *Server) modelBusy(model string) error {
	s.mu.Lock()
	rec := s.recording
	s.mu.Unlock()
	if rec == nil {
		return nil
	}
	def, err := s.pipelines.Get(rec.pipeline)
	if err == nil && def.Model == model {
		return fmt.Errorf("model %q is recording pipeline %q; stop the take first", model, rec.pipeline)
	}
	return nil
}

func (s *Server) handleControl(w http.ResponseWriter, r *http.Request) {
	var req controlRequest
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeError(w, http.StatusBadRequest, err)
		return
	}
	switch req.Action {
	case "enable", "disable":
		if req.Pipeline == "" {
			writeError(w, http.StatusBadRequest,
				fmt.Errorf("control %q needs a pipeline", req.Action))
			return
		}
		if err := s.pipelines.SetEnabled(req.Pipeline, req.Action == "enable"); err != nil {
			writeError(w, http.StatusNotFound, err)
			return
		}
	case "load":
		if err := s.controlLoad(r, req); err != nil {
			writeError(w, controlStatus(err), err)
			return
		}
	case "unload":
		if err := s.controlUnload(req); err != nil {
			writeError(w, controlStatus(err), err)
			return
		}
	default:
		writeError(w, http.StatusBadRequest,
			fmt.Errorf("unknown control action %q (load|unload|enable|disable)", req.Action))
		return
	}
	writeJSON(w, http.StatusOK, map[string]any{
		"ok": true, "action": req.Action,
		"pipelines": s.pipelines.List(),
	})
}

func controlStatus(err error) int {
	msg := err.Error()
	switch {
	case strings.Contains(msg, "unknown pipeline"),
		strings.Contains(msg, "unknown model"):
		return http.StatusNotFound
	case strings.Contains(msg, "recording"):
		return http.StatusConflict
	case strings.Contains(msg, "needs"),
		strings.Contains(msg, "not set"),
		strings.Contains(msg, "no model loader"):
		return http.StatusBadRequest
	default:
		return http.StatusBadGateway
	}
}

func (s *Server) controlLoad(r *http.Request, req controlRequest) error {
	model, err := s.resolveModel(req)
	if err != nil {
		return err
	}
	if len(s.pipelinesForModel(model)) == 0 {
		return fmt.Errorf("unknown model %q", model)
	}
	if err := s.modelBusy(model); err != nil {
		return err
	}
	s.mu.Lock()
	loader := s.loader
	cfg := s.modelConfigs[model]
	s.mu.Unlock()
	if loader == nil {
		return fmt.Errorf("no model loader wired; brain cannot load %q at runtime", model)
	}
	if req.ModelDir != "" {
		cfg.ModelDir = req.ModelDir
	}
	if req.Python != "" {
		cfg.Python = req.Python
	}
	if req.Threads > 0 {
		cfg.Threads = req.Threads
	}
	if cfg.ModelDir == "" {
		return fmt.Errorf("model %q dir not set: control load needs model_dir", model)
	}
	ctx, cancel := context.WithTimeout(r.Context(), 120*time.Second)
	defer cancel()
	rec, err := loader(ctx, model, cfg.ModelDir, cfg.Python, cfg.Threads)
	if err != nil {
		// failed load leaves prior state untouched: a
		// resident model keeps serving, an unavailable
		// pipeline stays unavailable with its reason.
		return fmt.Errorf("load model %q from %s: %w", model, cfg.ModelDir, err)
	}
	s.mu.Lock()
	old := s.models[model]
	s.models[model] = rec
	if s.modelConfigs == nil {
		s.modelConfigs = map[string]ModelConfig{}
	}
	s.modelConfigs[model] = cfg
	if model == "parakeet" {
		s.asr = rec
	}
	s.mu.Unlock()
	if old != nil && old != rec {
		_ = old.Close()
	}
	for _, def := range s.pipelinesForModel(model) {
		_ = s.pipelines.SetAvailable(def.ID, true, "")
	}
	return nil
}

func (s *Server) controlUnload(req controlRequest) error {
	model, err := s.resolveModel(req)
	if err != nil {
		return err
	}
	defs := s.pipelinesForModel(model)
	if len(defs) == 0 {
		return fmt.Errorf("unknown model %q", model)
	}
	if err := s.modelBusy(model); err != nil {
		return err
	}
	s.mu.Lock()
	old := s.models[model]
	delete(s.models, model)
	if model == "parakeet" {
		s.asr = asr.Unavailable{Reason: "parakeet model unloaded by control message; set [logos] model_dir to load it live"}
	}
	s.mu.Unlock()
	if old != nil {
		_ = old.Close()
	}
	for _, def := range defs {
		_ = s.pipelines.SetAvailable(def.ID, false,
			"model "+model+" unloaded by control message; set its model directory to load it live")
	}
	return nil
}
