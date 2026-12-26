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
