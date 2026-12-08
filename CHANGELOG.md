# Changelog

Released versions are the `vX.Y.Z` tags; the version is `<Version>` in
`Directory.Build.props` and `release/requested-version.txt` requests a release.
Entries start at 0.10.31; earlier history is in the git tags and pull requests.

## 0.10.33

- **Qualifies Praxis 3.26.1, Forma 1.3.1, Folio 0.4.3 and the Echelon theme
  1.1.3** (registered in echelon-registry#130), so REG-RU-007 lets
  echelon-current select them. Each is an exact qualification, checked against
  the release's checksums and exercised through a real `upgrade --current`
  from the echelon-current 1.43.0 versions (WI-0094):
  - Praxis 3.26.1 is a patch: `praxis foundations verify` adds a report-only
    reliability declaration check and recognises plain-HTML Forma classes. The
    lifecycle commands, `provides` and `release.json` compatibility are
    unchanged. It is an embedded qualified lifecycle target from 3.26.0.
  - Forma 1.3.1 adds classes, patterns, icons and `./custom-media.css` since
    1.0.1 and removes or renames nothing (QD-004), so 1.0.1 -> 1.3.1 crosses no
    breaking boundary. 1.0.2 to 1.3.0 stay unqualified.
  - Folio 0.4.3 adapts its Forma icon tools to the Forma 1.x `forma-`
    namespace and records its version in `window.__ECHELON_RUNTIME__`. Its
    licence is now PolyForm-Noncommercial-1.0.0 (0.4.1: MIT). Its release
    asset is in the descriptor, so a scaffold and a foundations
    `releaseArtifact` move to it.
  - The Echelon theme 1.1.3 corrects colours to WCAG AA. Its files, exports and
    load order are unchanged from 1.1.0. 1.1.1 and 1.1.2 stay unqualified.
- **Re-lock after installing.** The praxis, forma, folio and echelon-theme
  descriptors change, so run `conditor init` once in an existing project.
  Versions do not change.
- The indy-init preset keeps following echelon-current, which does not select
  these versions yet. The defaults are unchanged.

## 0.10.32

- **The bootstrap retries transient downloads.** `scripts/install.sh` fetched
  the release binary and `checksums.txt` with a bare `curl -fsSL`, so one
  intermittent GitHub release-asset failure (HTTP 618, `jwt:expired`) aborted
  the install; consumers' CI hit it repeatedly. Both downloads now retry five
  times, three seconds apart, with `--retry-all-errors` where the local curl
  supports it (7.71+). The checksum is still verified (conditor#150, WI-0091).

## 0.10.31

Fixes found bootstrapping a new application (Aevor) with 0.10.30 and the
`fsharp-limen-web` scaffold.

- **Claude defaults v1 now ship.** 0.10.30 was cut before conditor#148
  (CON-378..381) merged, so its `.claude/settings.json` had no `"model"` and no
  read denies, contrary to `docs/claude-code-defaults.md`. 0.10.31 is the first
  release containing them. Nothing in the template changed; run
  `conditor init` again after upgrading and the additive merge adds them. (WI-0088)
- **Scaffold: FSharp.Core is pinned.** `Directory.Build.props` sets
  `FSharpCoreImplicitPackageVersion` to 10.1.400, which Aegis 2.0.2 requires.
  Restore no longer fails with NU1605 on a .NET 10 SDK with an older implicit
  FSharp.Core. Repositories already scaffolded keep their own `Directory.Build.props`
  (a scaffold is a seed) and add the same property by hand. (WI-0086)
- **Scaffold: `src/kernel/print.html` only with Folio.** It is emitted, and the
  smoke suite loads it, only when Folio is declared, and it uses the `forma-`
  element namespace from Forma 1.0.0 (`ef-` before). The scaffold's own browser
  smoke test no longer fails on a missing Folio. (WI-0087)
- **`workstation apply` reports registration failure.** A registration Praxis
  refuses no longer ends in
  "Workstation ready."; it prints `REGISTRATION FAILED`, says the workstation is
  not ready and exits 4. A missing or unusable Praxis (`unavailable`, `misconfigured`) stays non-fatal, and
  is now stated. Without `--target-id`, registration now uses the default environment target `workstation` instead of being refused. (WI-0089)
- **Downloads retry transient failures.** Workstation, offline-bundle, npm and
  NuGet release-asset downloads retry 5xx, 408, 429, 618 (`jwt:expired`) and
  network errors with exponential backoff (4 attempts, 1 s base;
  `CONDITOR_DOWNLOAD_ATTEMPTS`, `CONDITOR_DOWNLOAD_BACKOFF_MS`). Checksum and
  receipt verification are unchanged and an integrity mismatch is never
  retried. The final error names the URL and the attempts. (WI-0090)
