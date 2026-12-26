// logos-brain is the la.logos sidecar: resident asr, cleanup, take
// records, and the command endpoints the shell drives. It binds loopback
// only; audio and text never leave the machine.
package main

import (
	"context"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"

	"github.com/casuconsulto/la-logos/internal/asr"
	"github.com/casuconsulto/la-logos/internal/server"
	"github.com/casuconsulto/la-logos/internal/store"
)

func main() {
	addr := flag.String("addr", "127.0.0.1:47841", "loopback listen address")
	dataDir := flag.String("data", "", "data directory (default ~/.la-logos)")
	modelDir := flag.String("model-dir", "", "parakeet model dir (encoder.int8.onnx etc); empty = asr unavailable")
	worker := flag.String("asr-worker", "", "asr worker script (default: asr/parakeet_worker.py beside the binary, then ./asr/parakeet_worker.py)")
	python := flag.String("python", "python3", "python interpreter for the asr worker")
	threads := flag.Int("threads", 4, "asr inference threads (4 measured faster than 6 on the lenovo)")
	fakeText := flag.String("fake-asr", "", "scripted transcript for every take; for trying the shell without a model")
	flag.Parse()

	host, _, err := net.SplitHostPort(*addr)
	if err != nil || (host != "127.0.0.1" && host != "::1" && host != "localhost") {
		log.Fatalf("addr must be loopback, got %q", *addr)
	}
	// bind first, before the ~4s model load: a port
	// conflict must fail fast and diagnosably, not after
	// loading asr into a process that then dies -- and
	// never as a crash loop against the host restart cap.
	ln, err := net.Listen("tcp", *addr)
	if err != nil {
		if healthy, detail := probeExistingBrain(*addr); healthy {
			log.Printf("port %s already held by a healthy la.logos brain (%s); exiting cleanly, holder serves. remove the standalone-era brain/task to let the host supervise this one", *addr, detail)
			return
		} else {
			log.Fatalf("cannot bind %s: %v (%s)", *addr, err, detail)
		}
	}

	dir := *dataDir
	if dir == "" {
		var err error
		if dir, err = server.DataDir(); err != nil {
			log.Fatal(err)
		}
	}
	st, err := store.Open(dir)
	if err != nil {
		log.Fatal(err)
	}
	if n, err := st.SweepAudio(time.Now()); err != nil {
		log.Printf("audio sweep: %v", err)
	} else if n > 0 {
		log.Printf("audio sweep: deleted %d expired take audio files", n)
	}
	go func() {
		for range time.Tick(time.Hour) {
			if _, err := st.SweepAudio(time.Now()); err != nil {
				log.Printf("audio sweep: %v", err)
			}
		}
	}()

	model, py, source := resolveModelPython(*modelDir, *python)
	if source != "" {
		log.Printf("model/python from %s fallback (ini seeding lands after first dependency spawn): model-dir=%s python=%s", source, model, py)
	}
	recognizer := buildRecognizer(*fakeText, model, *worker, py, *threads)
	defer recognizer.Close()

	srv, err := server.New(st, recognizer, filepath.Join(dir, "tmp"))
	if err != nil {
		log.Fatal(err)
	}

	ready, state := recognizer.Ready()
	log.Printf("logos-brain on http://%s data=%s asr_ready=%v (%s)", *addr, dir, ready, state)
	httpSrv := &http.Server{Addr: *addr, Handler: srv.Handler()}
	// host-supervised dependency (casu-deck contract v16):
	// the host sets CASU_DECK_MODULE_ID and closes our
	// stdin pipe to ask for graceful shutdown at module
	// drain; EOF here means stop, cleanly, inside the
	// host's stop timeout instead of a tree kill. run
	// standalone (no host env), stdin is the terminal and
	// is never watched.
	if os.Getenv("CASU_DECK_MODULE_ID") != "" {
		go func() {
			_, _ = io.Copy(io.Discard, os.Stdin)
			log.Printf("stdin eof: host asked for shutdown")
			ctx, cancel := context.WithTimeout(
				context.Background(), 2*time.Second)
			defer cancel()
			_ = httpSrv.Shutdown(ctx)
		}()
	}
	if err := httpSrv.Serve(ln); err != http.ErrServerClosed {
		log.Fatal(err)
	}
}

func buildRecognizer(fakeText, modelDir, worker, python string, threads int) asr.Recognizer {
	if fakeText != "" {
		return asr.Fake{Text: fakeText}
	}
	if modelDir == "" {
		return asr.Unavailable{Reason: "no model dir: -model-dir empty, no legacy settings.json ModelDir, no Documents/la-logos-eval model; set [logos] model_dir in deck options"}
	}
	script := worker
	if script == "" {
		script = findWorkerScript()
	}
	if script == "" {
		return asr.Unavailable{Reason: "asr/parakeet_worker.py not found beside the binary or in the working directory; pass -asr-worker"}
	}
	ctx, cancel := context.WithTimeout(context.Background(), 120*time.Second)
	defer cancel()
	w, err := asr.StartWorker(ctx, python, script,
		"--model-dir", modelDir, "--threads", fmt.Sprint(threads))
	if err != nil {
		// The brain still serves cleanup/takes/glossary; dictation stops
		// fail loudly until the worker is fixed and the brain restarted.
		log.Printf("asr worker failed to start: %v", err)
		return asr.Unavailable{Reason: strings.TrimSpace(err.Error())}
	}
	return w
}

func findWorkerScript() string {
	candidates := []string{filepath.Join("asr", "parakeet_worker.py")}
	if exe, err := os.Executable(); err == nil {
		candidates = append([]string{
			filepath.Join(filepath.Dir(exe), "asr", "parakeet_worker.py"),
		}, candidates...)
	}
	for _, c := range candidates {
		if _, err := os.Stat(c); err == nil {
			return c
		}
	}
	return ""
}
