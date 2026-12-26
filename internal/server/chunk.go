package server

import (
	"encoding/binary"
	"math"
)

// chunked final decode (oz 2026-12-26): parakeet offline decode
// returns one block, so a 60s take is ~6s of nothing then all the
// text. chunked mode splits the take at silence boundaries and
// decodes segment by segment; the module inserts each segment as
// it lands. seams sit in silence, where a split costs nothing.

const (
	chunkFrameSamples = 320   // 20ms at 16khz
	chunkSilenceRMS   = 300   // frame rms below this is silence
	chunkMinSilence   = 400   // ms of silence that earns a split
	chunkMinSegment   = 2000  // ms; shorter speech merges forward
	chunkMaxSegment   = 15000 // ms; force-split long unbroken speech
	chunkPad          = 160   // ms of silence kept around a segment
)

// wavSamples16 extracts 16-bit mono samples from a riff wav.
func wavSamples16(audio []byte) []int16 {
	for off := 12; off+8 <= len(audio); {
		chunkID := string(audio[off : off+4])
		chunkSize := int(binary.LittleEndian.Uint32(audio[off+4 : off+8]))
		if chunkID == "data" {
			start := off + 8
			end := start + chunkSize
			if end > len(audio) {
				end = len(audio)
			}
			n := (end - start) / 2
			samples := make([]int16, n)
			for i := 0; i < n; i++ {
				samples[i] = int16(binary.LittleEndian.Uint16(audio[start+i*2:]))
			}
			return samples
		}
		off += 8 + chunkSize
		if chunkSize%2 == 1 {
			off++
		}
	}
	return nil
}

// encodeWav16 builds a 16khz mono 16-bit wav from samples.
func encodeWav16(samples []int16) []byte {
	dataBytes := len(samples) * 2
	wav := make([]byte, 44+dataBytes)
	copy(wav[0:], "RIFF")
	binary.LittleEndian.PutUint32(wav[4:], uint32(36+dataBytes))
	copy(wav[8:], "WAVEfmt ")
	binary.LittleEndian.PutUint32(wav[16:], 16)
	binary.LittleEndian.PutUint16(wav[20:], 1)
	binary.LittleEndian.PutUint16(wav[22:], 1)
	binary.LittleEndian.PutUint32(wav[24:], 16000)
	binary.LittleEndian.PutUint32(wav[28:], 32000)
	binary.LittleEndian.PutUint16(wav[32:], 2)
	binary.LittleEndian.PutUint16(wav[34:], 16)
	copy(wav[36:], "data")
	binary.LittleEndian.PutUint32(wav[40:], uint32(dataBytes))
	for i, s := range samples {
		binary.LittleEndian.PutUint16(wav[44+i*2:], uint16(s))
	}
	return wav
}

type segmentRange struct{ start, end int } // sample indices, end exclusive

// splitSegments cuts samples at silence boundaries. returns ranges
// covering the speech in order; pure silence returns one range over
// the whole take so the recognizer still answers empty text.
func splitSegments(samples []int16) []segmentRange {
	if len(samples) == 0 {
		return nil
	}
	frames := (len(samples) + chunkFrameSamples - 1) / chunkFrameSamples
	silent := make([]bool, frames)
	for f := 0; f < frames; f++ {
		lo := f * chunkFrameSamples
		hi := lo + chunkFrameSamples
		if hi > len(samples) {
			hi = len(samples)
		}
		var sum float64
		for _, s := range samples[lo:hi] {
			sum += float64(s) * float64(s)
		}
		rms := math.Sqrt(sum / float64(hi-lo))
		silent[f] = rms < chunkSilenceRMS
	}
	frameMs := chunkFrameSamples * 1000 / 16000
	minSilenceFrames := chunkMinSilence / frameMs
	minSegmentFrames := chunkMinSegment / frameMs
	maxSegmentFrames := chunkMaxSegment / frameMs
	padFrames := chunkPad / frameMs

	// speech runs separated by >= minSilence of silence.
	type run struct{ start, end int } // frames
	var runs []run
	start := -1
	silenceRun := 0
	for f := 0; f < frames; f++ {
		if silent[f] {
			silenceRun++
			if start >= 0 && silenceRun >= minSilenceFrames {
				runs = append(runs, run{start, f - silenceRun + 1})
				start = -1
			}
		} else {
			if start < 0 {
				start = f
			}
			silenceRun = 0
		}
	}
	if start >= 0 {
		runs = append(runs, run{start, frames - silenceRun})
	}
	if len(runs) == 0 {
		return []segmentRange{{0, len(samples)}}
	}

	// merge short runs forward; force-split overlong runs at the
	// quietest frame near the cap.
	var merged []run
	for _, r := range runs {
		if len(merged) > 0 && merged[len(merged)-1].end-merged[len(merged)-1].start < minSegmentFrames {
			merged[len(merged)-1].end = r.end
		} else {
			merged = append(merged, r)
		}
	}
	var out []segmentRange
	for _, r := range merged {
		for r.end-r.start > maxSegmentFrames {
			cut := quietestFrame(samples, silent, r.start+minSegmentFrames, r.start+maxSegmentFrames)
			out = append(out, frameRange(cut, r.start, padFrames, frames, len(samples)))
			r.start = cut
		}
		out = append(out, frameRange(r.end, r.start, padFrames, frames, len(samples)))
	}
	return out
}

func frameRange(endFrame, startFrame, padFrames, frames, totalSamples int) segmentRange {
	lo := startFrame - padFrames
	if lo < 0 {
		lo = 0
	}
	hi := endFrame + padFrames
	if hi > frames {
		hi = frames
	}
	end := hi * chunkFrameSamples
	if end > totalSamples {
		end = totalSamples
	}
	return segmentRange{lo * chunkFrameSamples, end}
}

func quietestFrame(samples []int16, silent []bool, lo, hi int) int {
	best, bestRMS := lo, math.Inf(1)
	for f := lo; f < hi && f < len(silent); f++ {
		if silent[f] {
			return f
		}
		s := f * chunkFrameSamples
		e := s + chunkFrameSamples
		if e > len(samples) {
			e = len(samples)
		}
		var sum float64
		for _, v := range samples[s:e] {
			sum += float64(v) * float64(v)
		}
		if rms := math.Sqrt(sum / float64(e-s)); rms < bestRMS {
			best, bestRMS = f, rms
		}
	}
	return best
}
