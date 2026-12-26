namespace CasuDeck.LaLogos
{
    // brain sha256 injected by ci before publish: the
    // checked-in value is zeros (a local build that never
    // ships); ci rewrites this file with the built brain
    // binary's hash, and the same value lands in
    // module.json dependencies. host refuses a generation
    // where code and manifest disagree (contract v16).
    internal static class BrainDependencySha256
    {
        public const string Value =
            "0000000000000000000000000000000000000000000000000000000000000000";
    }
}
