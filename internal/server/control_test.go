package server

import (
	"context"
	"fmt"
	"net/http"
	"path/filepath"
	"strings"
	"testing"

	"github.com/casuconsulto/la-logos/internal/asr"
	"github.com/casuconsulto/la-logos/internal/store"
)

func controlServer(t *testing.T) (*Server, http.Handler) {
	t.Helper()
	dir := t.TempDir()
	st, err := store.Open(dir)
	if err != nil {
		t.Fatal(err)
	}
	srv, err := New(st, asr.Fake{Text: "words"}, filepath.Join(dir, "tmp"))
	if err != nil {
		t.Fatal(err)
	}
	return srv, srv.Handler()
}

type controlResp struct {
	Code int
	Body string
}

func post(t *testing.T, h http.Handler, path, body string) controlResp {
	t.Helper()
	code, out := do(t, h, "POST", path, []byte(body))
	return controlResp{code, fmt.Sprint(out)}
}

// control load makes an unavailable pipeline available
// live, unload reverses, disable/enable gates starts
// without unloading (oz 2026-12-26: no brain restart to
// set a model dir).
func TestControlLoadUnloadEnableDisable(t *testing.T) {
	srv, h := controlServer(t)
	srv.RegisterModelLoader(
		func(ctx context.Context, model, dir, python string, threads int) (asr.Recognizer, error) {
			if dir == "" {
				return nil, fmt.Errorf("empty dir")
			}
			return asr.Fake{Text: "loaded " + model}, nil
		}, nil)

	// streaming unavailable before load.
	rec := post(t, h, "/commands/streaming.start", `{}`)
	if rec.Code != http.StatusServiceUnavailable {
		t.Fatalf("pre-load start = %d, want 503", rec.Code)
	}
	// load by pipeline + dir: available live.
	rec = post(t, h, "/control",
		`{"action":"load","pipeline":"streaming","model_dir":"/models/stream"}`)
	if rec.Code != http.StatusOK {
		t.Fatalf("control load = %d %s", rec.Code, rec.Body)
	}
	def, _ := srv.pipelines.Get("streaming")
	if !def.Available || !def.Enabled {
		t.Fatalf("streaming after load = %+v", def)
	}
	// disable gates start, model stays resident.
	rec = post(t, h, "/control", `{"action":"disable","pipeline":"streaming"}`)
	if rec.Code != http.StatusOK {
		t.Fatalf("disable = %d %s", rec.Code, rec.Body)
	}
	rec = post(t, h, "/commands/streaming.start", `{}`)
	if rec.Code != http.StatusServiceUnavailable ||
		!strings.Contains(rec.Body, "disabled") {
		t.Fatalf("disabled start = %d %s", rec.Code, rec.Body)
	}
	rec = post(t, h, "/control", `{"action":"enable","pipeline":"streaming"}`)
	if rec.Code != http.StatusOK {
		t.Fatalf("enable = %d %s", rec.Code, rec.Body)
	}
	// unload: unavailable again, reason names control.
	rec = post(t, h, "/control", `{"action":"unload","pipeline":"streaming"}`)
	if rec.Code != http.StatusOK {
		t.Fatalf("unload = %d %s", rec.Code, rec.Body)
	}
	def, _ = srv.pipelines.Get("streaming")
	if def.Available {
		t.Fatalf("streaming after unload = %+v", def)
	}
	// bare load reloads from remembered config.
	rec = post(t, h, "/control", `{"action":"load","pipeline":"streaming"}`)
	if rec.Code != http.StatusOK {
		t.Fatalf("bare reload = %d %s", rec.Code, rec.Body)
	}
	// unknown action/pipeline/model fail loud.
	for body, want := range map[string]int{
		`{"action":"explode","pipeline":"streaming"}`:       http.StatusBadRequest,
		`{"action":"load","pipeline":"nope"}`:               http.StatusNotFound,
		`{"action":"load","model":"nope","model_dir":"/x"}`: http.StatusNotFound,
		`{"action":"disable"}`:                              http.StatusBadRequest,
	} {
		if rec := post(t, h, "/control", body); rec.Code != want {
			t.Fatalf("control %s = %d, want %d", body, rec.Code, want)
		}
	}
}

// failed load leaves prior state untouched.
func TestControlLoadFailureKeepsState(t *testing.T) {
	srv, h := controlServer(t)
	srv.RegisterModelLoader(
		func(ctx context.Context, model, dir, python string, threads int) (asr.Recognizer, error) {
			return nil, fmt.Errorf("worker died")
		}, nil)
	rec := post(t, h, "/control",
		`{"action":"load","pipeline":"phoneme","model_dir":"/bad"}`)
	if rec.Code != http.StatusBadGateway {
		t.Fatalf("failed load = %d %s", rec.Code, rec.Body)
	}
	def, _ := srv.pipelines.Get("phoneme")
	if def.Available {
		t.Fatalf("phoneme available after failed load: %+v", def)
	}
	// dictation untouched.
	def, _ = srv.pipelines.Get("dictation")
	if !def.Available || !def.Enabled {
		t.Fatalf("dictation disturbed: %+v", def)
	}
}
