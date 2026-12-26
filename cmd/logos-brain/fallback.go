package main

import (
	"encoding/json"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// dependency args resolve {ini:logos.*} at host spawn,
// but ini seeding (model_dir/python migrated from the
// retired shell) happens on module activate -- after
// the first spawn. so an empty -model-dir must not mean
// asr unavailable when the machine already knows where
// the model is: fall back to the legacy shell
// settings.json, then the eval layout under Documents.
// explicit flags always win; fallback only fills gaps.
func resolveModelPython(modelDir, python string) (string, string, string) {
	if modelDir != "" && python != "" && python != "python" && python != "python3" {
		return modelDir, python, ""
	}
	legacy := readLegacySettings()
	source := ""
	if modelDir == "" && legacy.ModelDir != "" {
		modelDir = legacy.ModelDir
		source = "legacy settings.json"
	}
	if (python == "" || python == "python" || python == "python3") &&
		legacy.Python != "" && legacy.Python != "python" {
		python = legacy.Python
		if source == "" {
			source = "legacy settings.json"
		}
	}
	if modelDir == "" {
		if dir, py := evalLayout(); dir != "" {
			modelDir = dir
			source = "eval layout"
			if (python == "" || python == "python" || python == "python3") && py != "" {
				python = py
			}
		}
	}
	if python == "" {
		python = "python"
	}
	return modelDir, python, source
}

type legacySettings struct {
	ModelDir string `json:"ModelDir"`
	Python   string `json:"Python"`
}

func readLegacySettings() legacySettings {
	cfg, err := os.UserConfigDir()
	if err != nil {
		return legacySettings{}
	}
	data, err := os.ReadFile(filepath.Join(cfg, "la-logos", "settings.json"))
	if err != nil {
		return legacySettings{}
	}
	var s legacySettings
	if json.Unmarshal(data, &s) != nil {
		return legacySettings{}
	}
	return s
}

// ~/Documents/la-logos-eval/{models/<parakeet>,.venv} --
// the bench layout the model was first proven in.
func evalLayout() (string, string) {
	home, err := os.UserHomeDir()
	if err != nil {
		return "", ""
	}
	base := filepath.Join(home, "Documents", "la-logos-eval")
	models, _ := filepath.Glob(filepath.Join(base, "models", "*parakeet*"))
	modelDir := ""
	for _, m := range models {
		if st, err := os.Stat(filepath.Join(m, "encoder.int8.onnx")); err == nil && !st.IsDir() {
			modelDir = m
			break
		}
	}
	if modelDir == "" {
		return "", ""
	}
	python := ""
	for _, p := range []string{
		filepath.Join(base, ".venv", "Scripts", "python.exe"),
		filepath.Join(base, ".venv", "bin", "python"),
	} {
		if _, err := os.Stat(p); err == nil {
			python = p
			break
		}
	}
	return modelDir, python
}

// port already bound: is the holder a healthy la.logos
// brain (the standalone-era leftover) or something else?
// healthy holder -> exit 0 with a clear log instead of
// crash-looping against the host restart cap; the
// health url answers through the holder either way.
func probeExistingBrain(addr string) (healthy bool, detail string) {
	client := &http.Client{Timeout: 2 * time.Second}
	resp, err := client.Get("http://" + addr + "/status")
	if err != nil {
		return false, err.Error()
	}
	defer resp.Body.Close()
	body, _ := io.ReadAll(io.LimitReader(resp.Body, 4096))
	var status struct {
		AsrReady *bool  `json:"asr_ready"`
		Asr      string `json:"asr"`
	}
	if resp.StatusCode != http.StatusOK ||
		json.Unmarshal(body, &status) != nil ||
		status.AsrReady == nil {
		return false, "holder is not a la.logos brain: " +
			strings.TrimSpace(string(body))
	}
	return true, "existing brain asr_ready=" +
		map[bool]string{true: "true", false: "false"}[*status.AsrReady] +
		" (" + status.Asr + ")"
}
