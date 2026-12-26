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
		add(filepath.Join(exeDir, "asr", "parakeet_worker.py"))
		add(filepath.Join(exeDir, "..", "asr", "parakeet_worker.py"))
		add(filepath.Join(exeDir, "..", "..", "asr", "parakeet_worker.py"))
	}
	if cwd != "" {
		add(filepath.Join(cwd, "asr", "parakeet_worker.py"))
	}
	if home != "" {
		add(filepath.Join(home, "Documents", "la-logos",
			"asr", "parakeet_worker.py"))
		add(filepath.Join(home, "Documents", "la-logos-eval",
			"asr", "parakeet_worker.py"))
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
	exeDir := ""
	if exe, err := os.Executable(); err == nil {
		exeDir = filepath.Dir(exe)
	}
	cwd, _ := os.Getwd()
	home, _ := os.UserHomeDir()
	candidates := workerCandidates(explicit, exeDir, cwd, home)
	for _, c := range candidates {
		if st, err := os.Stat(c); err == nil && !st.IsDir() {
			return c, candidates, nil
		}
	}
	if explicit != "" {
		return "", candidates, fmt.Errorf(
			"asr worker not found at -asr-worker %s", explicit)
	}
	extracted := filepath.Join(dataDir, "asr", "parakeet_worker.py")
	if err := extractEmbeddedWorker(extracted); err != nil {
		return "", candidates, fmt.Errorf(
			"asr/parakeet_worker.py not found (searched %s) "+
				"and embedded copy could not be extracted "+
				"to %s: %v",
			strings.Join(candidates, ", "), extracted, err)
	}
	return extracted, candidates, nil
}

func extractEmbeddedWorker(path string) error {
	if existing, err := os.ReadFile(path); err == nil &&
		bytes.Equal(existing, asr.EmbeddedWorker) {
		return nil
	}
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	return os.WriteFile(path, asr.EmbeddedWorker, 0o644)
}
