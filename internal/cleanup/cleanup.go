// Package cleanup is the deterministic half of the la.logos cleanup
// pipeline, ported from eval/cleanup.py where it was measured: rules own
// punctuation, glossary substitution, and the lowercase-everything final
// pass. The optional llm judgment step (filler and self-corrections only)
// is gated by the divergence check; the lenovo bench (eval/lenovo-report.md)
// settled v1's synchronous path as rules-only, so the llm path here is the
// seam for the optional async pass, not the default.
package cleanup

import (
	"regexp"
	"sort"
	"strings"
)

// Glossary maps heard/variant forms to canonical written forms. Canonical
// forms are lowercase already (product rule: lowercase everything).
type Glossary map[string]string

// SeedGlossary is the seeded glossary from the eval spike, unchanged.
func SeedGlossary() Glossary {
	return Glossary{
		"casu deck":     "casu-deck",
		"casudeck":      "casu-deck",
		"casu consulto": "casuconsulto",
		"la playa":      "la.playa",
		"la logos":      "la.logos",
		"la irc":        "la.irc",
		"baca lima":     "bacalima",
		"back a lima":   "bacalima",
		"ip tables":     "iptables",
		"ipchains":      "iptables",
		"tacitus":       "tacitus",
		"ozmos":         "ozmos",
		"wispr":         "wispr",
		"whisper flow":  "wispr flow",
		"sherpa onyx":   "sherpa-onnx",
		"sherpa onnx":   "sherpa-onnx",
		"parakeet":      "parakeet",
		"ollama":        "ollama",
		"wpf":           "wpf",
		"net eight":     ".net 8",
		"dot net":       ".net",
		// Punctuation normalization inserts a space after a period that is
		// followed by a letter, which splits already-canonical dotted
		// forms ("la.playa" -> "la. playa"). These variants put them back.
		// The eval corpus never contained a canonical dotted form in raw
		// output, so this case was unmeasured there; parakeet output on
		// jargon is exactly where it would appear.
		"la. playa": "la.playa",
		"la. logos": "la.logos",
		"la. irc":   "la.irc",
		". net":     ".net",
	}
}

// ApplyGlossary substitutes variant forms with canonical forms, longest
// variants first so "casu deck" wins over any shorter overlap.
func (g Glossary) ApplyGlossary(text string) string {
	variants := make([]string, 0, len(g))
	for v := range g {
		variants = append(variants, v)
	}
	sort.Slice(variants, func(i, j int) bool {
		if len(variants[i]) != len(variants[j]) {
			return len(variants[i]) > len(variants[j])
		}
		return variants[i] < variants[j]
	})
	out := text
	for _, variant := range variants {
		// Prefix capture instead of \b at the start: variants like ". net"
		// begin with a non-word character, where \b never matches.
		re := regexp.MustCompile(`(?i)(^|[^A-Za-z0-9])` + regexp.QuoteMeta(variant) + `\b`)
		out = re.ReplaceAllString(out, "${1}"+g[variant])
	}
	return out
}

// removeSpaceBeforePunct drops whitespace before punctuation, except a
// period that starts a dotted token (".net"): that space is the word
// boundary, and eating it glues the token onto the previous word.
func removeSpaceBeforePunct(text string) string {
	runes := []rune(text)
	var b strings.Builder
	for i, r := range runes {
		if r == ' ' || r == '\t' || r == '\n' {
			// look ahead past the whitespace run
			j := i
			for j < len(runes) && (runes[j] == ' ' || runes[j] == '\t' || runes[j] == '\n') {
				j++
			}
			if j < len(runes) && strings.ContainsRune(",.!?;:", runes[j]) {
				dottedToken := runes[j] == '.' && j+1 < len(runes) && isLetter(runes[j+1])
				if !dottedToken {
					continue
				}
			}
		}
		b.WriteRune(r)
	}
	return b.String()
}

var (
	dotRun        = regexp.MustCompile(`\.{2,}`)
	doubleComma   = regexp.MustCompile(`,\s*,`)
	whitespaceRun = regexp.MustCompile(`\s+`)
)

// NormalizePunctuation matches eval/cleanup.py: no space before
// punctuation, space after punctuation before a letter, dot runs and
// double commas collapsed, whitespace collapsed.
func NormalizePunctuation(text string) string {
	out := removeSpaceBeforePunct(text)
	out = spaceAfterPunct(out)
	out = dotRun.ReplaceAllString(out, ".")
	out = doubleComma.ReplaceAllString(out, ",")
	out = whitespaceRun.ReplaceAllString(out, " ")
	return strings.TrimSpace(out)
}

