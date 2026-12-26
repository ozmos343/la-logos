// Package asr is the speech-recognition seam. The settled model is
// parakeet tdt 0.6b v3 int8 via sherpa-onnx, resident, 4 threads
// (eval/lenovo-report.md). It runs as a python worker process
// (asr/parakeet_worker.py) rather than through sherpa-onnx's go bindings:
// the bindings are cgo, which would make the brain's windows build depend
// on a C toolchain and per-platform sherpa-onnx shared libraries, while
// the python package is the exact shape the lenovo bench measured. The
// brain stays a pure-go binary; the worker is a replaceable adapter
// behind this interface, so a future native recognizer is a swap, not a
// rewrite.
package asr

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os/exec"
	"sync"
	"time"
)

// MinSamples is the shortest take worth decoding: 0.25s at 16khz.
// Parakeet's pre-encode conv dies on near-zero frames with a raw onnx
// shape error (observed on device 2026-12-26: invalid input shape
// {0,128} on an empty take). Pre-roll normally pads every real take
// past this, so anything shorter means capture delivered nothing.
const MinSamples = 4000

// ErrEmptyTake is the structured empty-take failure; callers turn it
// into plain language, never raw worker text.
var ErrEmptyTake = errors.New("empty_take")

// Result is one decode.
type Result struct {
	Text     string
	DecodeMS int64
}

// Recognizer transcribes a 16khz mono wav file. Implementations keep the
// model resident; loading per take is out (measured load 3.7-4.2s).
type Recognizer interface {
	Transcribe(ctx context.Context, wavPath string) (Result, error)
	// Ready reports whether the recognizer can decode now, and a short
	// human-readable state for /status.
	Ready() (bool, string)
	Close() error
}

// Fake is a scripted recognizer for tests and for running the brain
// without a model. It returns Text for every take.
type Fake struct {
	Text string
}

func (f Fake) Transcribe(_ context.Context, _ string) (Result, error) {
	return Result{Text: f.Text}, nil
}
func (f Fake) Ready() (bool, string) { return true, "fake recognizer (scripted text)" }
func (f Fake) Close() error          { return nil }

// StreamResult is one streaming feed/flush: the live
// partial for the open segment plus any segments endpoint
// detection closed during this feed.
type StreamResult struct {
	Partial  string
	Segments []string
	DecodeMS int64
}

// StreamRecognizer is a true streaming recognizer: audio
// feeds in chunks during the take, partials come back per
// feed, segments close at silence. Reset starts a take.
type StreamRecognizer interface {
	Recognizer
	StreamReset(ctx context.Context) error
	StreamFeed(ctx context.Context, wavPath string) (StreamResult, error)
	StreamFlush(ctx context.Context) (StreamResult, error)
}

// FakeStream is a scripted streaming recognizer for tests:
// each feed returns the next scripted partial; flush closes
// the last partial as a segment.
type FakeStream struct {
	Partials []string
	feeds    int
	last     string
}

func (f *FakeStream) Transcribe(_ context.Context, _ string) (Result, error) {
	return Result{Text: f.last}, nil
}
func (f *FakeStream) Ready() (bool, string) {
	return true, "fake streaming recognizer (scripted partials)"
}
func (f *FakeStream) Close() error { return nil }
func (f *FakeStream) StreamReset(_ context.Context) error {
	f.feeds, f.last = 0, ""
	return nil
}
func (f *FakeStream) StreamFeed(_ context.Context, _ string) (StreamResult, error) {
	if f.feeds < len(f.Partials) {
		f.last = f.Partials[f.feeds]
	}
	f.feeds++
	return StreamResult{Partial: f.last}, nil
}
func (f *FakeStream) StreamFlush(_ context.Context) (StreamResult, error) {
	if f.last == "" {
		return StreamResult{}, nil
	}
	seg := f.last
	f.last = ""
	return StreamResult{Segments: []string{seg}}, nil
}

// Unavailable is the recognizer when no worker is configured. Dictation
// stops fail loudly with its reason instead of silently losing a take;
// the shell keeps the audio and the take can be retried.
type Unavailable struct{ Reason string }

func (u Unavailable) Transcribe(_ context.Context, _ string) (Result, error) {
	return Result{}, fmt.Errorf("asr unavailable: %s", u.Reason)
}
func (u Unavailable) Ready() (bool, string) { return false, u.Reason }
func (u Unavailable) Close() error          { return nil }

// Worker protocol: one JSON object per line on stdin/stdout.
//
//	request:  {"id":1,"op":"transcribe","wav":"/path/take.wav"}
//	          {"id":2,"op":"ping"}
//	response: {"id":1,"text":"...","decode_ms":123}
//	          {"id":2,"ready":true,"load_ms":3900}
//	          {"id":1,"error":"..."}
type workerRequest struct {
	ID  int64  `json:"id"`
	Op  string `json:"op"`
	Wav string `json:"wav,omitempty"`
}

type workerResponse struct {
	ID       int64    `json:"id"`
	Text     string   `json:"text,omitempty"`
	Partial  string   `json:"partial,omitempty"`
	Segments []string `json:"segments,omitempty"`
	DecodeMS int64    `json:"decode_ms,omitempty"`
	Ready    bool   `json:"ready,omitempty"`
	LoadMS   int64  `json:"load_ms,omitempty"`
	Error    string `json:"error,omitempty"`
	Code     string `json:"code,omitempty"`
}

// Worker is a resident recognizer process speaking the line protocol.
// Requests are serialized: one decode at a time, which matches the
// single-speaker dictation shape and keeps preview decodes from
// contending with the final decode.
type Worker struct {
	cmd    *exec.Cmd
	stdin  io.WriteCloser
	stdout *bufio.Reader
	stderr io.ReadCloser

	mu     sync.Mutex
	nextID int64
	ready  bool
	state  string
}

