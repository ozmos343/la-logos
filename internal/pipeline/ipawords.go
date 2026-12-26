package pipeline

import "strings"

// ipaLexicon is the seed pronunciation lexicon for the
// ipa->words madness pipeline: common english plus oz
// vocabulary, ipa without stress marks. nearest match by
// edit distance over phoneme runes; no accuracy claim,
// the madness is the point. grows by declaration.
var ipaLexicon = map[string]string{
	"the": "ðə", "a": "ə", "i": "aɪ", "you": "ju", "it": "ɪt",
	"is": "ɪz", "to": "tu", "and": "ænd", "that": "ðæt",
	"this": "ðɪs", "what": "wʌt", "hello": "həloʊ",
	"world": "wɜrld", "yes": "jɛs", "no": "noʊ",
	"test": "tɛst", "testing": "tɛstɪŋ", "dictation": "dɪkteɪʃən",
	"overlay": "oʊvərleɪ", "pipeline": "paɪplaɪn",
	"phoneme": "foʊnim", "model": "mɑdəl", "voice": "vɔɪs",
	"text": "tɛkst", "brain": "breɪn", "shell": "ʃɛl",
	"module": "mɑdʒul", "caps": "kæps", "hold": "hoʊld",
	"release": "rɪlis", "enter": "ɛntər", "cancel": "kænsəl",
	"glossary": "ɡlɑsəri", "cleanup": "klinʌp",
	"lowercase": "loʊərkeɪs", "insert": "ɪnsɜrt",
	"record": "rɛkərd", "speak": "spik", "word": "wɜrd",
	"words": "wɜrdz", "sound": "saʊnd", "sounds": "saʊndz",
	"music": "mjuzɪk", "guitar": "ɡɪtɑr", "coffee": "kɑfi",
	"morning": "mɔrnɪŋ", "night": "naɪt", "today": "tədeɪ",
	"tomorrow": "təmɑroʊ", "please": "pliz", "thanks": "θæŋks",
	"oz": "ɑz", "tacitus": "tæsɪtəs", "casu": "kɑsu",
	"deck": "dɛk", "logos": "loʊɡoʊs", "playa": "plaɪə",
	"bidipoqo": "bɪdɪpoʊkoʊ", "bacalima": "bɑkəlimə",
	"bownser": "baʊnsər", "hardchats": "hɑrdtʃæts",
	"iptables": "aɪpiteɪbəlz", "keybind": "kibaɪnd",
	"parakeet": "pærəkit", "sherpa": "ʃɜrpə",
	"austin": "ɑstɪn", "texas": "tɛksəs",
}

// IPAWords maps an ipa phoneme stream to nearest english
// words. word boundaries are "|" or "/" separators when
// present; a bare stream is one word. spaces between
// phonemes are ignored. unknown/empty input passes
// through unchanged rather than inventing words.
func IPAWords(ipa string) string {
	ipa = strings.TrimSpace(ipa)
	if ipa == "" {
		return ""
	}
	groups := strings.FieldsFunc(ipa, func(r rune) bool {
		return r == '|' || r == '/'
	})
	if len(groups) == 0 {
		return ipa
	}
	words := make([]string, 0, len(groups))
	for _, g := range groups {
		compact := strings.ReplaceAll(strings.TrimSpace(g), " ", "")
		if compact == "" {
			continue
		}
		words = append(words, nearestWord(compact))
	}
	if len(words) == 0 {
		return ipa
	}
	return strings.Join(words, " ")
}

func nearestWord(ipa string) string {
	best, bestDist := "", 1<<30
	for word, pron := range ipaLexicon {
		d := editDistance([]rune(ipa), []rune(pron))
		if d < bestDist || (d == bestDist && word < best) {
			best, bestDist = word, d
		}
	}
	return best
}

func editDistance(a, b []rune) int {
	prev := make([]int, len(b)+1)
	for j := range prev {
		prev[j] = j
	}
	for i := 1; i <= len(a); i++ {
		cur := make([]int, len(b)+1)
		cur[0] = i
		for j := 1; j <= len(b); j++ {
			cost := 1
			if a[i-1] == b[j-1] {
				cost = 0
			}
			cur[j] = min(cur[j-1]+1, prev[j]+1, prev[j-1]+cost)
		}
		prev = cur
	}
	return prev[len(b)]
}
