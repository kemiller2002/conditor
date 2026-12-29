namespace Conditor.Core

open System

module Compatibility =
    type SupportedComponent =
        { Id: string
          Versions: Set<string>
          Notes: string }

    type Requirement =
        { Subject: string
          Requires: string
          Reason: string }

    let private notes =
        Map.ofList
            [ "praxis", "Native Praxis 3.6.0 is the Registry Indy Init 0.1.0 freeze baseline; 3.7.1 and 3.7.2 are qualified, 3.10.0 (echelon-current 1.16.0), 3.11.0 (echelon-current 1.17.0), 3.12.0 (echelon-current 1.23.0; the first release whose validator accepts an interrupted-predecessor finalization), 3.14.0 (atomic work claims, verified completion and Ordo contract admission, with release.json compatibility state schemas unchanged from 3.12.0), 3.16.0 (echelon-current 1.25.0; verified completion requires an admitted, execution-ready Ordo contract whose decisions the host authority authorizes, with provides and release.json compatibility unchanged from 3.14.0), 3.20.0 (echelon-current 1.26.0; attested completion through work finish, with provides and release.json compatibility unchanged from 3.16.0), 3.21.0 (echelon-current 1.28.0; the requirements-preservation gate, with provides and release.json compatibility unchanged from 3.20.0), 3.22.0 (echelon-current 1.29.0; compiled verification-plan admission through the input-document inbox, praxis inbox admit-plan, with provides and release.json compatibility unchanged from 3.21.0), 3.23.0 (echelon-current 1.31.0; process evidence in the work event log, praxis work evidence, and integration-contract checks, praxis streams check, with provides and release.json compatibility unchanged from 3.22.0), 3.24.0 (echelon-current 1.33.0; owner-authorized autonomous execution, praxis autonomy, and a starter praxis-validation workflow that runs once per ref with a concurrency group and a timeout, with provides and release.json compatibility unchanged from 3.23.0), 3.25.0 (echelon-current 1.36.0; the requirement catalog compiler, praxis requirements manifest compile and check, with provides, release.json compatibility and the installed scaffold unchanged from 3.24.0) and 3.26.0 (echelon-current 1.43.0 and 1.44.0; tag v3.26.0 at 7427d150, linux-x64 bundle sha256 d417b99188d56d4d47eb672154fc53de7a0e7e53df2180c7fc1de3f5bece7fdb verified against native-checksums.txt; the web and hub pages are presented with Forma 1.0.1 and the Echelon theme 1.1.0, and praxis foundations verify recognises forma- markup as Forma use, with provides and release.json compatibility unchanged from 3.25.0), 3.26.1 (registered in echelon-registry#130, never selected by echelon-current; tag v3.26.1 at ca0a2fa2, linux-x64 bundle sha256 eab0c9ec4643c479cc518677c3e4db5c47703511ffa80cf6cb05a394dd8f4f4d verified against native-checksums.txt; a patch: praxis foundations verify adds a report-only reliability declaration check, RQ-ROS-2026-A038, and recognises plain-HTML Forma class attributes as Forma use, with the lifecycle commands, provides and release.json compatibility unchanged from 3.26.0), 3.27.0 (registered in echelon-registry#135, never selected by echelon-current; tag v3.27.0 at 6bf2188e, linux-x64 bundle sha256 d4d888ec1cbed589e6628381d683f6f5b0fe1c95a1f640b3a59145eb825ae275 verified against native-checksums.txt; the first Praxis release on the shared echelon.release/v2 contract: praxis#324 refuses tests evidence that is a TRX or JUnit report recording a failure, no passing test or (TRX) a run finished before the work item started, and praxis validate errors on a complete or abandoned work item the event log records no work.completed or work.abandoned event for; it adds praxis governance and praxis merge and merges Praxis state natively for parallel branches; the init, verify, doctor and upgrade commands, provides and release.json compatibility are unchanged from 3.26.1, but the installed scaffold is not, so it is not stamp-only: upgrade refreshes the praxis and praxis.ps1 launchers (download retries) and keeps a repository's shared .github/workflows/praxis-validation.yml, while init installs a praxis-validation.yml whose main runs are grouped per commit and never cancelled, which conditor ci-policy check reports as CIP-001; 3.27.1 replaces that starter) and 3.27.1 (echelon-current 1.45.0, echelon-registry#139, which the indy-init preset follows; tag v3.27.1 at 51a5e3e4, linux-x64 bundle sha256 3339295e285c865920cf7153d838ef5a518e1605c68cb7dcfee5a85287712384 verified against native-checksums.txt; a patch, praxis#326: the starter praxis-validation.yml that init installs groups every ref, main included, per ref (${{ github.workflow }}-${{ github.event_name }}-${{ github.ref }}) and never cancels main, so a freshly initialised repository passes conditor ci-policy check CIP-001, which stays as it is (WI-0098; Conditor #155 was closed unmerged); upgrade keeps a repository's own shared praxis-validation.yml, so a repository initialised with 3.27.0 keeps the per-commit main group and its CIP-001 finding until its concurrency.group is changed by hand, as GV-CI-BATCH-001 1.1.0 documents; the lifecycle commands, launchers, provides and release.json compatibility are unchanged from 3.27.0) are qualified as embedded upgrade --current targets from 3.7.2 and from each other; Praxis releases declare no echelon.repository-lifecycle contract, so each exact version is qualified here; 3.1.x remains qualified only for existing compatibility fixtures."
              "ordo", "Native Ordo 1.4.0 is the Registry Indy Init 0.1.0 freeze baseline; the indy-init preset follows echelon-current; 1.4.1 stays qualified as an upgrade source; 1.4.2 (echelon-current 1.1.0) and 1.5.0 (echelon-current 1.2.0) are qualified with the integrity-only gate, which fails closed on installation integrity and records SDE-STRUCT-001 structural review signals instead of refusing on them; 1.6.0, 1.7.0, 1.8.2 (echelon-current 1.24.0, the Ordo Praxis 3.13.0 pins; stamp-only for repositories) 1.17.0 (echelon-current 1.25.0, the contract admission and readiness Praxis 3.16.0 mirrors; stamp-only for repositories, straight from 1.8.2), 1.18.0 (echelon-current 1.29.0; adds sde verification schedule over an admitted verification plan, with no change to the lifecycle commands or the installed .sde payload; stamp-only for repositories), 1.19.0 (echelon-current 1.31.0; sde verification schedule binds evidence freshness per policy and per obligation acceptance contract, with no change to the lifecycle commands or the installed .sde payload; stamp-only for repositories) and 1.20.0 (echelon-current 1.34.0, which the indy-init preset follows; opt-in ordo.decision-event/1 decision events, ecir recognize --events or ORDO_DECISION_EVENTS and the ordo events commands, with no change to the lifecycle commands, the verify report or the installed .sde payload; stamp-only for repositories) are qualified through the same gate."
              "percepta", "Native Percepta repository lifecycle 0.1.0 is the frozen Indy Init repository-lifecycle baseline."
              "visual-engineering", "Qualified Registry-package lifecycle release. 1.0.1 is the Registry echelon-current selection and the default; 1.0.0 stays qualified as its upgrade source. 1.0.0 -> 1.0.1 is a planned upgrade --current transition: VE upgrade rewrites its managed .gitignore region to !.visual-engineering/, then verify --strict must pass."
              "communication-engineering", "Pinned immutable-source lifecycle release."
              "limen", "Qualified project-bound WASM/browser package used by the current web scaffold; Conditor does not run a package-manager lifecycle for it. 0.7.0, 0.7.1, 0.9.0 (the default; it adds the routing / URL-state module) and 0.9.1 (echelon-current 1.31.0; it stamps the package version into the browser-kernel build and ships the limen wasm-check command, with no change to the source, the protocol or the routing module) are distributed as @echelon-foundry/limen; 0.6.1 and 0.6.2 stay qualified under their original @echelon-foundry/typescript-wasm-kernel name, and the Indy Init 0.1.0 freeze pins 0.6.2."
              "forma", "Qualified application binding. 0.10.0 (echelon-current 1.30.0; LCE-001 layout constraint enforcement), 0.11.0 (echelon-current 1.32.0; opt-in typography roles for application, dense and accessible type scales, with the package exports, files, bin and license unchanged from 0.10.0), 0.12.0 (echelon-current 1.33.0; stricter workflow-diagram validation, A11Y-NONTEXT-CONTRAST, and the additive token:status-* workflow colour tokens, with the package exports, files, bin and license unchanged from 0.11.0), 0.13.0 (echelon-current 1.34.0; layout reliability, LRP-001: an unbreakable token now wraps inside Forma containers, and the package ships the F# design-token validator source, tools/TokenValidator, with the package exports, bin and license unchanged from 0.12.0), 0.13.1 (echelon-current 1.37.1; a patch release: below 24em the record header's type label no longer collapses onto the title, forma#179, and marketing components contain long tokens, with the package exports, bin and license unchanged from 0.13.0), 0.14.0 (echelon-current 1.37.2; a minor release, AIS-001, forma#181: application identity, a pre-runtime start-up screen and pending actions, all additive, with the package exports, files, bin and license unchanged from 0.13.1) and 1.0.1 (echelon-current 1.38.0 to 1.44.0; the major release line of forma#182 with the codemod fixes of forma#183: Forma is brand-neutral, BNR-001 and EDS-ADR-002, and its ef- namespace is renamed forma-, FORMA-NS-001: every .ef-* class, --ef-* property, data-ef-* attribute and <ef-*> tag, data-ef-brand becoming data-forma-brand; dist/brands/echelon.css and the Echelon marketing bundles are removed and the Echelon brand is the echelon-theme component; consumers migrate with the shipped F# codemod tools/NamespaceMigrator, and a current upgrade that crosses 1.0.0 discloses that boundary in its plan and digest) and 1.3.1 (echelon-current 1.45.0, which the indy-init preset follows; registered in echelon-registry#130; tag v1.3.1 at 598702c9, package sha256 18ca14fbb08d9fe09c233adbf2e712ecf05ea11a6a06418cd6ea37fb4ea27c04, matching npm's sha512 integrity for @echelon-foundry/design-system 1.3.1; 1.0.2 to 1.3.1 are patch and minor releases under QD-004 that add classes, tokens, patterns, icons and the export ./custom-media.css and remove or rename nothing, with dist/all.css, the forma- namespace, bin and license unchanged, so 1.0.1 -> 1.3.1 crosses no boundary) and 2.2.1 (echelon-current 1.47.0, proposed in echelon-registry#142; tag v2.2.1 at 20c82820, package sha256 79d7a63b2ecb3667a71168a9c31ff885863532200b27009a178f1f0244e6ac51, matching npm's sha512 integrity for @echelon-foundry/design-system 2.2.1; the 2.x major line removes or renames no class, attribute or token but changes the layout of existing markup, so a current upgrade that crosses 2.0.0 discloses that boundary in its plan and digest; it adds the forma-presentation bin; 1.4.0 to 2.2.0 are not qualified) are exact GitHub release-asset pins; 1.0.0 is not qualified (its codemod misses names that 1.0.1 migrates); the default stays 0.5.0."
              "folio", "Qualified application binding. 0.4.1 (echelon-current 1.28.0 to 1.44.0) adds print styles and the Forma icon-print tools to 0.4.0 and declares no runtime dependencies; 0.4.0 stays qualified as its upgrade source. 0.4.3 (echelon-current 1.45.0, which the indy-init preset follows; registered in echelon-registry#130) is the exact GitHub release asset https://github.com/kemiller2002/folio/releases/download/v0.4.3/echelon-foundry-print-components-0.4.3.tgz (sha256 e5a30bce399602bc9b7f3d8f9940bf7297f9b7ddbbca09825f35bc3aad279518, tag v0.4.3 at 645c2685, verified against the release's checksums.txt): the Forma icon adapter recognises Forma 1.x icons (forma-icon__svg from Forma 1.0.0), and importing the component entry point records Folio's exact version in window.__ECHELON_RUNTIME__ (export ./runtime); src/styles/print.css and src/components/register.js are kept and it still declares no runtime dependencies. Its license is PolyForm-Noncommercial-1.0.0 (0.4.1: MIT). 0.4.1 stays qualified as its upgrade source."
              "forma-workflow", "Qualified application binding. 1.2.0 is the npm registry release @echelon-foundry/forma-workflow@1.2.0 (tarball https://registry.npmjs.org/@echelon-foundry/forma-workflow/-/forma-workflow-1.2.0.tgz, integrity sha512-6xopcnEOFN/3n9ItU6V+YLFdWzekDGlKjDxFdyGe4mJz15ZId3G505zNWY2gv+MwAuixZZRUHVQW13mvSAUERw==, license PolyForm-Noncommercial-1.0.0, published from kemiller2002/forma packages/workflow), the Forma workflow layout engine; it declares no runtime dependencies and the peer dependency @echelon-foundry/design-system >=0.4.0, so a manifest that declares it must declare Forma 0.4.1 or later. It does not depend on Limen. 2.0.0 is the npm registry release @echelon-foundry/forma-workflow@2.0.0 (tarball https://registry.npmjs.org/@echelon-foundry/forma-workflow/-/forma-workflow-2.0.0.tgz, integrity sha512-2MFROdc7ox/4/RFCx99M8CM83px+IzNCUBdUzf85gkjbftVeYFlzCYgJz5tPxxtHbB1MrorrUMFzKQX4VvHuZw==, license PolyForm-Noncommercial-1.0.0, published with npm provenance from kemiller2002/forma 97ea2206, Forma 1.0.0), the Forma 1.x workflow engine: its editor classes are forma-workflow-editor* and it declares the peer dependency @echelon-foundry/design-system >=1.0.0. 1.2.0 emits the ef- names Forma 1.0 renamed, so it is refused with Forma 1.0.0 or later."
              "echelon-theme", "Qualified application binding, optional: an application installs it only by declaring it in conditor.json (Echelon applications do; other Forma consumers need not). 1.0.0 is the exact GitHub release asset https://github.com/kemiller2002/echelon-design-system/releases/download/v1.0.0/echelon-foundry-echelon-theme-1.0.0.tgz (sha256 5d981420cfd4f7a835564a204938eb5db1f1d35350477a755df98daa37ec8394, tag v1.0.0 at 296a0305, verified against the release's checksums.txt; license UNLICENSED), the Echelon brand that EDS-ADR-002 moved out of Forma: dist/echelon.css, dist/echelon-marketing.css, the approved Echelon Foundry marks and an integrity manifest, built against Forma 1.0.0. It requires Forma 1.0.0 or later, loads after Forma's CSS and applies only under data-forma-brand=\"echelon\" on <html>. It never enters .echelon/foundations.json. 1.1.0 (echelon-current 1.39.0 to 1.44.0) is the exact GitHub release asset https://github.com/kemiller2002/echelon-design-system/releases/download/v1.1.0/echelon-foundry-echelon-theme-1.1.0.tgz (sha256 e9360d743ad9e9a62abb3cf22d29bc8a26a4f9fd2b4980dd1d050c27937ec6bd, tag v1.1.0 at a03c5ac0, verified against the release's checksums.txt with all 24 package entries), an additive minor release: the Echelon application layer dist/echelon-app.css (@layer echelon.app, scoped to the brand attribute) and self-hosted fonts dist/echelon-fonts.css with latin WOFF2 subsets of Newsreader, Manrope and IBM Plex Mono and their SIL OFL 1.1 texts; dist/echelon.css is unchanged and the Forma pin stays v1.0.0, so the theme 1.x rule (Forma 1.0.0 or later) covers it. Load order: Forma's all.css, echelon.css, echelon-fonts.css, echelon-app.css; 1.0.0 stays qualified as its upgrade source. 1.1.3 (echelon-current 1.45.0, which the indy-init preset follows; registered in echelon-registry#130) is the exact GitHub release asset https://github.com/kemiller2002/echelon-design-system/releases/download/v1.1.3/echelon-foundry-echelon-theme-1.1.3.tgz (sha256 997e4154c1560ea26153116ff99fd20519842714d7daecec2d4a494d5c1a0a00, tag v1.1.3 at ffcaf9a5, verified against the release's checksums.txt with all 24 package entries): 1.1.1 to 1.1.3 are WCAG AA colour corrections that add, rename or remove no token, file or export, so the 1.1.0 load order and the theme 1.x rule (Forma 1.0.0 or later) cover it; the Forma pin stays v1.0.0. 1.1.0 stays qualified as its upgrade source."
              "aegis", "Qualified NuGet application binding. 2.0.2 (echelon-current 1.42.0) is NuGet EchelonFoundry.Aegis.Core 2.0.2 on nuget.org (kemiller2002/aegis 711e0260, aegis#26; package sha256 56342207b7db3384f970c3953a64cfd25db859b0419c5e00382a85841126da4e), a patch: in 2.0.0 and 2.0.1 a detached capture waited synchronously for the fault record, which freezes a single-threaded WebAssembly host on its first fault; 2.0.2 returns without a blocking wait and keeps the FSharp.Core 10.1.400 floor. A repository on 1.0.0, 2.0.0 or 2.0.1 moves to 2.0.2 with conditor upgrade. 2.0.1 (echelon-current 1.41.0) is NuGet EchelonFoundry.Aegis.Core 2.0.1 on nuget.org (kemiller2002/aegis c41d14e4, aegis#25; package sha256 f578f3426d2b9863edadb139ab0430dc51ca4e8c3d2b980fbbe88d5f3613fb56), a patch with no source change that pins the FSharp.Core floor at 10.1.400: the 2.0.0 packages were packed with the .NET 11 SDK and declare FSharp.Core >= 11.0.101, so a project on the .NET 10 SDK fails restore with NU1605 or NU1109. A repository on 1.0.0 or 2.0.0 moves to 2.0.1 with conditor upgrade as a nuget-binding transition. 2.0.0 (echelon-current 1.40.0) is NuGet EchelonFoundry.Aegis.Core 2.0.0 on nuget.org (kemiller2002/aegis f2c1fce3, aegis#24; package sha256 f0b5e1cbc365b3ededa2036102fb821486932e153335d3de4c3ef7eacee2ef02), a major release that adds captureReported, Delivery, Termination, flush and forCommandLine and removes no public signature; its license is PolyForm-Noncommercial-1.0.0 (1.0.0: MIT), embedded as a package license file. 1.0.0 stays qualified as its upgrade source. From Conditor 0.10.27 a repository that declares Aegis 1.0.0 moves to 2.0.0 through conditor upgrade (version-only) or upgrade --current as a nuget-binding transition: conditor.json and every exact pin of the EchelonFoundry.Aegis. package family move together (docs/nuget-binding-upgrade.md)."
              "tutela", "Qualified pinned immutable-source lifecycle release." ]

    let supported =
        Registry.descriptors
        |> List.map (fun descriptor ->
            let id = descriptor.Definition.Id

            { Id = id
              Versions = descriptor.QualifiedVersions
              Notes =
                notes
                |> Map.tryFind id
                |> Option.defaultValue "Qualified by the embedded Conditor component descriptor." })

    /// The versions of a required component that a qualified component
    /// version works with: at least `Minimum`, and below `Below` when the
    /// required component's later line breaks it.
    type private PeerBound =
        { /// The component whose release line places the constraint.
          Component: string
          /// That release line, as a version range: the constraint holds for
          /// every version in it, including one Conditor later accepts under
          /// a verified Registry attestation (CON-341), not only the versions
          /// qualified today.
          Line: string
          Requires: string
          Minimum: string
          Below: string option
          Reason: string }

    /// Peer constraints a component's release line places on another
    /// declared component. Taken from the package's own published
    /// peerDependencies, or from the namespace a release line emits; checked
    /// before any mutation.
    let private peerBounds =
        [ { Component = "forma-workflow"
            Line = ">=1.0.0 <2.0.0"
            Requires = "forma"
            Minimum = "0.4.0"
            Below = Some "1.0.0"
            Reason =
              "@echelon-foundry/forma-workflow 1.x (1.2.0) declares the peer dependency @echelon-foundry/design-system >=0.4.0 and emits the ef- names that Forma 1.0.0 renamed to forma- (FORMA-NS-001); forma-workflow 2.x is the Forma 1.x line." }
          { Component = "forma-workflow"
            Line = ">=2.0.0 <3.0.0"
            Requires = "forma"
            Minimum = "1.0.0"
            Below = None
            Reason = "@echelon-foundry/forma-workflow 2.x (2.0.0) declares the peer dependency @echelon-foundry/design-system >=1.0.0." }
          { Component = "echelon-theme"
            Line = ">=1.0.0 <2.0.0"
            Requires = "forma"
            Minimum = "1.0.0"
            Below = None
            Reason =
              "@echelon-foundry/echelon-theme 1.x (1.0.0) is built against Forma 1.0.0 and applies only under data-forma-brand and --forma-* (EDS-ADR-002)." } ]

    /// The peer constraint the release line of `version` places, if any.
    let private peerBoundFor (id: string) (version: string) =
        SemanticVersion.tryParse version
        |> Option.bind (fun parsed ->
            peerBounds
            |> List.tryFind (fun bound ->
                bound.Component = id
                && VersionRange.tryParse bound.Line |> Option.exists (fun line -> VersionRange.contains line parsed)))

    let private admits (bound: PeerBound) (declared: SemanticVersion) =
        let atLeast floor =
            SemanticVersion.tryParse floor |> Option.exists (fun floor -> declared >= floor)

        let below ceiling =
            SemanticVersion.tryParse ceiling |> Option.exists (fun ceiling -> declared < ceiling)

        atLeast bound.Minimum && (bound.Below |> Option.forall below)

    let private describeBound (bound: PeerBound) =
        match bound.Below with
        | None -> $"at version {bound.Minimum} or later"
        | Some ceiling -> $"at version {bound.Minimum} or later and below {ceiling}"

    let requirements =
        [ { Subject = "component:forma-workflow"
            Requires = "forma"
            Reason = "@echelon-foundry/forma-workflow 1.2.0 declares the peer dependency @echelon-foundry/design-system >=0.4.0 and emits ef- names, so Forma 0.4.1 or later and below 1.0.0 must be declared with it; forma-workflow 2.0.0 declares >=1.0.0, so Forma 1.0.1 or later must be declared with it." }
          { Subject = "component:echelon-theme"
            Requires = "forma"
            Reason = "@echelon-foundry/echelon-theme 1.0.0 themes Forma 1.x (data-forma-brand, --forma-*), so Forma 1.0.1 or later must be declared with it." }
          { Subject = "scaffold:fsharp-limen-web"
            Requires = "limen"
            Reason = "The scaffold's browser boundary is Limen by definition." }
          { Subject = "execution:enabled"
            Requires = "praxis"
            Reason = "Conditor establishes and activates execution through a Praxis mission." } ]

    let private supportedMap =
        supported |> List.map (fun item -> item.Id, item) |> Map.ofList

    let private requestedVersion (request: ComponentRequest) =
        match Registry.tryFind request.Id with
        | Some definition ->
            request.Version |> Option.defaultValue definition.DefaultVersion
        | None ->
            request.Version |> Option.defaultValue String.Empty

    let private componentIds (manifest: ProjectManifest) =
        manifest.Components |> List.map _.Id |> Set.ofList

    /// Validates the manifest, accepting `attested` (system id, version)
    /// selections of the verified Registry authority as qualified by
    /// attestation (CON-340..346) in addition to exact qualification.
    let validateWithAttested (externalIds: Set<string>) (attested: Set<string * string>) (manifest: ProjectManifest) =
        let errors = ResizeArray<string>()
        let ids = componentIds manifest

        for request in manifest.Components do
            match Map.tryFind request.Id supportedMap with
            | None ->
                if request.Required && not (externalIds.Contains request.Id) then
                    errors.Add $"Component '{request.Id}' has no Conditor compatibility declaration or verified Registry authority."
            | Some support ->
                let version = requestedVersion request

                if not (support.Versions.Contains version) && not (attested.Contains(request.Id, version)) then
                    let known = support.Versions |> Seq.sort |> String.concat ", "
                    errors.Add
                        $"Component '{request.Id}' version '{version}' is not qualified by this Conditor compatibility graph. Qualified versions: {known}."

        let declaredVersions =
            manifest.Components |> List.map (fun request -> request.Id, requestedVersion request) |> Map.ofList

        declaredVersions
        |> Map.toList
        |> List.choose (fun (id, version) ->
            peerBoundFor id version
            |> Option.bind (fun bound ->
                let required = bound.Requires

                let satisfied =
                    declaredVersions
                    |> Map.tryFind required
                    |> Option.bind SemanticVersion.tryParse
                    |> Option.exists (admits bound)

                if satisfied then
                    None
                else
                    let found =
                        declaredVersions
                        |> Map.tryFind required
                        |> Option.map (fun value -> $"declares '{required}' {value}")
                        |> Option.defaultValue $"does not declare '{required}'"

                    Some
                        $"Component '{id}' {version} requires component '{required}' {describeBound bound}, but the manifest {found}. {bound.Reason}"))
        |> List.iter errors.Add

        match manifest.Scaffold with
        | Some scaffold when scaffold.Kind = "fsharp-limen-web" && not (ids.Contains "limen") ->
            errors.Add
                "Scaffold 'fsharp-limen-web' requires component 'limen'. Add an explicitly qualified Limen version to components."
        | _ -> ()

        let executionEnabled =
            manifest.Execution |> Option.exists (fun execution -> execution.Enabled)

        if executionEnabled && not (ids.Contains "praxis") then
            errors.Add
                "Enabled execution requires component 'praxis'. Conditor will not create or launch untracked work."

        List.ofSeq errors

    let validateWithExternalIds (externalIds: Set<string>) (manifest: ProjectManifest) =
        validateWithAttested externalIds Set.empty manifest

    let validate (manifest: ProjectManifest) =
        let externallyResolvable =
            if manifest.RegistryAuthority.IsSome then
                manifest.Components
                |> List.choose (fun request ->
                    if Registry.tryFind request.Id |> Option.isNone then Some request.Id else None)
                |> Set.ofList
            else
                Set.empty

        validateWithExternalIds externallyResolvable manifest

    /// `validate`, also accepting the attested selections of the
    /// repository's recorded Registry authority when its bytes still match
    /// the recorded digest (CON-340..346, under the keys this build pins).
    let validateIn (target: string) (manifest: ProjectManifest) =
        let attested =
            manifest.RegistryAuthority
            |> Option.bind (fun authority ->
                let path = IO.Path.Combine(IO.Path.GetFullPath target, authority.Path)

                if IO.File.Exists path then
                    let bytes = IO.File.ReadAllBytes path

                    let digest =
                        Security.Cryptography.SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

                    if digest = authority.Sha256 then
                        Some(ReleaseAttestation.attestedSelections ReleaseAttestation.embedded.Value bytes)
                    else
                        None
                else
                    None)
            |> Option.defaultValue Set.empty

        let externallyResolvable =
            if manifest.RegistryAuthority.IsSome then
                manifest.Components
                |> List.choose (fun request ->
                    if Registry.tryFind request.Id |> Option.isNone then Some request.Id else None)
                |> Set.ofList
            else
                Set.empty

        validateWithAttested externallyResolvable attested manifest

    let describe () =
        supported
        |> List.sortBy _.Id
        |> List.map (fun item ->
            let versions = item.Versions |> Seq.sort |> String.concat ", "
            $"{item.Id}: {versions} — {item.Notes}")
