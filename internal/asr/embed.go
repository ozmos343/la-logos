package asr

import _ "embed"

// EmbeddedWorker is the parakeet worker script, embedded
// in the brain binary. The deck host may stage the brain
// dependency executable apart from the module files, so
// asr/parakeet_worker.py beside the exe is not guaranteed
// to exist at spawn (device 2026-12-26: brain asr not
// ready, worker not found, artifact verified complete).
// The brain extracts this copy into its data dir when no
// on-disk worker is found. Keep byte-identical with
// asr/parakeet_worker.py; a test pins the equality.
//
//go:embed parakeet_worker.py
var EmbeddedWorker []byte

// EmbeddedZipaWorker is the phoneme worker script, same
// extraction story as EmbeddedWorker. Keep byte-identical
// with asr/zipa_worker.py.
//
//go:embed zipa_worker.py
var EmbeddedZipaWorker []byte

// EmbeddedStreamingWorker is the streaming zipformer
// worker script, same extraction story. Keep
// byte-identical with asr/streaming_worker.py.
//
//go:embed streaming_worker.py
var EmbeddedStreamingWorker []byte
