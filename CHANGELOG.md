# Changelog

Released versions are the `vX.Y.Z` tags; the version is `<Version>` in
`Directory.Build.props` and `release/requested-version.txt` requests a release.
Entries start at 0.10.31; earlier history is in the git tags and pull requests.

## 0.10.37

- **Qualifies Forma 2.2.1**, so the Registry may select it (echelon-current
  1.47.0, proposed in echelon-registry#142; WI-0107). 1.4.0 to 2.2.0 stay
  unqualified.
  - **Forma 2.0.0 is a breaking boundary.** It renames nothing, but it changes
    the layout of existing pages and its checker refuses some markup that 1.x
    accepted. `upgrade --current` names the boundary in the plan. Review your
    pages at wide and narrow widths before you authorize it.
  - The default and the indy-init preset stay where they are until the owner
    approves 1.47.0.
  - **Re-lock after installing.** The forma descriptor changes, so run
    `conditor init` once in an existing project that declares Forma. Versions
    do not change.
- **`conditor repo create` no longer publishes files it did not write.** In a
  repository without commits it used to commit and push everything Git did not
  ignore. It now stops, names the files that neither Conditor nor its components
  wrote, and changes nothing. Move or ignore them, or add
  `--include-other-files` to publish them. A repository that an earlier release
  initialized, or where `git init` ran after `conditor init`, has no record of
  Conditor's files, so every file is named once. If a Git hook changes that
  first commit, Conditor undoes it and stops before anything is published.
- **Git output is read as UTF-8 on every platform**, so names with other
  letters are right on Windows too.
- **A failed workstation upgrade keeps the version that worked.** Rollback
  puts back the command the run replaced, with its ownership record and
  receipt, instead of removing it.
- **A NuGet feed uses the configuration file .NET reads.** An existing
  `nuget.config` is edited in place. Two files that differ only in letter case
  are refused, and `conditor verify` reports them: merge them into
  `nuget.config`. An added `nuget.org` source goes after any `<clear/>`.
- **A NuGet feed no longer hides your other package sources.** Every source in
  use stays searched, with those .NET inherits from parent directories, your
  user configuration and the machine. Conditor maps each one by name in the
  repository's `NuGet.config`; it never writes an inherited address or
  credential, and refuses an inherited source name that may hold one. The commands print
  the names: check them before you commit the file. A mapping you wrote is not
  changed. A personal mapping is copied only when `nuget.org` still serves every
  package that matches no other pattern; the patterns are printed, because
  packages that match them need that source on every machine. See `docs/nuget-feed-contract.md`.
- **Repositories set up the old way are repaired.** `conditor verify` now fails
  when the repository's file declares a source that the old mapping left out.
  `conditor upgrade` or `conditor upgrade --current` maps it, so .NET looks for
  every package there again; the message says how to keep a restriction. `conditor doctor`
  warns about a source that only your machine has.
- **A failed `init`, `repair` or `upgrade` puts the feed files back.**
  `NuGet.config` and `vendor/nuget` are as they were, and the message says so.
  A vendored package that is replaced because its bytes changed is named.
- **An inherited setting can no longer send a feed package elsewhere.** A
  parent or user configuration that maps a feed package to another source, or
  that defines or disables `echelon-vendor`, is refused, and the file is named.
- **NuGet configuration problems are found while planning.** `conditor init`,
  `conditor upgrade` and `conditor upgrade --current --check` report them before
  any tool is upgraded or file is written.
- **Entries before a `<clear/>` no longer count** in a NuGet configuration, as
  in .NET. `conditor verify` now reports a feed that a `<clear/>` drops.
- **A NuGet version change moves every way of writing a pin**, and drift and
  `upgrade --current` read them too: `Version` before `Include`, single quotes, `Update`,
  a `<Version>` element and `VersionOverride`. An upgrade now refuses such a
  pin when it is at another version or set through a property.
- **A damaged Conditor block in a shell profile is refused.** The installer,
  `workstation apply` and `uninstall` no longer drop the lines after a block
  whose closing line is missing. The message says how to repair the file.
- **Scaffolded workflows say why they fail.** The test step prints the output
  of a failing run, and the credential scan passes the documented test
  deployment. An existing repository keeps its own workflow files: copy the
  `Test` step of `build-and-test.yml` and `candidate-acceptance.yml` (and of a
  library's `release.yml`) and the `Scan the site for credentials` step of
  `deploy-pages.yml` from a new scaffold.
- **The remote Codex run summary treats the target's mission state as text**
  and shows the repository, branch and mode again. The remote bootstrap summary
  shows its repository, preset and branch again.

## 0.10.36

- **echelon-current 1.46.0 kickoff-set qualification** (echelon-registry#141).
  The linux-x64 set (sha256 d47e5626...) is vendored. Against 1.45.0 it moves
  only Fides 0.3.0 -> 0.4.0, a NuGet library without a Conditor descriptor
  that Conditor installs through the release-asset feed on Registry
  authority. Fides 0.4.0 ships a fifth package,
  `EchelonFoundry.Fides.Authority`. `WebScaffoldTests.runKickoffSet1460`
  checks the set against the published release digests, that no descriptor
  selection or native tool moves, and that the kickoff manifest plans the same
  scaffold as under 1.45.0. No Conditor source changes; no qualified version
  is added or removed.

## 0.10.35

- **Qualifies Praxis 3.27.1** (echelon-registry#139), so REG-RU-007 lets
  echelon-current 1.45.0 select it. It is an exact qualification, checked
  against the release's checksums and exercised through a real
  `upgrade --current` from the echelon-current 1.44.0 Praxis 3.26.0 and
  from 3.27.0 (WI-0100). It is an embedded qualified lifecycle target from
  3.27.0, 3.26.1 and 3.26.0; 3.27.2 and 3.28.0 are refused.
  - A patch (praxis#326): the starter `praxis-validation.yml` that `init`
    installs groups every ref, `main` included, per ref and never cancels
    `main`, so a fresh repository passes `conditor ci-policy check`. CIP-001
    is unchanged: Praxis conformed to it (Conditor #155 was closed unmerged;
    WI-0098 is complete).
  - `praxis upgrade` keeps a repository's own shared
    `praxis-validation.yml`. A repository initialized with Praxis 3.27.0
    keeps its per-commit `main` group, and its CIP-001 finding, until
    `concurrency.group` is changed by hand to
    `${{ github.workflow }}-${{ github.event_name }}-${{ github.ref }}`
    (GV-CI-BATCH-001 1.1.0). Repositories initialized before 3.27.0 are
    already grouped per ref.
  - The lifecycle commands, launchers, `provides` and `release.json`
    compatibility are unchanged from 3.27.0.
- **echelon-current 1.45.0 kickoff-set qualification.** The linux-x64 set
  (sha256 46a15f48...) is vendored. Against 1.44.0 it moves Praxis 3.26.0 ->
  3.27.1, Dokimos 0.12.0 -> 0.13.0, Forma 1.0.1 -> 1.3.1, Folio 0.4.1 ->
  0.4.3 and the Echelon theme 1.1.0 -> 1.1.3 (Forma, Folio and the theme
  were qualified in 0.10.33). A CI job installs its native tools from the
  real release bytes, verifies every receipt and the published Dokimos and
  web-package digests, builds, tests and browser-smokes the kickoff
  repository, and upgrades a 1.44.0 repository to the set with exactly the
  four declared transitions.
- **The indy-init preset follows echelon-current 1.45.0:** Praxis 3.27.1,
  Forma 1.3.1, the Echelon theme 1.1.3 and Folio 0.4.3. Folio 0.4.3 is
  licensed PolyForm-Noncommercial-1.0.0 (0.4.1: MIT).
- **`conditor doctor` proves a NuGet feed in process** (WI-0097). It no
  longer reports "NuGet feed actions must be executed by the Conditor
  installer" for every project that declares limen-fsharp, Arca or another
  release-asset NuGet library: it checks the feed lock, every vendored
  package digest and NuGet.config, as `conditor verify` does.
- **Re-lock after installing.** The praxis descriptor changes, so run
  `conditor init` once in an existing project. Versions do not change.

## 0.10.34

- **Qualifies Praxis 3.27.0** (registered in echelon-registry#135), so
  REG-RU-007 lets echelon-current select it. It is an exact qualification,
  checked against the release's checksums and exercised through a real
  `upgrade --current` from the echelon-current 1.43.0 Praxis 3.26.0 (WI-0096).
  It is an embedded qualified lifecycle target from 3.26.1 and 3.26.0.
  - `praxis work complete` refuses `tests` evidence that is a TRX or JUnit
    report recording a failure, no passing test or (TRX) a run finished before
    the work item started (praxis#324).
  - `praxis validate` errors on a complete or abandoned work item that the
    event log has no `work.completed` or `work.abandoned` event for.
  - The init, verify, doctor and upgrade commands, `provides` and
    `release.json` compatibility are unchanged from 3.26.1. The installed
    scaffold changes, so this is not a stamp-only upgrade. An upgrade refreshes
    the `praxis` and `praxis.ps1` launchers, which now retry downloads, and
    keeps the repository's own shared `praxis-validation.yml`.
  - A fresh `init` installs a `praxis-validation.yml` that groups runs on
    main by commit and never cancels them (praxis WI-0106).
    `conditor ci-policy check` reports that as CIP-001.
- **echelon-current 1.44.0 kickoff-set qualification.** The linux-x64 set
  (sha256 80854f52...) is vendored. A CI job installs its native tools from
  the real release bytes and verifies every receipt. It builds the kickoff
  engine on limen-fsharp 0.9.1 and upgrades a 1.43.0 repository to the set.
  Fides 0.3.0, Dokimos 0.12.0, Strata 0.1.2 and limen-fsharp 0.9.1 have no
  Conditor descriptor, so no descriptor changes and the indy-init preset is
  unchanged.
- **Re-lock after installing.** The praxis descriptor changes, so run
  `conditor init` once in an existing project. Versions do not change.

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
