# Work Queue

| ID | Work | Status | Tags | Priority |
|---|---|---|---|---|
| CON-ACC-PREFLIGHT | CON-ACC-PREFLIGHT | complete |  |  |
| INDY-0001 | CI smoke checks follow the web scaffold's root package.json | complete | ci, scaffold | high |
| INDY-0002 | conditor requirements import: pinned planning documents to Praxis slice work items with a full trace | complete | requirements, indy-init | high |
| INDY-0003 | conditor supervise: sustainable headless Claude launch with explicit permission mode, resume on exit and a deadline | complete | launcher, indy-init | high |
| INDY-0004 | Indy day-of defaults: demo-readiness never-cut, baseline security and trace view as slice acceptance criteria, Pages deploy, AI, persistence, organizer and demo decisions | complete | indy-init, requirements | high |
| ROS-INSTALL-3-7-1 | ROS-INSTALL-3-7-1 | complete |  |  |
| WI-0001 | Govern conditor with Praxis 3.7.1 and Ordo 1.4.0 | complete | praxis, ordo, toolchain | medium |
| WI-0002 | Safe fail-closed current-upgrade contract for package-distributed web bindings (limen, forma, folio); qualify Praxis 3.7.1 and Ordo 1.4.1 | complete |  | medium |
| WI-0003 | Move conditor to Ordo 1.4.1 | complete | ordo, toolchain | medium |
| WI-0004 | WI-0004 | complete |  |  |
| WI-0005 | conditor adopt: report not-found when a lifecycle component is not installed in the repository even if its CLI is on the machine (installation markers) | complete |  | medium |
| WI-0006 | Qualify the echelon-current releases: Praxis 3.7.2 and Visual Engineering 1.0.1, with a planned VE 1.0.0 -> 1.0.1 current-upgrade transition | complete |  | medium |
| WI-0007 | Move conditor to Praxis 3.7.2 and Ordo 1.4.2 | complete | praxis, ordo, toolchain | medium |
| WI-0008 | Current upgrade verifies with the tools it installed | complete | lifecycle | high |
| WI-0009 | Current upgrade opts a project in to an optional native lifecycle tool | complete | lifecycle | high |
| WI-0010 | Qualify Ordo 1.5.0 (echelon-current 1.2.0) and make conditor's own Ordo pins consistent at 1.5.0 | complete |  | medium |
| WI-0011 | x | abandoned |  | medium |
| WI-0012 | Scaffold for a new NuGet library package repository: foundations manifest, build-and-test and foundations CI, and the Registry release workflow pattern | complete |  | medium |
| WI-0013 | AdoptionTests 'Registry-authorized adoption succeeds' discovers real praxis/ordo/percepta on PATH (e.g. after conditor workstation apply puts them in ~/.local/bin) and fails; the fixture should isolate PATH | captured |  | medium |
| WI-0014 | fsharp-nuget-library scaffold must ignore bin/, obj/, dist/ and packages: build output would otherwise be committed | complete | scaffold | high |
| WI-0015 | fsharp-limen-web scaffold has the same .gitignore gap (engine bin/obj): add the build-outputs region there too | complete |  | medium |
| WI-0016 | fsharp-nuget-library scaffold: make the test project a real dotnet test project (xUnit) so Dokimos and other TRX consumers get test evidence | complete | scaffold, dokimos | high |
| WI-0017 | Indy preset: materialize every Indy-init doc the requirements reference, pinned at the corrected kickoff-path commit | complete | preset, indy-init | high |
| WI-0018 | Indy preset follows echelon-current: Praxis 3.7.2, Ordo 1.5.0, Limen 0.7.1, Forma 0.4.1 | complete | preset, indy-init | high |
| WI-0019 | fsharp-limen-web scaffold: engine tests, browser suite, build-and-test CI with cached Playwright, foundations, inert Pages deploy, branch protection | complete | scaffold, indy-init | high |
| WI-0020 | conditor repo create: publish an initialized target as a protected GitHub repository | complete | github, indy-init | high |
| WI-0021 | Install Registry nuget-library releases distributed as GitHub release assets (ordo-core.nupkg, Arca) into a consumer's local NuGet feed: digest-proven vendor/nuget, lock, NuGet.config source mapping; init, verify and upgrade --current opt-in and version change | complete | nuget, feed, arca, registry | high |
| WI-0022 | An established scaffold's seed files belong to the project: stop comparing or recreating them once the lock records the scaffold, so a project that grew past its scaffold can still plan, repair and upgrade --current; roll back governance when the current-upgrade commit step fails | complete | scaffold, upgrade, current | high |
| WI-0023 | Release Conditor 0.5.0 so consumers get local-feed NuGet installs (#59) and scaffold ownership (#60) | complete |  | medium |
| WI-0024 | Release Conditor 0.6.0 so consumers get requirements import, supervise and the Indy day-of defaults | complete |  | medium |
| WI-0025 | URL-addressable state by default: fsharp-limen-web scaffolds the route inventory, the routing foundation and a pure route codec placeholder until Limen 0.9.0; SAF-URL-1..10 in the web requirement checklist | complete | scaffold, deep-linking | high |
| WI-0026 | When the indy-init preset pin moves past Indy-init 2eee2d52 (PR #7, URL-addressable state), update requirementsImport expected counts: R 77->82, P 458->464, OQ 47->48 | complete | indy, requirements-import | medium |
| WI-0027 | Release Conditor 0.7.0: URL-addressable state in the web scaffold (#68) | complete | release | high |
| WI-0028 | Scaffold route inventory in Limen 0.9.0's exact echelon.routes/v1 shape, and pin the foundations CI to the Praxis verifier that vendors Limen's schema | complete | scaffold, deep-linking | high |
| WI-0029 | Wire Limen.Routing into the fsharp-limen-web scaffold once Conditor qualifies Limen 0.9.0 and limen-fsharp 0.9.0 (CON-293) | complete | scaffold, deep-linking, limen | medium |
| WI-0030 | Release Conditor 0.7.1: scaffold route inventory in Limen 0.9.0's exact shape (#70) | complete | release | high |
| WI-0031 | Release Conditor 0.8.0: Limen 0.9.0 and Limen.Routing web scaffold (#72), indy-init preset on Indy-init deep-linking requirements (#73) | complete | release | high |
| WI-0032 | Qualify Forma 0.5.0 and move Conditor's echelon-current pins to 1.13.0 | complete | forma, registry, qualification | high |
| WI-0033 | Release Conditor 0.8.1: Forma 0.5.0 qualification and echelon-current 1.13.0 pins (#67) | complete | release | high |
| WI-0034 | Qualify Praxis 3.10.0 and 3.11.0 for upgrade --current and follow echelon-current 1.17.0 | complete |  | high |
| WI-0035 | Release Conditor 0.8.2: Praxis 3.10.0 and 3.11.0 qualified for upgrade --current on echelon-current 1.17.0 | complete |  | high |
| WI-0036 | Run Conditor's push-only CI jobs on pull requests so no gating check is skipped on a PR head | complete |  | high |
| WI-0037 | Make the Registry-authority adoption test independent of the developer's PATH | complete |  | medium |
| WI-0038 | Rolling-upgrade advisory: conditor drift, stepwise upgrade --current --check, and staleness policy | complete |  | medium |
| WI-0039 | Lifecycle-tool upgrades move foundations.json; post-authorize pin consistency invariant; pin repair for disagreeing pins (0.10.1) | complete |  | medium |
| WI-0040 | workstation plan/apply: host-tool versions from a digest-verified resolved set, downgrade refusal, no stale embedded pins (0.10.2) | complete |  | medium |
| WI-0041 | Workstation registration: reasons, not-configured vs misconfigured, ledger-owned Praxis default and backfill (conditor#95) | complete |  | medium |
| WI-0042 | Qualify Praxis 3.12.0 for upgrade --current (echelon-current 1.23.0) and release Conditor 0.10.4 | complete |  | medium |
| WI-0044 | P1: current upgrade double-moves a lifecycle-owned foundations pin and leaves lifecycle-written files after refusal (0.10.4) | complete |  | medium |
| WI-0045 | Qualify Ordo 1.8.2 for upgrade --current (echelon-current 1.24.0) and release Conditor 0.10.6 | active |  | medium |
| WI-0046 | Qualify Forma 0.9.0 and release Conditor 0.10.6 | complete | forma, compatibility, release | high |
| WI-0047 | Qualify Praxis 3.14.0 for upgrade --current on echelon-current 1.25.0 | complete |  | medium |
| WI-0048 | Qualify Praxis 3.16.0 and Ordo 1.17.0 for upgrade --current on echelon-current 1.25.0 and request Conditor 0.10.8 | complete | compatibility, release | high |
| WI-0049 | Qualify Praxis 3.20.0 for upgrade --current on echelon-current 1.26.0 and request Conditor 0.10.9 | complete |  | medium |
| WI-0050 | SD-1: scaffold npm dependencies rendered from each component's declared Registry distribution (Folio 0.4.0 release tarball, not an npm ref) | complete | scaffold, registry, defect | high |
| WI-0051 | Qualify echelon-current 1.27.0 (Dokimos 0.7.0, Percepta semantic CLI 0.1.0): workstation installs both from the set; the semantic CLI is pinned by the Registry authority, not as a conditor.json component; request Conditor 0.10.11 | complete | compatibility, release | high |
| WI-0052 | WI-0051 follow-up: fix the Dokimos-declared kickoff manifest string in runKickoffSet127; raise failing Conditor checks as CI error annotations | complete | compatibility | high |
| WI-0053 | Qualify echelon-current 1.28.0: Praxis 3.21.0, Folio 0.4.1, percepta-semantic 0.2.1 (echelon-registry WI-0064, #98); request 0.10.12 | complete | release, qualification | high |
| WI-0054 | Indy Init preset pins Ordo 1.5.0, Forma 0.5.0 and Folio 0.3.0, off the approved echelon-current 1.28.0 selection (Ordo 1.17.0, Forma 0.9.0, Folio 0.4.1); a fresh bootstrap is therefore not on the kickoff set (Indy-init Rehearsal 4 T10 / PRE-TOOL-03) | complete |  | medium |
| WI-0055 | conditor upgrade --current refuses Folio 0.3.0 -> 0.4.1 for an existing repository: the foundations capability declares a releaseArtifact Conditor cannot prove for 0.4.1, so the whole echelon-current 1.28.0 plan (including Ordo and Forma) is refused (seen on an Indy preset bootstrap, WI-0054) | complete |  | medium |
| WI-0056 | Qualify echelon-current 1.29.0: Praxis 3.22.0, Ordo 1.18.0, Dokimos 0.8.0, percepta-semantic 0.3.0 (echelon-registry WI-0066, proposed cut); move the Indy preset; request 0.10.14 | complete | release, qualification | high |
| WI-0057 | Qualify Forma 0.10.0 for echelon-current 1.30.0 (echelon-registry WI-0067, proposed cut, #101) | complete | release, qualification | high |
| WI-0058 | EII-E: standard test-environment contract and conditor test-env preflight (reproducible browser environments) | complete | eii, test-environment | high |
| WI-0059 | ESO-P6: test-env resolve emitter (single source for consumer configs) and incorrect-endpoint preflight scenarios | complete | eso, test-environment | high |
| WI-0060 | Qualify echelon-current 1.31.0: Praxis 3.23.0, Ordo 1.19.0, Dokimos 0.9.0, Limen 0.9.1 (generated from the registry tools, proposed cut); move the Indy preset; request 0.10.16 | complete | release, qualification | high |
| WI-0061 | Qualify echelon-current 1.32.0: Forma 0.11.0 (typography roles) and Arca 0.6.0 (persistence safety, no Conditor descriptor); request 0.10.17 | complete | release, qualification | high |
| WI-0062 | Unattended-execution readiness: prove a repository can go branch to verified merge receipt without the owner, through Praxis's authorization gate (WI-0104 in praxis) | complete |  | medium |
| WI-0063 | R7-REM-004: conditor ci-policy check (CI starvation guard) and tier-3 candidate-acceptance template | complete | conditor, ci, r7-remediation | high |
| WI-0064 | Qualify echelon-current 1.33.0: Forma 0.12.0 (A11Y-NONTEXT-CONTRAST, status tokens), Praxis 3.24.0 and Arca 0.7.0 (no Conditor descriptor); request 0.10.18 | complete | release, qualification | high |
| WI-0065 | Integrate the completed Causa rehearsal preflight onto current Conditor main and merge it | complete |  | medium |
| WI-0066 | Qualify echelon-current 1.34.0: Ordo 1.20.0 (decision events, integrity-only gate) and Forma 0.13.0; request 0.10.19 | complete | release, qualification | high |
| WI-0067 | Qualify echelon-current 1.35.0 kickoff set: Dokimos 0.10.0 and percepta-semantic 0.4.0 (no Conditor descriptor, no release) | complete | release,qualification | high |
| WI-0068 | Qualify echelon-current 1.36.0 (Praxis 3.25.0, Dokimos 0.11.0) and request Conditor 0.10.20 | complete |  | high |
| WI-0069 | Qualify echelon-current 1.37.0 kickoff set: Dokimos 0.11.0 -> 0.11.1 (no Conditor descriptor, no release) | complete | release,qualification | high |
| WI-0070 | Add forma-workflow (@echelon-foundry/forma-workflow 1.2.0) as a built-in npm application-binding component | complete |  | high |
| WI-0071 | Qualify echelon-current 1.37.1 (Forma 0.13.1) and release Conditor 0.10.22 | complete |  | medium |
| WI-0072 | Qualify echelon-current 1.37.2 (Forma 0.14.0) and release Conditor 0.10.23 | complete |  | medium |
| WI-0073 | Qualify echelon-current 1.38.0 (Forma 1.0.1, Echelon theme 1.0.0) and release Conditor 0.10.24 | complete |  | medium |
| WI-0074 | Qualify the Echelon theme 1.1.0 for echelon-current 1.39.0 and release Conditor 0.10.25 | complete |  | medium |
| WI-0075 | Document that a current upgrade to Echelon theme 1.1.0 does not add its stylesheet links to an established scaffold page (review of conditor#138) | complete |  | medium |
| WI-0076 | Qualify Aegis 2.0.0 for echelon-current 1.40.0 (echelon-registry#115) | complete |  | medium |
| WI-0077 | upgrade --current transition for nuget.org-distributed application bindings (Aegis 1.0.0 -> 2.0.0 is refused today; rewrite PackageReference/PackageVersion with conditor.json) | complete |  | medium |
| WI-0078 | Build cleanly on the .NET 11 SDK: FS3262 on Option.ofObj over Path.GetFileName (runner image ubuntu-26.04) | complete |  | medium |
| WI-0079 | Upgrade Conditor's own Aegis dependency 1.0.0 -> 2.0.0 (echelon-current 1.40.0) | complete |  | medium |
| WI-0080 | Qualify Aegis 2.0.1 and echelon-current 1.41.0, release Conditor 0.10.28 | complete |  | medium |
| WI-0081 | Qualify Aegis 2.0.2 and echelon-current 1.42.0, release Conditor 0.10.29 | complete |  | medium |
| WI-0082 | Upgrade to echelon-current 1.42.0 (praxis 3.7.2 -> 3.25.0, ordo 1.5.0 -> 1.20.0, visual-engineering 1.0.0 -> 1.0.1) | complete |  | medium |
| WI-0083 | Qualify Praxis 3.26.0 and echelon-current 1.43.0 (Arca 0.7.1); request Conditor 0.10.30 | complete |  | medium |
| WI-0084 | Upgrade Conditor's own toolchain to echelon-current 1.43.0 (Praxis 3.25.0 -> 3.26.0) and re-lock for the 0.10.30 praxis descriptor | complete |  | medium |
| WI-0085 | Distribute versioned Claude Code defaults to governed repositories: thin CLAUDE.md where none exists, and .claude/settings.json (model sonnet, secret and generated-output read denies) merged without removing local entries (Praxis issue #316) | complete |  | medium |
| WI-0086 | Web scaffold: pin FSharp.Core 10.1.400 so restore does not fail NU1605 with Aegis 2.0.2 | complete |  | medium |
| WI-0087 | Web scaffold: emit print.html only when Folio is declared, with forma- names | complete |  | medium |
| WI-0088 | Claude defaults v1 absent from the shipped release: release 0.10.31 carrying conditor#148 | complete |  | medium |
| WI-0089 | workstation apply: report registration failure honestly instead of Workstation ready | complete |  | medium |
| WI-0090 | Retry transient release-asset download failures (5xx, 618 jwt:expired) with bounded backoff | complete |  | medium |
| WI-0091 | install.sh: retry transient release-asset download errors (HTTP 618) | complete |  | medium |
| WI-0092 | Request Conditor 0.10.32: install.sh retries transient downloads (WI-0091) | complete |  | medium |
| WI-0093 | CI: retry transient downloads in every job via a committed .curlrc (HTTP 618) | complete |  | medium |
| WI-0094 | Qualify Praxis 3.26.1, Forma 1.3.1, Folio 0.4.3 and Echelon theme 1.1.3 (echelon-registry#130); Conditor 0.10.33 | complete |  | medium |
| WI-0095 | Folio registers only ef-print-document, but Conditor's Forma 1.x print page emits <forma-print-document>, so Folio's print.css element rules do not apply (seen with Folio 0.4.1 and 0.4.3; WI-0087 page) | captured |  | medium |
| WI-0096 | Qualify Praxis 3.27.0 (echelon-registry#135); Conditor 0.10.34 | complete |  | medium |
| WI-0097 | conditor doctor reports COND-DOC-LIFECYCLE error 'NuGet feed actions must be executed by the Conditor installer, not the process runner' for any project declaring limen-fsharp (seen with 0.10.33 at echelon-current 1.43.0/limen-fsharp 0.9.0 and 1.44.0/0.9.1; WI-0096) | complete |  | medium |
| WI-0098 | Praxis 3.27.0 init installs a praxis-validation.yml whose main runs are grouped per commit and never cancelled (praxis WI-0106); conditor ci-policy check reports it as CIP-001 on every fresh repository. Decide: exempt main-only per-commit groups in CIP-001 or ask Praxis to change the starter (WI-0096) | complete |  | medium |
| WI-0100 | Qualify Praxis 3.27.1 and the echelon-current 1.45.0 kickoff set (echelon-registry#139); Conditor 0.10.35 | complete |  | medium |
| WI-0101 | echelon-registry-139-qualification: Actions evaluated the per-ref group literal inside the run script, so the CIP-001 grep could not match on GitHub | complete |  | medium |
| WI-0102 | Qualify the echelon-current 1.46.0 kickoff set (Fides 0.4.0); Conditor 0.10.36 | active |  | medium |
| WI-0103 | Pin workflow actions to commits, in scaffolded repositories too | complete |  | medium |
| WI-0104 | Fix workstation rollback, package feed, scaffold and version upgrade defects | complete |  | medium |
| WI-0105 | Stop repo create before it publishes files Conditor did not write | complete |  | medium |
| WI-0106 | Keep a project's own package sources working beside the Echelon feed | complete |  | medium |
| WI-0107 | Qualify Forma 2.2.1 and the echelon-current 1.47.0 set | ready |  | medium |
