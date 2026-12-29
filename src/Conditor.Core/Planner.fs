namespace Conditor.Core

open System
open System.IO
open Conditor.Core.Workstation

module Planner =
    let private npxExecutable () =
        if OperatingSystem.IsWindows() then "npx.cmd" else "npx"

    let private sourceReference version (definition: ComponentDefinition) =
        match definition.Distribution with
        | HostTool -> Ok $"host:{definition.Id}@{version}"
        | _ ->
            match definition.LifecycleSource with
            | Some RegistryPackage -> Ok $"{ComponentDefinition.packageFor version definition}@{version}"
            | Some(GitHubSource source) when version = definition.DefaultVersion ->
                Ok(SourceCache.sourceReference source)
            | Some(GitHubSource _) ->
                Error
                    $"Component '{definition.Id}' version '{version}' has no immutable distribution mapping. Available mapped version: '{definition.DefaultVersion}'."
            | None -> Error $"Lifecycle component '{definition.Id}' has no distribution source."

    let private bindingReference version (definition: ComponentDefinition) =
        match definition.ApplicationBinding with
        | Some NpmDependency -> Some $"npm:{ComponentDefinition.packageFor version definition}@{version}"
        | Some NugetReference -> Some $"nuget:{ComponentDefinition.packageFor version definition}@{version}"
        | None -> None

    let private replaceTarget target arguments =
        arguments
        |> List.map (fun argument -> if argument = "{target}" then target else argument)

    let private lifecycleExecution target version (definition: ComponentDefinition) arguments =
        let command =
            definition.Command
            |> Option.defaultWith (fun () -> invalidOp "Lifecycle component has no command.")

        let resolvedArguments = replaceTarget target arguments

        match definition.Distribution with
        | HostTool ->
            ExternalProcess(command, resolvedArguments)
        | _ ->
            match definition.LifecycleSource with
            | Some RegistryPackage ->
                ExternalProcess(
                    npxExecutable (),
                    [ "--yes"
                      $"--package={ComponentDefinition.packageFor version definition}@{version}"
                      command ]
                    @ resolvedArguments
                )
            | Some(GitHubSource source) ->
                GitHubSourceProcess(source, resolvedArguments)
            | None ->
                invalidOp $"Lifecycle component '{definition.Id}' has no distribution source."

    /// The process that runs `arguments` for exactly `version` of a lifecycle
    /// component, as a plan action would run it.
    let lifecycleProcess target version (definition: ComponentDefinition) arguments =
        lifecycleExecution target version definition arguments

    let private actionKind operation phase =
        match operation, phase with
        | Init, ("install" | "init") -> InstallLifecycle
        | Init, "verify"
        | Verify, "verify" -> VerifyLifecycle
        | Doctor, "doctor" -> DiagnoseLifecycle
        | Upgrade, "upgrade" -> UpgradeLifecycle
        | Upgrade, "verify" -> VerifyLifecycle
        | _ -> invalidArg (nameof phase) $"Unsupported plan phase '{phase}'."

    let private validateRelativeTarget target relativePath =
        if String.IsNullOrWhiteSpace relativePath || Path.IsPathRooted relativePath then
            Error $"Requirement targetPath '{relativePath}' must be a repository-relative file path."
        else
            let root = Path.GetFullPath target
            let full = Path.GetFullPath(Path.Combine(root, relativePath))
            let rootPrefix =
                root.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar

            let comparison =
                if OperatingSystem.IsWindows() then
                    StringComparison.OrdinalIgnoreCase
                else
                    StringComparison.Ordinal

            if full.StartsWith(rootPrefix, comparison) then
                Ok()
            else
                Error $"Requirement targetPath '{relativePath}' escapes the target repository."

    let private resolveRepositoryRelativePath target label relativePath =
        if String.IsNullOrWhiteSpace relativePath || Path.IsPathRooted relativePath then
            Error $"{label} '{relativePath}' must be a repository-relative file path."
        else
            let root = Path.GetFullPath target
            let full = Path.GetFullPath(Path.Combine(root, relativePath))
            let rootPrefix =
                root.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar

            let comparison =
                if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal

            if full.StartsWith(rootPrefix, comparison) then Ok full
            else Error $"{label} '{relativePath}' escapes the target repository."

    /// The declared Registry authority, read once so the installable profile
    /// and the full selection set are derived from the same verified bytes.
    type private LoadedAuthority =
        { Profile: WorkstationProfile
          Selections: RegistryAuthorityBinding.RegistryAuthoritySet
          /// Selected `nuget-library` releases distributed as GitHub release
          /// assets, installed through the local NuGet feed.
          NugetFeeds: Map<string, NugetFeedRelease>
          /// Selected `web-package` releases, whose declared distributions
          /// pin the scaffold's npm dependencies (CON-367).
          WebPackages: Map<string, Result<WebPackageRelease, string list>>
          /// The authority bytes, digest-verified, for attestation checks.
          Bytes: byte array }

    let private loadRegistryAuthority target (manifest: ProjectManifest) : Result<LoadedAuthority option, string> =
        match manifest.RegistryAuthority with
        | None -> Ok None
        | Some authority when authority.Kind <> "resolved-release-set" ->
            Error $"Unsupported Registry authority kind '{authority.Kind}'."
        | Some authority ->
            match resolveRepositoryRelativePath target "Registry authority path" authority.Path with
            | Error error -> Error error
            | Ok path when not (File.Exists path) -> Error $"resolved release set not found: {path}"
            | Ok path ->
                let bytes = File.ReadAllBytes path

                ResolvedReleaseSets.parseVerified (Platform.runtimeIdentifier ()) authority.Sha256 bytes
                |> Result.bind (fun profile ->
                    RegistryAuthorityBinding.parseSelections authority.Path authority.Sha256 bytes
                    |> Result.bind (fun selections ->
                        // The bytes just proven against the authority digest.
                        NugetFeed.loadAll path
                        |> Result.mapError (String.concat "; ")
                        |> Result.map (fun feeds ->
                            Some
                                { Profile = profile
                                  Selections = selections
                                  NugetFeeds = feeds
                                  WebPackages = WebPackageRelease.selectionsIn bytes
                                  Bytes = bytes })))

    let private npmDistributions (authority: LoadedAuthority option) =
        authority
        |> Option.map (fun loaded -> Scaffolding.RegistryDistributions loaded.WebPackages)
        |> Option.defaultValue Scaffolding.EmbeddedCatalog

    /// The scaffold files `manifest` calls for in `target`, with npm pins
    /// from its declared Registry authority when it has one (CON-367).
    let scaffoldPlan target (manifest: ProjectManifest) =
        loadRegistryAuthority target manifest
        |> Result.mapError (fun error -> [ $"Registry authority: {error}" ])
        |> Result.bind (fun authority -> Scaffolding.plan target (npmDistributions authority) manifest)

    let private registryLifecycleComponents (profile: WorkstationProfile option) =
        profile
        |> Option.map (fun resolvedProfile ->
            resolvedProfile.Components
            |> List.filter (fun release -> release.Role = Some "repository-lifecycle")
            |> List.map (fun release -> release.Id, release)
            |> Map.ofList)
        |> Option.defaultValue Map.empty

    let private validateRequirement target (requirement: RequirementSource) =
        let errors = ResizeArray<string>()

        SourceCache.validate requirement.Source
        |> List.iter (fun error -> errors.Add $"Requirement '{requirement.Id}': {error}")

        match requirement.Source.Entrypoint with
        | FileArtifact _ -> ()
        | NodeScript _ ->
            errors.Add $"Requirement '{requirement.Id}' must reference a file artifact."

        match validateRelativeTarget target requirement.TargetPath with
        | Ok() -> ()
        | Error error -> errors.Add error

        List.ofSeq errors

    let private ignoredBindingDirectories = set [ "node_modules"; ".git"; "bin"; "obj"; ".conditor" ]

    /// Whether any MSBuild project or props file under `root` already pins
    /// `package` (PackageReference or PackageVersion): the NuGet counterpart
    /// of an existing package.json binding.
    let private declaresNugetPackage (root: string) (package: string) =
        Directory.Exists root
        && NugetFeed.projectFiles root
           |> List.exists (fun path ->
               NugetFeed.pins (File.ReadAllText path)
               |> List.exists (fun (id, _) -> String.Equals(id, package, StringComparison.OrdinalIgnoreCase)))

    /// True when some package.json below `root` declares `package` in a
    /// dependency section: an explicit, observed binding target (CON-333).
    let private declaresNpmPackage (root: string) (package: string) =
        let declares (path: string) =
            try
                use document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes path)

                [ "dependencies"; "devDependencies"; "optionalDependencies"; "peerDependencies" ]
                |> List.exists (fun section ->
                    let mutable values = Unchecked.defaultof<System.Text.Json.JsonElement>
                    let mutable entry = Unchecked.defaultof<System.Text.Json.JsonElement>

                    document.RootElement.ValueKind = System.Text.Json.JsonValueKind.Object
                    && document.RootElement.TryGetProperty(section, &values)
                    && values.ValueKind = System.Text.Json.JsonValueKind.Object
                    && values.TryGetProperty(package, &entry))
            with _ ->
                false

        let rec walk (directory: string) =
            let here = Path.Combine(directory, "package.json")

            (File.Exists here && declares here)
            || (Directory.EnumerateDirectories directory
                |> Seq.filter (fun child -> not (ignoredBindingDirectories.Contains(PathText.fileNameOr child child)))
                |> Seq.filter (fun child -> not (File.GetAttributes(child).HasFlag FileAttributes.ReparsePoint))
                |> Seq.exists walk)

        Directory.Exists root && walk root

    /// Plans under an explicit Registry release-attestation trust set
    /// (CON-346); `create` uses the keys pinned in this build.
    let createTrusting (trust: TrustedKey list) target operation (declaredManifest: ProjectManifest) : Result<InstallationPlan, string list> =
        let errors = ResizeArray<string>()
        let resolved = ResizeArray<ResolvedComponent>()
        let actions = ResizeArray<PlanAction>()
        let mutable sequence = 1

        let loadedAuthority =
            match loadRegistryAuthority target declaredManifest with
            | Ok authority -> authority
            | Error error ->
                errors.Add $"Registry authority: {error}"
                None

        let authorityProfile = loadedAuthority |> Option.map _.Profile

        // CON-F1: when an authority is declared it binds every requested
        // component (embedded or Registry-only) before any catalog lookup, so
        // the rest of planning only ever sees authority-selected versions.
        let binding =
            RegistryAuthorityBinding.bindAll
                (loadedAuthority |> Option.map _.Selections)
                declaredManifest.Components

        binding.Violations |> List.iter (RegistryAuthorityBinding.describe >> errors.Add)

        let manifest =
            { declaredManifest with
                Components = binding.Requests }

        let registryLifecycle = registryLifecycleComponents authorityProfile

        let nugetFeeds =
            loadedAuthority |> Option.map _.NugetFeeds |> Option.defaultValue Map.empty

        let externalIds =
            Seq.append (registryLifecycle |> Map.keys) (nugetFeeds |> Map.keys) |> Set.ofSeq
        let attested =
            loadedAuthority
            |> Option.map (fun authority -> ReleaseAttestation.attestedSelections trust authority.Bytes)
            |> Option.defaultValue Set.empty

        Compatibility.validateWithAttested externalIds attested manifest |> List.iter errors.Add

        for requirement in manifest.Requirements do
            validateRequirement target requirement |> List.iter errors.Add

        let plannedMission =
            manifest.Execution
            |> Option.bind (fun execution ->
                execution.ContractPath
                |> Option.filter (String.IsNullOrWhiteSpace >> not)
                |> Option.map (fun contractPath ->
                    let description =
                        execution.Mission
                        |> Option.filter (String.IsNullOrWhiteSpace >> not)
                        |> Option.defaultValue "Execute the canonical Conditor contract and prove completion through repository evidence."

                    ({ Id = "COND-MISSION-001"
                       Title = $"Build {manifest.Name} from the Conditor execution contract"
                       Description = description
                       ContractPath = contractPath }: PraxisMission)))

        match manifest.Execution |> Option.bind (fun execution -> execution.ContractPath) with
        | Some contractPath ->
            match validateRelativeTarget target contractPath with
            | Error error -> errors.Add $"Execution contractPath: {error}"
            | Ok() ->
                let materializedByManifest =
                    manifest.Requirements
                    |> List.exists (fun requirement -> requirement.TargetPath = contractPath)

                let alreadyExists =
                    Path.Combine(Path.GetFullPath target, contractPath)
                    |> Path.GetFullPath
                    |> File.Exists

                if not materializedByManifest && not alreadyExists then
                    errors.Add
                        $"Execution contractPath '{contractPath}' must already exist or match a requirements[].targetPath so agents are never handed a missing canonical contract."
        | None -> ()

        let addLifecycleAction
            (request: ComponentRequest)
            (version: string)
            (definition: ComponentDefinition)
            (phase: string)
            (arguments: string list)
            =
            actions.Add
                { Sequence = sequence
                  ComponentId = request.Id
                  ComponentVersion = version
                  Kind = actionKind operation phase
                  Execution = lifecycleExecution target version definition arguments }

            sequence <- sequence + 1

        /// The verify phase: through the integrity gate for a version that
        /// declares one, otherwise the component's plain verify arguments.
        let addVerifyAction (request: ComponentRequest) (version: string) (definition: ComponentDefinition) =
            match VerificationGate.gateFor version definition with
            | None -> addLifecycleAction request version definition "verify" definition.VerifyArguments
            | Some gate ->
                actions.Add
                    { Sequence = sequence
                      ComponentId = request.Id
                      ComponentVersion = version
                      Kind = IntegrityVerifyLifecycle
                      Execution = lifecycleExecution target version definition gate.Arguments }

                sequence <- sequence + 1

        let addRegistryLifecycleActions
            (request: ComponentRequest)
            (release: ProfileComponent)
            =
            let phases =
                match operation with
                | Init -> [ "init", InstallLifecycle; "verify", VerifyLifecycle ]
                | Verify -> [ "verify", VerifyLifecycle ]
                | Doctor -> [ "doctor", DiagnoseLifecycle ]
                | Upgrade -> [ "upgrade", UpgradeLifecycle; "verify", VerifyLifecycle ]

            for phase, kind in phases do
                actions.Add
                    { Sequence = sequence
                      ComponentId = request.Id
                      ComponentVersion = release.Version
                      Kind = kind
                      Execution =
                        ExternalProcess(
                            release.Executable,
                            [ phase; "--root"; Path.GetFullPath target ]
                        ) }

                sequence <- sequence + 1

        let mutable limenReadiness: (string * ComponentDefinition) option = None
        let mutable praxisReconciliation: (ComponentRequest * string * ComponentDefinition) option = None

        for request in manifest.Components do
            match Registry.tryFind request.Id with
            | None ->
                match registryLifecycle |> Map.tryFind request.Id, authorityProfile with
                | Some release, Some profile ->
                    match release.Lifecycle with
                    | None ->
                        if request.Required then
                            errors.Add
                                $"Registry component '{request.Id}' has repository-lifecycle role but declares no supported {RepositoryLifecycleContract.Capability} contract."
                    | Some lifecycle ->
                        // Version agreement with the authority was enforced by
                        // RegistryAuthorityBinding before this lookup.
                        resolved.Add
                            { Id = release.Id
                              Version = release.Version
                              Distribution = HostTool
                              Package = release.Executable
                              SourceReference =
                                Some(
                                    RepositoryLifecycleContract.sourceReference
                                        profile.SourceIdentity
                                        release
                                        lifecycle
                                ) }

                        addRegistryLifecycleActions request release
                | _ ->
                    match nugetFeeds |> Map.tryFind request.Id with
                    | Some release ->
                        // Version agreement with the authority was enforced by
                        // RegistryAuthorityBinding before this lookup.
                        resolved.Add
                            { Id = release.Id
                              Version = release.Version
                              Distribution = NugetPackage
                              Package = release.Packages |> List.map _.PackageId |> String.concat ","
                              SourceReference = Some $"nuget-feed:{release.Repository}@{release.Tag}#sha256:{release.ReleaseManifestSha256}" }

                        let feedAction kind execution =
                            actions.Add
                                { Sequence = sequence
                                  ComponentId = release.Id
                                  ComponentVersion = release.Version
                                  Kind = kind
                                  Execution = execution }

                            sequence <- sequence + 1

                        match operation with
                        | Init
                        | Upgrade ->
                            // Two releases can meet the same problem in one file.
                            NugetFeed.planProblems target release
                            |> List.filter (errors.Contains >> not)
                            |> List.iter errors.Add

                            // The first feed maps the other sources for all.
                            let isFirst = actions |> Seq.forall (fun action -> action.Kind <> NugetFeedInstall)
                            let sources = if isFirst then NugetFeed.plannedSources target else []
                            feedAction NugetFeedInstall (EnsureNugetFeed(release, None, { Sources = sources; Replaced = NugetFeed.changedPackages target release }))
                            feedAction NugetFeedVerify (VerifyNugetFeed release)
                        | Verify
                        | Doctor -> feedAction NugetFeedVerify (VerifyNugetFeed release)
                    | None ->
                        if request.Required then
                            errors.Add $"Unknown required component '{request.Id}'."
            | Some definition ->
                let version = request.Version |> Option.defaultValue definition.DefaultVersion

                match definition.Distribution with
                | HostTool ->
                    match sourceReference version definition with
                    | Error error ->
                        if request.Required then
                            errors.Add error
                    | Ok resolvedSource ->
                        resolved.Add
                            { Id = definition.Id
                              Version = version
                              Distribution = definition.Distribution
                              Package = ComponentDefinition.packageFor version definition
                              SourceReference = Some resolvedSource }

                        match operation with
                        | Init ->
                            addLifecycleAction request version definition "install" definition.InitArguments
                            addVerifyAction request version definition
                        | Verify ->
                            addVerifyAction request version definition
                        | Doctor ->
                            addLifecycleAction request version definition "doctor" definition.DoctorArguments
                        | Upgrade ->
                            addLifecycleAction request version definition "upgrade" definition.UpgradeArguments
                            addVerifyAction request version definition

                        if definition.Id = "praxis" && manifest.Scaffold.IsSome then
                            praxisReconciliation <- Some(request, version, definition)
                | LifecycleNpm ->
                    match sourceReference version definition with
                    | Error error ->
                        if request.Required then
                            errors.Add error
                    | Ok resolvedSource ->
                        resolved.Add
                            { Id = definition.Id
                              Version = version
                              Distribution = definition.Distribution
                              Package = ComponentDefinition.packageFor version definition
                              SourceReference =
                                match bindingReference version definition with
                                | Some binding -> Some $"{resolvedSource};{binding}"
                                | None -> Some resolvedSource }

                        match operation with
                        | Init ->
                            addLifecycleAction request version definition "install" definition.InitArguments
                            addVerifyAction request version definition
                        | Verify ->
                            addVerifyAction request version definition
                        | Doctor ->
                            addLifecycleAction request version definition "doctor" definition.DoctorArguments
                        | Upgrade ->
                            addLifecycleAction request version definition "upgrade" definition.UpgradeArguments
                            addVerifyAction request version definition

                        if definition.Id = "limen" && manifest.Scaffold.IsSome then
                            limenReadiness <- Some(version, definition)

                        if definition.Id = "praxis" && manifest.Scaffold.IsSome then
                            praxisReconciliation <- Some(request, version, definition)
                | NpmPackage
                | NugetPackage ->
                    resolved.Add
                        { Id = definition.Id
                          Version = version
                          Distribution = definition.Distribution
                          Package = ComponentDefinition.packageFor version definition
                          SourceReference = bindingReference version definition }

                    let package = ComponentDefinition.packageFor version definition

                    let observedBinding =
                        match definition.Distribution with
                        | NpmPackage -> declaresNpmPackage (Path.GetFullPath target) package
                        | NugetPackage -> declaresNugetPackage (Path.GetFullPath target) package
                        | _ -> false

                    if request.Required && manifest.Scaffold.IsNone && not observedBinding then
                        errors.Add
                            $"Component '{request.Id}' is an application dependency. A scaffold or an existing package.json binding is required so Conditor knows exactly where to bind it."

        if errors.Count = 0 && operation = Init then
            match Scaffolding.plan target (npmDistributions loadedAuthority) manifest with
            | Error scaffoldErrors ->
                scaffoldErrors |> List.iter errors.Add
            | Ok scaffoldFiles ->
                let scaffoldId =
                    manifest.Scaffold
                    |> Option.map (fun scaffold -> $"scaffold:{scaffold.Kind}")
                    |> Option.defaultValue "scaffold"

                for relativePath, fileContent in scaffoldFiles do
                    let execution =
                        match relativePath with
                        | "AGENTS.md" ->
                            EnsureManagedRegion(relativePath, "agent-entry", fileContent)
                        | "context/CURRENT-STATE.md" ->
                            EnsureManagedRegion(relativePath, "ordo-baseline", fileContent)
                        | ".gitignore" ->
                            EnsureManagedRegion(relativePath, "build-outputs", fileContent)
                        | ClaudeDefaults.SettingsPath ->
                            EnsureManagedRegion(relativePath, $"claude-defaults-v{ClaudeDefaults.Version}", fileContent)
                        | _ ->
                            EnsureFile(relativePath, fileContent)

                    actions.Add
                        { Sequence = sequence
                          ComponentId = scaffoldId
                          ComponentVersion = "1"
                          Kind = ScaffoldFile
                          Execution = execution }

                    sequence <- sequence + 1

        if errors.Count = 0 && operation = Init then
            for requirement in manifest.Requirements do
                actions.Add
                    { Sequence = sequence
                      ComponentId = $"requirements:{requirement.Id}"
                      ComponentVersion = requirement.Source.Commit
                      Kind = RequirementFile
                      Execution = MaterializeSourceFile(requirement.Source, requirement.TargetPath) }

                sequence <- sequence + 1

        if errors.Count = 0 && operation = Init then
            match praxisReconciliation with
            | Some(request, version, definition) ->
                addLifecycleAction request version definition "install" definition.InitArguments
                addVerifyAction request version definition
            | None -> ()

        if errors.Count = 0 then
            match limenReadiness, operation with
            | Some(version, definition), (Init | Verify) ->
                actions.Add
                    { Sequence = sequence
                      ComponentId = "limen"
                      ComponentVersion = version
                      Kind = ReadinessVerify
                      Execution = lifecycleExecution target version definition [ "verify"; "--strict" ] }

                sequence <- sequence + 1
            | _ -> ()

        if errors.Count = 0 && operation = Init then
            match plannedMission with
            | None -> ()
            | Some mission ->
                match resolved |> Seq.tryFind (fun resolvedComponent -> resolvedComponent.Id = "praxis") with
                | None ->
                    let executionEnabled =
                        manifest.Execution |> Option.exists (fun execution -> execution.Enabled)

                    if executionEnabled then
                        errors.Add "Enabled execution requires the Praxis component so Conditor can establish attributable initial work."
                | Some praxis ->
                    actions.Add
                        { Sequence = sequence
                          ComponentId = "praxis:mission"
                          ComponentVersion = praxis.Version
                          Kind = MissionWorkItem
                          Execution = EnsurePraxisMission mission }

                    sequence <- sequence + 1

        if errors.Count > 0 then
            Error(List.ofSeq errors)
        else
            Ok
                { ProjectName = manifest.Name
                  Operation = operation
                  Components = List.ofSeq resolved
                  Actions = List.ofSeq actions }

    let create target operation (declaredManifest: ProjectManifest) : Result<InstallationPlan, string list> =
        createTrusting ReleaseAttestation.embedded.Value target operation declaredManifest
