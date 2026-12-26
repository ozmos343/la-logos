# provenance

rulings and superseded shapes behind `spec.md`. spec body carries the
current rule only; this file keeps the quotes and dates.

- 2026-12-17: oz named la.logos, settled go brain + wpf shell,
  standalone v1 first with deck port later, caps gesture map,
  command-endpoint model. detail in `research.md` and spec history.
- 2026-12-24: oz said make it happen; brain slice built, standalone
  shell slice built 2026-12-25 and ci-tested. device install found no
  shared .net runtime on the lenovo (deck modules ride the host's
  bundled runtime; nothing had ever installed one) and a shell crash
  in the http client connect path (fixed, `5570108`).
- 2026-12-25 ~20:55 cst, oz, module-first ruling: "Don't design it as
  a shell design it as an injectable module that also happens to have
  a brain as a dependency. Just like the rest of this works we have
  the daemon for CasuDeck and then we have the shell and they're two
  different things. Like why would you design it in a way that's
  different from the entire rest of the thing you're trying to
  integrate it into."
- 2026-12-25 ~20:56 cst, oz, dependency lifecycle: "there needs to be
  like an idea of the shells can have dependencies like La Logos will
  have a dependency on the sidecar so like whenever La Logos is
  loaded it can declare the dependency and say this needs to be
  running while I'm running so if it goes down it can start it back
  up and if La Logos goes down or gets unloaded it can just kill the
  sidecar or whatever."
- superseded by the ruling: standalone-first sequencing, standalone
  shell as v1 surface, framework-dependent publish default, tray +
  settings window, ssh-grant install. the standalone shell code stays
  in tree as reference until the module proves out on device; its pure
  logic (`shell/Logos.Core`) is the module's logic.
- 2026-12-26 ~04:21 cst, oz: chunked final decode as an option
  ("can we try like having that as an option") after a 40s take's
  ~4s decode void; enter ends transcription, inserts, then sends
  an enter keystroke ("being able to press enter to end the
  transcription would be useful", refined same minute: end + send
  in a message box, chunked enter after last segment).
- 2026-12-26 ~05:15–05:17 cst, oz, streaming mode: word-at-a-time
  musing ("could we just have it transcribe one word at a time?...
  that would be absurd or would it?"), then "i wish there was some
  way to get it to output like have the transcription model stream
  its outputs", formatted properly as it decodes. tacitus framing:
  streaming transducer pipeline, raw tokens to overlay live,
  formatted insertion on segment boundaries, final replace
  optional. oz go ~05:17 cst: "yeah, let's try building that as a
  mode."
- 2026-12-26 ~04:22–04:25 cst, oz, pipeline model: phoneme toy
  first ("similar thing to what bacca lima does, but make it real
  time... transcribe phonemes live as i speak them", "just a pure
  toy"), then generalization: "la.logos could be a thing that it's
  like a voice to text interface. it doesn't really care about what
  kind of text it produces or what kind of voices it receives. all
  it cares about is putting up an overlay, displaying the
  information in the overlay, then receiving voice, sending that to
  its model and receiving text out and putting that in the overlay.
  so you could swap the models around. you could also add a notion
  of processors in between. so like it could do a thing that would
  turn speech into phoneme, like ipa values, and then just output
  that. or you could do another one that could turn it into ipa and
  then have another model that would turn that into the nearest
  english words just to see what sort of madness that you could do
  that way." tacitus framing (pipeline definitions, keybind selects
  pipeline, insertion optional, phoneme toy proves it) oz go
  04:25 cst: "then write that shit, dog."
- 2026-12-26 ~05:26 cst, oz device defect: "that's funny, when i
  press f9 twice it enables calf caps lock" (f9 = logos.phoneme
  bind). ruling carried in fix: caps toggle is caps-bind only;
  non-caps pipeline double-tap cancels without flipping caps.
- 2026-12-26 ~05:27 cst, oz addendum (relayed): phoneme pipeline
  should insert phonemes into input/window when done, like regular
  transcription; ipa-words likewise insert-capable. sink flipped
  overlay → insert for both, superseding the overlay-only toy shape
  above.
- 2026-12-26 ~07:40 cst, oz: streaming model dir set in settings
  but brain spawned before it, toast said not set, dictation key
  then stopped starting. oz: "the brain needs to be able to have
  control messages sent to it to tell it to load or unload
  certain things or like enable or disable certain things
  because I don't want to have to restart it just to fucking do
  something like this". tacitus trace: failed streaming start
  left gesture machine in toggle-recording; caps press read as
  toggle-stop of the dead take. fixes: POST /control
  load/unload/enable/disable + module settings sync; abort/reset
  on any pipeline start failure.