// StartWorker launches the worker command and waits for it to answer a
// ping, which is where model load time lands. The wait is bounded by ctx.
func StartWorker(ctx context.Context, argv ...string) (*Worker, error) {
	if len(argv) == 0 {
		return nil, fmt.Errorf("worker command is empty")
	}
	cmd := exec.Command(argv[0], argv[1:]...)
	stdin, err := cmd.StdinPipe()
	if err != nil {
		return nil, err
	}
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		return nil, err
	}
	stderr, err := cmd.StderrPipe()
	if err != nil {
		return nil, err
	}
	if err := cmd.Start(); err != nil {
		return nil, fmt.Errorf("start asr worker: %w", err)
	}
	w := &Worker{
		cmd:    cmd,
		stdin:  stdin,
		stdout: bufio.NewReader(stdout),
		stderr: stderr,
		state:  "loading model",
	}
	go io.Copy(io.Discard, stderr) // worker logs go to its own stderr file if wanted; never block it

	resp, err := w.call(ctx, workerRequest{Op: "ping"})
	if err != nil {
		_ = w.Close()
		return nil, fmt.Errorf("asr worker ping: %w", err)
	}
	if !resp.Ready {
		_ = w.Close()
		return nil, fmt.Errorf("asr worker not ready: %s", resp.Error)
	}
	w.ready = true
	w.state = fmt.Sprintf("parakeet worker resident (model load %dms)", resp.LoadMS)
	return w, nil
}

func (w *Worker) call(ctx context.Context, req workerRequest) (workerResponse, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.nextID++
	req.ID = w.nextID
	line, err := json.Marshal(req)
	if err != nil {
		return workerResponse{}, err
	}
	if _, err := w.stdin.Write(append(line, '\n')); err != nil {
		return workerResponse{}, fmt.Errorf("write to asr worker: %w", err)
	}
	type readResult struct {
		resp workerResponse
		err  error
	}
	done := make(chan readResult, 1)
	go func() {
		raw, err := w.stdout.ReadBytes('\n')
		if err != nil {
			done <- readResult{err: fmt.Errorf("read from asr worker: %w", err)}
			return
		}
		var resp workerResponse
		if err := json.Unmarshal(raw, &resp); err != nil {
			done <- readResult{err: fmt.Errorf("asr worker response: %w", err)}
			return
		}
		done <- readResult{resp: resp}
	}()
	select {
	case <-ctx.Done():
		// The worker may still answer later; a late line would desync the
		// protocol, so the worker is done. Caller decides on restart.
		w.ready = false
		w.state = "worker timed out; restart the brain"
		_ = w.cmd.Process.Kill()
		return workerResponse{}, ctx.Err()
	case r := <-done:
		if r.err != nil {
			w.ready = false
			w.state = "worker died; restart the brain"
			return workerResponse{}, r.err
		}
		if r.resp.ID != req.ID {
			return workerResponse{}, fmt.Errorf("asr worker response id %d, want %d", r.resp.ID, req.ID)
		}
		if r.resp.Code == "empty_take" {
			return workerResponse{}, ErrEmptyTake
		}
		if r.resp.Error != "" {
			return workerResponse{}, fmt.Errorf("asr worker: %s", r.resp.Error)
		}
		return r.resp, nil
	}
}

func (w *Worker) Transcribe(ctx context.Context, wavPath string) (Result, error) {
	start := time.Now()
	resp, err := w.call(ctx, workerRequest{Op: "transcribe", Wav: wavPath})
	if err != nil {
		return Result{}, err
	}
	decodeMS := resp.DecodeMS
	if decodeMS == 0 {
		decodeMS = time.Since(start).Milliseconds()
	}
	return Result{Text: resp.Text, DecodeMS: decodeMS}, nil
}

// StreamingWorker is a Worker running the streaming
// script. streaming ops live on this wrapper only, never
// on Worker itself: parakeet/zipa workers must not satisfy
// StreamRecognizer, or dictation start sends them
// stream_reset and they answer unknown op (device
// 2026-12-26). type split makes that unrepresentable.
type StreamingWorker struct{ *Worker }

var _ StreamRecognizer = (*StreamingWorker)(nil)

func (w *StreamingWorker) StreamReset(ctx context.Context) error {
	_, err := w.call(ctx, workerRequest{Op: "stream_reset"})
	return err
}

func (w *StreamingWorker) StreamFeed(ctx context.Context, wavPath string) (StreamResult, error) {
	resp, err := w.call(ctx, workerRequest{Op: "stream_feed", Wav: wavPath})
	if err != nil {
		return StreamResult{}, err
	}
	return StreamResult{Partial: resp.Partial, Segments: resp.Segments, DecodeMS: resp.DecodeMS}, nil
}

func (w *StreamingWorker) StreamFlush(ctx context.Context) (StreamResult, error) {
	resp, err := w.call(ctx, workerRequest{Op: "stream_flush"})
	if err != nil {
		return StreamResult{}, err
	}
	return StreamResult{Partial: resp.Partial, Segments: resp.Segments, DecodeMS: resp.DecodeMS}, nil
}

func (w *Worker) Ready() (bool, string) {
	w.mu.Lock()
	defer w.mu.Unlock()
	return w.ready, w.state
}

func (w *Worker) Close() error {
	_ = w.stdin.Close()
	done := make(chan error, 1)
	go func() { done <- w.cmd.Wait() }()
	select {
	case err := <-done:
		return err
	case <-time.After(2 * time.Second):
		_ = w.cmd.Process.Kill()
		return <-done
	}
}
