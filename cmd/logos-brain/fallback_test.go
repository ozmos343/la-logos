package main

import (
	"net"
	"net/http"
	"os"
	"path/filepath"
	"testing"
)

func TestResolveExplicitWins(t *testing.T) {
	m, p, src := resolveModelPython("/models/x", "/venv/python")
	if m != "/models/x" || p != "/venv/python" || src != "" {
		t.Fatalf("got %q %q %q", m, p, src)
	}
}

func TestResolveLegacySettings(t *testing.T) {
	cfg := t.TempDir()
	t.Setenv("XDG_CONFIG_HOME", cfg)
	t.Setenv("AppData", cfg) // windows UserConfigDir
	dir := filepath.Join(cfg, "la-logos")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	err := os.WriteFile(filepath.Join(dir, "settings.json"),
		[]byte(`{"ModelDir":"C:\\models\\parakeet","Python":"C:\\venv\\python.exe"}`), 0o644)
	if err != nil {
		t.Fatal(err)
	}
	m, p, src := resolveModelPython("", "python")
	if m != `C:\models\parakeet` || p != `C:\venv\python.exe` || src == "" {
		t.Fatalf("got %q %q %q", m, p, src)
	}
}

func TestProbeExistingBrain(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Write([]byte(`{"state":"idle","asr_ready":true,"asr":"ready"}`))
	}))
	healthy, detail := probeExistingBrain(ln.Addr().String())
	if !healthy {
		t.Fatalf("want healthy, got %s", detail)
	}
}

func TestProbeNonBrain(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go http.Serve(ln, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Write([]byte(`hello`))
	}))
	if healthy, _ := probeExistingBrain(ln.Addr().String()); healthy {
		t.Fatal("non-brain holder reported healthy")
	}
}
