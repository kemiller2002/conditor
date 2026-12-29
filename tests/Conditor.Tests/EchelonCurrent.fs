/// The Registry echelon-current channel, as Conditor's tests pin it.
module EchelonCurrent

/// The linux-x64 selection of echelon-current 1.45.0 (the cut the owner
/// approved on 2026-12-08, echelon-registry#139 at 5ac3eba, resolved with the
/// Registry's own tools, channels/echelon-current/linux-x64.json, sha256
/// 46a15f48...) for every system that Conditor carries a component descriptor
/// for. Against 1.44.0 (sha256 80854f52...) it moves Praxis 3.26.0 -> 3.27.1
/// (init's starter workflow groups main per ref and passes CIP-001), Forma
/// 1.0.1 -> 1.3.1, Folio 0.4.1 -> 0.4.3 and the Echelon theme 1.1.0 -> 1.1.3
/// (qualified in Conditor 0.10.33), and Dokimos 0.12.0 -> 0.13.0, which has no
/// descriptor. 1.44.0 moved only Fides, Dokimos, Strata and limen-fsharp, none
/// of which has a descriptor, and 1.46.0 (echelon-registry#141, sha256
/// d47e5626...) moves only Fides 0.3.0 -> 0.4.0, so this list is also 1.46.0's.
/// 1.47.0 (proposed, echelon-registry#142) moves only Forma 1.3.1 -> 2.2.1;
/// Conditor qualifies that version, and this list and the presets move once the
/// owner approves the set.
/// Arca, Dokimos,
/// Percepta Semantic, Strata, Fides, Summa Contracts and Limen F# are selected
/// but have no Conditor descriptor (Conditor installs Arca through the
/// release-asset NuGet feed on Registry authority). When the channel moves,
/// update this list in the same change that qualifies the new versions and
/// moves the presets that follow the channel.
let selections =
    [ "praxis", "3.27.1"
      "ordo", "1.20.0"
      "percepta", "0.1.0"
      "visual-engineering", "1.0.1"
      "communication-engineering", "1.0.0"
      "tutela", "0.1.0"
      "aegis", "2.0.2"
      "limen", "0.9.1"
      "forma", "1.3.1"
      "echelon-theme", "1.1.3"
      "folio", "0.4.3" ]
