package main

import (
	"bytes"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"github.com/casuconsulto/la-logos/internal/asr"
)

// workerCandidates is the search order for the asr
// worker script. Module layout first: logos-brain.exe
// beside asr/parakeet_worker.py. Then parent layouts
// (host staging the dependency in a subdir of the module
// dir), the working directory, and the legacy checkouts
// under Documents. An explicit -asr-worker is the only
// candidate: a named path that is wrong must fail
// loudly, not silently fall through to another script.
func workerCandidates(explicit, exeDir, cwd, home string) []string {
	return workerCandidatesNamed("parakeet_worker.py", explicit, exeDir, cwd, home)
}

func workerCandidatesNamed(script, explicit, exeDir, cwd, home string) []string {
	if explicit != "" {
		return []string{explicit}
	}
	var out []string
	seen := map[string]bool{}
	add := func(p string) {
		if p == "" || seen[p] {
			return
		}
		seen[p] = true
		out = append(out, p)
	}
	if exeDir != "" {
		add(filepath.Join(exeDir, "asr", script))
		add(filepath.Join(exeDir, "..", "asr", script))
		add(filepath.Join(exeDir, "..", "..", "asr", script))
	}
	if cwd != "" {
		add(filepath.Join(cwd, "asr", script))
	}
	if home != "" {
		add(filepath.Join(home, "Documents", "la-logos",
			"asr", script))
		add(filepath.Join(home, "Documents", "la-logos-eval",
			"asr", script))
	}
	return out
}

// resolveWorkerScript finds the worker on disk, or
// extracts the embedded copy into the data dir. The
// host may stage the brain exe apart from the module
// files, so on-disk search alone is not a guarantee;
// the embedded copy is. Returns the script path and
// the searched list for /status when resolution fails.
func resolveWorkerScript(explicit, dataDir string) (string, []string, error) {
	return resolveWorkerScriptNamed("parakeet_worker.py", asr.EmbeddedWorker, explicit, dataDir)
}

func resolveWorkerScriptNamed(script string, embedded []byte, explicit, dataDir string) (string, []string, error) {
	exeDir := ""
	if exe, err := os.Executable(); err == nil {
		exeDir = filepath.Dir(exe)
	}
	cwd, _ := os.Getwd()
	home, _ := os.UserHomeDir()
	candidates := workerCandidatesNamed(script, explicit, exeDir, cwd, home)
	for _, c := range candidates {
		if st, err := os.Stat(c); err == nil && !st.IsDir() {
			return c, candidates, nil
		}
	}
	if explicit != "" {
		return "", candidates, fmt.Errorf(
			"asr worker not found at -asr-worker %s", explicit)
	}
	extracted := filepath.Join(dataDir, "asr", script)
	if err := extractEmbedded(extracted, embedded); err != nil {
		return "", candidates, fmt.Errorf(
			"asr/"+script+" not found (searched %s) "+
				"and embedded copy could not be extracted "+
				"to %s: %v",
			strings.Join(candidates, ", "), extracted, err)
	}
	return extracted, candidates, nil
}

func extractEmbeddedWorker(path string) error {
	return extractEmbedded(path, asr.EmbeddedWorker)
}

func extractEmbedded(path string, embedded []byte) error {
	if existing, err := os.ReadFile(path); err == nil &&
		bytes.Equal(existing, embedded) {
		return nil
	}
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	return os.WriteFile(path, embedded, 0o644)
}