// spaceAfterPunct inserts a space after [,.!?;:] when a letter follows.
// Written as a scan because Go's regexp has no lookahead.
func spaceAfterPunct(text string) string {
	var b strings.Builder
	runes := []rune(text)
	for i, r := range runes {
		b.WriteRune(r)
		if strings.ContainsRune(",.!?;:", r) && i+1 < len(runes) && isLetter(runes[i+1]) {
			b.WriteRune(' ')
		}
	}
	return b.String()
}

func isLetter(r rune) bool {
	return (r >= 'a' && r <= 'z') || (r >= 'A' && r <= 'Z')
}

// RulesOnly is the deterministic path: punctuation, then glossary, then
// lowercase everything. Punctuation first: normalizing after glossary
// would split canonical forms like la.playa into "la. playa".
func (g Glossary) RulesOnly(raw string) string {
	return strings.ToLower(g.ApplyGlossary(NormalizePunctuation(raw)))
}

var wordRe = regexp.MustCompile(`[a-z0-9][a-z0-9.\-']*`)

func words(text string) []string {
	return wordRe.FindAllString(strings.ToLower(text), -1)
}

// filler words whose deletion is free in the divergence check. Multiword
// filler ("you know", "i mean") is excluded, as in the eval: the check
// counts single words.
var filler = map[string]bool{
	"um": true, "uh": true, "erm": true, "hmm": true, "like": true,
}

// Divergence measures how far cleaned drifted from raw in content-word
// terms. Inserted counts cleaned words not present in raw (the model
// inventing); dropped content counts raw non-filler words missing from
// cleaned (the model deleting substance). Filler drops are free, and
// self-correction resolution legitimately drops a few content words, so
// dropped content gets a budget and inserted gets almost none.
type Divergence struct {
	Inserted       int
	DroppedContent int
	RawWords       int
	CleanWords     int
}

func MeasureDivergence(raw, cleaned string) Divergence {
	rawW, cleanW := words(raw), words(cleaned)
	rawC, cleanC := counter(rawW), counter(cleanW)
	inserted, dropped := 0, 0
	for w, n := range cleanC {
		if n > rawC[w] {
			inserted += n - rawC[w]
		}
	}
	for w, n := range rawC {
		if n > cleanC[w] {
			dropped += n - cleanC[w]
		}
	}
	droppedFiller := 0
	for f := range filler {
		if rawC[f] > cleanC[f] {
			droppedFiller += rawC[f] - cleanC[f]
		}
	}
	return Divergence{
		Inserted:       inserted,
		DroppedContent: dropped - droppedFiller,
		RawWords:       len(rawW),
		CleanWords:     len(cleanW),
	}
}

func counter(ws []string) map[string]int {
	c := make(map[string]int, len(ws))
	for _, w := range ws {
		c[w]++
	}
	return c
}

// Divergence budgets, settled on the lenovo bench against real model
// output (eval/lenovo-report.md): inserted <= max(1, 5% of cleaned),
// dropped content <= max(5, 35% of raw). The absolute floors exist
// because a self-correction in a short take legitimately drops several
// words out of few, and one connective word is not invention.
const (
	MaxInsertedFrac       = 0.05
	MaxDroppedContentFrac = 0.35
)

// DivergenceOK reports whether cleaned stayed within budget of raw. Both
// sides go through the same rules first, else glossary substitutions
// (casu deck -> casu-deck) count as model invention/deletion.
func (g Glossary) DivergenceOK(raw, cleaned string) bool {
	d := MeasureDivergence(g.RulesOnly(raw), cleaned)
	dropBudget := maxFloat(5, MaxDroppedContentFrac*float64(d.RawWords))
	insertBudget := maxFloat(1, MaxInsertedFrac*float64(d.CleanWords))
	return float64(d.Inserted) <= insertBudget &&
		float64(d.DroppedContent) <= dropBudget
}

func maxFloat(a, b float64) float64 {
	if a > b {
		return a
	}
	return b
}

// Cleanup paths recorded on each take.
const (
	PathRulesOnly = "rules-only"
	PathLLMRules  = "llm+rules"
	PathFallback  = "fallback-divergence"
)

// Clean runs the pipeline. With no llm output it is the v1 synchronous
// path: rules only. With llm output (the optional async pass), rules
// still own glossary/casing/punctuation over the model's edit, and the
// divergence check falls back to rules-only if the model wandered.
func (g Glossary) Clean(raw, llmOutput string) (text, path string) {
	if llmOutput == "" {
		return g.RulesOnly(raw), PathRulesOnly
	}
	candidate := g.RulesOnly(llmOutput)
	if g.DivergenceOK(raw, candidate) {
		return candidate, PathLLMRules
	}
	return g.RulesOnly(raw), PathFallback
}
