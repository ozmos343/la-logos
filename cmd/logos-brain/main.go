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
	phonemeDir := flag.String("phoneme-model-dir", "", "zipa phoneme model dir (model.int8.onnx + tokens.txt); empty = phoneme pipelines unavailable")
	phonemeThreads := flag.Int("phoneme-threads", 2, "zipa inference threads (bench eval/phoneme-report.md: start 2)")
	streamingDir := flag.String("streaming-model-dir", "", "streaming zipformer model dir (encoder/decoder/joiner chunk-16-left-128 int8 + tokens.txt); empty = streaming pipeline unavailable")
	streamingThreads := flag.Int("streaming-threads", 1, "streaming zipformer threads (bench eval/streaming-report.md: 1 measured)")
	fakeStream := flag.Bool("fake-streaming", false, "scripted streaming partials; for trying the streaming pipeline without a model")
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
	recognizer := buildRecognizer(*fakeText, model, *worker, py, *threads, dir)

	srv, err := server.New(st, recognizer, filepath.Join(dir, "tmp"))
	if err != nil {
		log.Fatal(err)
	}
	// runtime control messages (oz 2026-12-26): model
	// dirs set in settings load live, no brain restart.
	// boot dirs seed the configs so bare load reloads.
	srv.RegisterModelLoader(
		func(ctx context.Context, name, modelDir, python string, threads int) (asr.Recognizer, error) {
			return loadModel(name, modelDir, python, threads,
				*worker, dir, *fakeText, *fakeStream)
		},
		map[string]server.ModelConfig{
			"parakeet":            {ModelDir: model, Python: py, Threads: *threads},
			"zipa":                {ModelDir: *phonemeDir, Python: py, Threads: *phonemeThreads},
			"zipformer-streaming": {ModelDir: *streamingDir, Python: py, Threads: *streamingThreads},
		})
	// phoneme model registers under its pipeline model
	// name when wired; absent, phoneme/ipa-words stay
	// defined-but-unavailable and fail loud at start.
	if *phonemeDir != "" {
		if zipa := buildZipaRecognizer(*phonemeDir, py, *phonemeThreads, dir); zipa != nil {
			srv.RegisterModel("zipa", zipa)
			log.Printf("phoneme model registered (zipa, %s)", *phonemeDir)
		}
	}

	if *streamingDir != "" || *fakeStream {
		if sw := buildStreamingRecognizer(*streamingDir, py, *streamingThreads, dir, *fakeStream); sw != nil {
			srv.RegisterModel("zipformer-streaming", sw)
			log.Printf("streaming model registered (zipformer-streaming, %s)", *streamingDir)
		}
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

func buildRecognizer(fakeText, modelDir, worker, python string, threads int, dataDir string) asr.Recognizer {
	if fakeText != "" {
		return asr.Fake{Text: fakeText}
	}
	if modelDir == "" {
		return asr.Unavailable{Reason: "no model dir: -model-dir empty, no legacy settings.json ModelDir, no Documents/la-logos-eval model; set [logos] model_dir in deck options"}
	}
	script, searched, err := resolveWorkerScript(worker, dataDir)
	if err != nil {
		return asr.Unavailable{Reason: err.Error() +
			" (searched " + strings.Join(searched, ", ") + ")"}
	}
	log.Printf("asr worker script: %s", script)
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

// buildZipaRecognizer starts the resident phoneme worker.
// failure is loud in the log and leaves phoneme pipelines
// unavailable; dictation never depends on it.
func buildZipaRecognizer(modelDir, python string, threads int, dataDir string) asr.Recognizer {
	script, searched, err := resolveWorkerScriptNamed(
		"zipa_worker.py", asr.EmbeddedZipaWorker, "", dataDir)
	if err != nil {
		log.Printf("zipa worker script: %v (searched %s)", err, strings.Join(searched, ", "))
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), 120*time.Second)
	defer cancel()
	w, err := asr.StartWorker(ctx, python, script,
		"--model-dir", modelDir, "--threads", fmt.Sprint(threads))
	if err != nil {
		log.Printf("zipa worker failed to start: %v", err)
		return nil
	}
	return w
}

// buildStreamingRecognizer starts the resident streaming
// zipformer worker. failure is loud in the log and leaves
// the streaming pipeline unavailable; dictation never
// depends on it.
func buildStreamingRecognizer(modelDir, python string, threads int, dataDir string, fake bool) asr.Recognizer {
	if fake {
		return &asr.FakeStream{Partials: []string{
			"HELLO STREAMING", "HELLO STREAMING WORLD",
		}}
	}
	script, searched, err := resolveWorkerScriptNamed(
		"streaming_worker.py", asr.EmbeddedStreamingWorker, "", dataDir)
	if err != nil {
		log.Printf("streaming worker script: %v (searched %s)", err, strings.Join(searched, ", "))
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), 120*time.Second)
	defer cancel()
	w, err := asr.StartWorker(ctx, python, script,
		"--model-dir", modelDir, "--threads", fmt.Sprint(threads))
	if err != nil {
		log.Printf("streaming worker failed to start: %v", err)
		return nil
	}
	return &asr.StreamingWorker{Worker: w}
}

// loadModel is the control-message loader: dispatch
// table by model name, unknown fails loud. failure
// returns an error and leaves prior state untouched
// (server guarantees); success replaces the resident
// worker, which the server closes.
func loadModel(name, modelDir, python string, threads int, worker, dataDir, fakeText string, fakeStream bool) (asr.Recognizer, error) {
	if python == "" {
		python = "python"
	}
	switch name {
	case "parakeet":
		if threads <= 0 {
			threads = 4
		}
		rec := buildRecognizer(fakeText, modelDir, worker, python, threads, dataDir)
		if un, ok := rec.(asr.Unavailable); ok {
			return nil, fmt.Errorf("%s", un.Reason)
		}
		return rec, nil
	case "zipa":
		if threads <= 0 {
			threads = 2
		}
		rec := buildZipaRecognizer(modelDir, python, threads, dataDir)
		if rec == nil {
			return nil, fmt.Errorf("zipa worker failed to start from %s (see brain log)", modelDir)
		}
		return rec, nil
	case "zipformer-streaming":
		if threads <= 0 {
			threads = 1
		}
		rec := buildStreamingRecognizer(modelDir, python, threads, dataDir, fakeStream)
		if rec == nil {
			return nil, fmt.Errorf("streaming worker failed to start from %s (see brain log)", modelDir)
		}
		return rec, nil
	default:
		return nil, fmt.Errorf("unknown model %q", name)
	}
}
