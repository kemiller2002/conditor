namespace Conditor.Core

open System
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Text.Json.Nodes
open Conditor.Core.Workstation

type CurrentUpgradeTransition =
    { Id: string
      FromVersion: string
      ToVersion: string
      Role: string
      Mode: string }

/// A qualified version change of a package-distributed repository lifecycle
/// tool (for example the Visual Engineering npm CLI). The Registry selects the
/// release; Conditor runs it only through its embedded descriptor, at exactly
/// the selected version and under exactly the package that descriptor names.
type PackageLifecycleTransition =
    { Transition: CurrentUpgradeTransition
      Definition: ComponentDefinition
      Package: string
      ArtifactSha256: string
      UpgradeArguments: string list
      VerifyArguments: string list }

type CurrentUpgradePlan =
    { Target: string
      ManifestPath: string
      CurrentManifestSha256: string
      TargetSetPath: string
      TargetSetSha256: string
      TargetProfile: WorkstationProfile
      TargetManifestText: string
      Transitions: CurrentUpgradeTransition list
      /// Components conditor.json newly declares that the target set selects:
      /// installed by the workstation plan and initialised by GenericInitPlan.
      OptIns: ComponentRequest list
      WorkstationPlan: WorkstationPlan option
      GenericInitPlan: LifecyclePlan option
      GenericUpgradePlan: LifecyclePlan option
      GenericVerifyPlan: LifecyclePlan option
      EmbeddedTransitions: (CurrentUpgradeTransition * ComponentDefinition * ProfileComponent) list
      PackageLifecycleTransitions: PackageLifecycleTransition list
      WebPackageTransitions: WebPackageTransition list
      /// NuGet release-asset feeds to establish: an opt-in (no previous
      /// version), a version change (previous version's pins move), or a
      /// repair of the package source mapping (the same version).
      NugetFeedChanges: (NugetFeedRelease * string option) list
      /// The other package sources those changes map, each with its patterns.
      PackageSources: (string * string list) list
      /// Vendored package files they replace: their bytes changed.
      ReplacedPackages: string list
      /// nuget.org-distributed application bindings (Aegis) whose
      /// declaration and exact package pins move together.
      NugetBindingTransitions: NugetBindingTransition list
      /// `.echelon/foundations.json` capability moves of non-web transitions
      /// (CON-350); web-package transitions carry their own.
      FoundationsEdits: FoundationsEdit list
      /// Stale foundations capabilities of components that do not move,
      /// aligned to the declared version with no version change (CON-352).
      PinRepairs: FoundationsEdit list
      Refusals: string list
      Digest: string }

type CurrentUpgradeResult =
    { ChangedComponents: string list
      /// Components newly declared and established, as "id@version".
      OptedIn: string list
      LockPath: string
      AuthorityPath: string
      NoRemainingVersionChanges: bool }

module CurrentUpgrade =
    [<Literal>]
    let private AuthorityPath = ".conditor/authority/resolved-release-set.json"

    type private TargetEntry =
        { Id: string
          Version: string
          Role: string
          DistributionClass: string
          HasLifecycle: bool
          Package: string option
          PackageArtifactSha256: string option }

    let private normalizeSha256 (value: string) =
        if value.StartsWith("sha256:", StringComparison.Ordinal) then
            value.Substring("sha256:".Length)
        else
            value

    let private sha256Bytes (bytes: byte array) =
        bytes
        |> SHA256.HashData
        |> Convert.ToHexString
        |> fun value -> value.ToLowerInvariant()

    let private sha256Text (value: string) =
        value |> Encoding.UTF8.GetBytes |> sha256Bytes

    let private sha256File (path: string) = File.ReadAllBytes path |> sha256Bytes

    let private tryProperty (name: string) (element: JsonElement) =
        let mutable value = Unchecked.defaultof<JsonElement>
        if element.ValueKind = JsonValueKind.Object && element.TryGetProperty(name, &value) then Some value else None

    let private str name element =
        tryProperty name element
        |> Option.bind (fun value ->
            if value.ValueKind = JsonValueKind.String then value.GetString() |> Option.ofObj else None)

    let private targetEntries (path: string) : Result<TargetEntry list, string> =
        try
            use document = JsonDocument.Parse(File.ReadAllBytes path)

            let components =
                match tryProperty "components" document.RootElement with
                | Some value when value.ValueKind = JsonValueKind.Array -> value.EnumerateArray() |> Seq.toList
                | _ -> []

            Ok(
                components
                |> List.choose (fun item ->
                    match str "systemId" item, str "version" item, str "role" item, str "distributionClass" item with
                    | Some id, Some version, Some role, Some distributionClass ->
                        let packageArtifacts =
                            match tryProperty "artifacts" item with
                            | Some artifacts when artifacts.ValueKind = JsonValueKind.Array ->
                                artifacts.EnumerateArray()
                                |> Seq.filter (fun artifact -> str "purpose" artifact = Some "package")
                                |> Seq.choose (str "sha256")
                                |> Seq.toList
                            | _ -> []

                        Some
                            { Id = id
                              Version = version
                              Role = role
                              DistributionClass = distributionClass
                              HasLifecycle = (tryProperty "repositoryLifecycle" item).IsSome
                              Package = tryProperty "distribution" item |> Option.bind (str "package")
                              PackageArtifactSha256 =
                                match packageArtifacts with
                                | [ digest ] -> Some(normalizeSha256 digest)
                                | _ -> None }
                    | _ -> None)
            )
        with
        | :? JsonException as ex -> Error $"target resolved set is not valid JSON: {ex.Message}"
        | ex -> Error $"unable to read target resolved set: {ex.Message}"

    let private semverCore (value: string) =
        let core = value.Split([| '-'; '+' |], 2)[0]
        let parts = core.Split('.')

        if parts.Length = 3 then
            match Int32.TryParse parts[0], Int32.TryParse parts[1], Int32.TryParse parts[2] with
            | (true, major), (true, minor), (true, patch) -> Some(major, minor, patch)
            | _ -> None
        else
            None

    let private isDowngrade fromVersion toVersion =
        match semverCore fromVersion, semverCore toVersion with
        | Some fromValue, Some toValue -> toValue < fromValue
        | _ -> false

    let private renderTargetManifest (manifestPath: string) (targetDigest: string) (transitions: CurrentUpgradeTransition list) =
        try
            match JsonNode.Parse(File.ReadAllText manifestPath) with
            | :? JsonObject as root ->
                let transitionMap = transitions |> List.map (fun t -> t.Id, t.ToVersion) |> Map.ofList

                match root["components"] with
                | :? JsonArray as components ->
                    for item in components do
                        match item with
                        | :? JsonObject as entry ->
                            match entry["id"] with
                            | :? JsonValue as idValue ->
                                match idValue.TryGetValue<string>() with
                                | true, id ->
                                    match id |> Option.ofObj with
                                    | Some nonNullId ->
                                        match transitionMap |> Map.tryFind (nonNullId.ToLowerInvariant()) with
                                        | Some version -> entry["version"] <- JsonValue.Create<string>(version)
                                        | None -> ()
                                    | None -> ()
                                | _ -> ()
                            | _ -> ()
                        | _ -> ()
                | _ -> ()

                let authority = JsonObject()
                authority["kind"] <- JsonValue.Create "resolved-release-set"
                authority["path"] <- JsonValue.Create AuthorityPath
                authority["sha256"] <- JsonValue.Create<string>(targetDigest)
                root["registryAuthority"] <- authority
                Ok(root.ToJsonString(JsonSerializerOptions(WriteIndented = true)) + Environment.NewLine)
            | _ -> Error "conditor.json must be a JSON object"
        with :? JsonException as ex ->
            Error $"conditor.json is not valid JSON: {ex.Message}"

    let private installedExecutable (ctx: WorkstationContext) (release: ProfileComponent) =
        Path.Combine(WorkstationPaths.installRoot ctx, release.Id, release.Version, release.Executable)

    let private qualifiedEmbeddedTarget (id: string) (version: string) =
        match Registry.tryFind id, Registry.qualifiedVersions id with
        | Some definition, Some versions when versions.Contains version ->
            match definition.Distribution with
            | HostTool -> Some definition
            | _ -> None
        | _ -> None

    /// The Registry's distribution class for a package-distributed repository
    /// lifecycle tool.
    [<Literal>]
    let private PackageLifecycleClass = "repository-lifecycle"

    [<Literal>]
    let private PackageLifecycleMode = "embedded-qualified-package-lifecycle"

    /// Proves that `fromVersion -> entry.Version` of a package-distributed
    /// lifecycle tool is a transition this Conditor build qualifies: the target
    /// version is qualified by the embedded descriptor and has an immutable
    /// distribution mapping, and the Registry names the descriptor's package
    /// and one package artifact digest. Anything else is refused.
    let private packageLifecycleTransition (fromVersion: string) (entry: TargetEntry) =
        let refuse reason =
            Error $"'{entry.Id}' {fromVersion} -> {entry.Version} is a package-distributed lifecycle change, but {reason}"

        let transition =
            { Id = entry.Id
              FromVersion = fromVersion
              ToVersion = entry.Version
              Role = entry.Role
              Mode = PackageLifecycleMode }

        match Registry.tryFind entry.Id, Registry.qualifiedVersions entry.Id with
        | Some definition, Some qualified when definition.Distribution = LifecycleNpm ->
            let expectedPackage = ComponentDefinition.packageFor entry.Version definition

            let mapped =
                match definition.LifecycleSource with
                | Some RegistryPackage -> true
                | Some(GitHubSource _) -> entry.Version = definition.DefaultVersion
                | None -> false

            if not (qualified.Contains entry.Version) then
                let known = qualified |> Seq.sort |> String.concat ", "
                refuse $"this Conditor build has not qualified that exact lifecycle version (qualified: {known})."
            elif not mapped then
                refuse $"Conditor's descriptor has no immutable distribution mapping for {entry.Version}."
            elif entry.Package <> Some expectedPackage then
                let named = entry.Package |> Option.defaultValue "<none>"
                refuse $"the Registry release names package '{named}', not the qualified '{expectedPackage}'."
            else
                match entry.PackageArtifactSha256 with
                | None -> refuse "the Registry release does not name exactly one package artifact digest."
                | Some digest ->
                    Ok
                        { Transition = transition
                          Definition = definition
                          Package = expectedPackage
                          ArtifactSha256 = digest
                          UpgradeArguments = definition.UpgradeArguments
                          VerifyArguments = VerificationGate.argumentsFor entry.Version definition }
        | _ -> refuse "Conditor has no qualified package lifecycle descriptor for it."

    /// The components conditor.json declares that the lock's manifest
    /// snapshot does not, when adding them is the ONLY change since the
    /// environment was established -- an opt-in, for example of an optional
    /// native tool the target set selects. Any other change is not one.
    let optIns target (manifest: ProjectManifest) : ComponentRequest list option =
        match LockFile.readManifestSnapshot target |> Result.bind Manifest.parseText with
        | Error _ -> None
        | Ok established ->
            let known = established.Components |> List.map _.Id |> Set.ofList
            let added = manifest.Components |> List.filter (fun request -> not (known.Contains request.Id))

            let withoutAdded =
                { manifest with Components = manifest.Components |> List.filter (fun request -> known.Contains request.Id) }

            if not added.IsEmpty && withoutAdded = established then Some added else None

    let private prepare
        (trust: TrustedKey list)
        target
        manifestPath
        (manifest: ProjectManifest)
        targetSetPath
        targetDigest
        (ctx: WorkstationContext)
        (probe: string -> string list -> ProcessResult)
        =
        let errors = ResizeArray<string>()
        let normalizedDigest = normalizeSha256 targetDigest
        let rid = Platform.runtimeIdentifier ()

        // A manifest changed since the lock refuses, unless the only change is
        // declaring components to opt in to (checked against the target set
        // below).
        let added =
            match LockFile.verifyManifest target manifestPath with
            | Ok() -> []
            | Error lockErrors ->
                match optIns target manifest with
                | Some added -> added
                | None ->
                    lockErrors |> List.iter errors.Add
                    []

        let targetProfile =
            match ResolvedReleaseSets.loadFile rid targetSetPath normalizedDigest with
            | Ok profile -> Some profile
            | Error error ->
                errors.Add $"Target Registry release set: {error}"
                None

        let entries =
            match targetEntries targetSetPath with
            | Ok values -> values
            | Error error ->
                errors.Add error
                []

        let entryMap = entries |> List.map (fun entry -> entry.Id, entry) |> Map.ofList
        let profileMap =
            targetProfile
            |> Option.map (fun profile -> profile.Components |> List.map (fun release -> release.Id, release) |> Map.ofList)
            |> Option.defaultValue Map.empty

        let feeds =
            match NugetFeed.loadAll targetSetPath with
            | Ok values -> values
            | Error feedErrors ->
                feedErrors |> List.iter (fun error -> errors.Add $"Target Registry release set: {error}")
                Map.empty

        let feedChanges = ResizeArray<NugetFeedRelease * string option>()
        let transitions = ResizeArray<CurrentUpgradeTransition>()
        let embeddedTransitions = ResizeArray<CurrentUpgradeTransition * ComponentDefinition * ProfileComponent>()
        let webTransitions = ResizeArray<WebPackageTransition>()
        let packageTransitions = ResizeArray<PackageLifecycleTransition>()
        let bindingTransitions = ResizeArray<NugetBindingTransition>()

        for request in manifest.Components do
            match request.Version, entryMap |> Map.tryFind request.Id with
            | Some fromVersion, Some targetEntry when fromVersion <> targetEntry.Version ->
                if isDowngrade fromVersion targetEntry.Version then
                    errors.Add
                        $"Current Registry selection would downgrade '{request.Id}' from {fromVersion} to {targetEntry.Version}; --current never downgrades."
                else
                    let mutable mode = "refused"

                    match profileMap |> Map.tryFind request.Id with
                    | Some release when release.Lifecycle.IsSome ->
                        mode <- "repository-lifecycle"
                    | Some release ->
                        match qualifiedEmbeddedTarget request.Id targetEntry.Version with
                        | Some definition ->
                            mode <- "embedded-qualified-lifecycle"
                            embeddedTransitions.Add(
                                ({ Id = request.Id
                                   FromVersion = fromVersion
                                   ToVersion = targetEntry.Version
                                   Role = targetEntry.Role
                                   Mode = mode },
                                 definition,
                                 release)
                            )
                        | None ->
                            errors.Add
                                $"'{request.Id}' {fromVersion} -> {targetEntry.Version} is a native change, but the target release declares no {RepositoryLifecycleContract.Capability} contract and this Conditor build has not qualified that exact lifecycle version."
                    | None when targetEntry.DistributionClass = PackageLifecycleClass && targetEntry.Role = "repository-lifecycle" ->
                        match packageLifecycleTransition fromVersion targetEntry with
                        | Ok packageTransition ->
                            mode <- PackageLifecycleMode
                            packageTransitions.Add packageTransition
                        | Error refusal -> errors.Add refusal
                    | None when feeds.ContainsKey request.Id ->
                        mode <- NugetFeed.Mode
                        feedChanges.Add(feeds[request.Id], Some fromVersion)
                    | None when
                        targetEntry.DistributionClass = NugetFeed.DistributionClass
                        && Registry.tryFind request.Id |> Option.exists NugetBinding.isBinding
                        ->
                        let definition = (Registry.tryFind request.Id).Value

                        match NugetBinding.plan target definition fromVersion targetEntry.Version with
                        | Ok binding ->
                            mode <- NugetBinding.Mode
                            bindingTransitions.Add binding
                        | Error refusals -> refusals |> List.iter errors.Add
                    | None when targetEntry.DistributionClass = WebPackageBinding.DistributionClass ->
                        let planBinding =
                            if added |> List.exists (fun optIn -> optIn.Id = request.Id) then
                                WebPackageBinding.planOptInTrusting trust
                            else
                                WebPackageBinding.planTrusting trust

                        match planBinding target manifest request fromVersion targetSetPath with
                        | Ok webTransition ->
                            mode <- WebPackageTransition.mode webTransition
                            webTransitions.Add webTransition
                        | Error refusals -> refusals |> List.iter errors.Add
                    | None ->
                        errors.Add
                            $"'{request.Id}' {fromVersion} -> {targetEntry.Version} is selected by Registry as {targetEntry.Role}/{targetEntry.DistributionClass}, but Conditor has no safe repository upgrade contract for that distribution."

                    transitions.Add
                        { Id = request.Id
                          FromVersion = fromVersion
                          ToVersion = targetEntry.Version
                          Role = targetEntry.Role
                          Mode = mode }
            | Some _, None when Registry.tryFind request.Id |> Option.isNone ->
                errors.Add
                    $"Registry-only component '{request.Id}' is absent from the target current release set; Conditor will not discard its authority."
            | requested, None ->
                // The committed manifest will declare this set as its authority,
                // and the planner refuses components the authority does not
                // select (CON-F1). Refuse up front instead of after mutation.
                let profile =
                    targetProfile
                    |> Option.map (fun value -> $"{value.Id}@{value.Version}")
                    |> Option.defaultValue "<unverified>"

                errors.Add(
                    RegistryAuthorityBinding.describe (
                        RegistryAuthorityBinding.AbsentFromAuthority(
                            request.Id,
                            requested,
                            { Path = AuthorityPath
                              Sha256 = normalizedDigest
                              Profile = profile }
                        )
                    )
                )
            | None, Some targetEntry ->
                errors.Add
                    $"Component '{request.Id}' has no explicit installed version; current upgrade requires an exact old version before selecting {targetEntry.Version}."
            | _ -> ()

        // An opt-in installs and initialises a native repository-lifecycle
        // tool at exactly the version the target set selects. Anything else
        // added to conditor.json is not something --current can establish.
        for request in added do
            match request.Version, entryMap |> Map.tryFind request.Id, profileMap |> Map.tryFind request.Id with
            | Some declared, Some entry, Some release when declared = entry.Version && release.Lifecycle.IsSome -> ()
            // A NuGet release-asset library is established through its feed.
            | Some declared, Some entry, None when declared = entry.Version && feeds.ContainsKey request.Id ->
                feedChanges.Add(feeds[request.Id], None)
            // A web package the repository already consumes is declared at the
            // version its pins name (CON-332). Behind the target, the
            // transition above proves the pins and moves them; at the target,
            // the pins must already name exactly that release.
            | Some declared, Some entry, None when entry.DistributionClass = WebPackageBinding.DistributionClass ->
                if declared = entry.Version then
                    match WebPackageBinding.verifyDeclaredAtTargetTrusting trust target request declared targetSetPath with
                    | Ok() -> ()
                    | Error problems -> problems |> List.iter errors.Add
            | declared, entry, _ ->
                let selected =
                    entry |> Option.map (fun value -> $"selects {value.Version}") |> Option.defaultValue "does not select it"

                let asked = declared |> Option.defaultValue "no version"

                errors.Add
                    $"'{request.Id}' ({asked}) was added to conditor.json, but --current can only opt in to a native repository-lifecycle component or a NuGet release-asset library at exactly the version the target set selects, or a web package at the version its pins name; the target set {selected}."

        // Every declared feed, moving or not, must be able to use the NuGet
        // configuration. Found later, a tool would already be upgraded.
        for request in manifest.Components do
            feeds
            |> Map.tryFind request.Id
            |> Option.map (NugetFeed.planProblems target)
            |> Option.defaultValue []
            |> List.iter errors.Add

        // An earlier release's mapping can leave out sources the repository's
        // own file declares. Any feed change repairs that; without one, the
        // feed is set up again at the version it has.
        if feedChanges.Count = 0 && not (NugetFeed.lostSources target).Declared.IsEmpty then
            manifest.Components
            |> List.tryPick (fun request -> feeds |> Map.tryFind request.Id)
            |> Option.iter (fun release -> feedChanges.Add(release, Some release.Version))

        let packageSources = if feedChanges.Count = 0 then [] else NugetFeed.plannedSources target

        let transitionList : CurrentUpgradeTransition list =
            transitions
            |> Seq.toList
            |> List.filter (fun transition -> transition.Mode <> "refused")

        // CON-350: every non-web transition also moves the component's
        // foundations capability when one exists (web transitions carry
        // their own edit). A capability stale against the source is refused
        // with the repair that fixes it first.
        let repairHint =
            match manifest.RegistryAuthority with
            | Some authority ->
                $" Repair it first: conditor upgrade --current --check --resolved-set \"{Path.Combine(Path.GetFullPath target, authority.Path)}\" --resolved-set-sha256 {authority.Sha256} (CON-352)."
            | None -> " Bring it into agreement with conditor.json first (CON-352)."

        let webModes = set [ WebPackageTransition.DeclarationMode; WebPackageTransition.BindingMode ]

        let foundationsEdits =
            transitionList
            |> List.filter (fun transition -> not (webModes.Contains transition.Mode))
            |> List.choose (fun transition ->
                let label = $"'{transition.Id}' {transition.FromVersion} -> {transition.ToVersion}:"

                match WebPackageBinding.foundationsEdit label (Path.GetFullPath target) transition.Id transition.FromVersion transition.ToVersion with
                | Ok edit -> edit
                | Error problems ->
                    problems |> List.iter (fun problem -> errors.Add(problem + repairHint))
                    None)

        // CON-352: a declared component that does not move must have every
        // pin at its declared version. Stale foundations capabilities are
        // repaired; any other disagreeing pin is refused by name.
        let movingIds = transitions |> Seq.map (fun transition -> transition.Id) |> Set.ofSeq

        let steady =
            manifest.Components
            |> List.choose (fun request ->
                match request.Version, entryMap |> Map.tryFind request.Id with
                | Some version, Some entry when entry.Version = version && not (movingIds.Contains request.Id) -> Some(request.Id, version)
                | _ -> None)
            |> Map.ofList

        let setReleases =
            try
                Drift.releasesFromSet (File.ReadAllBytes targetSetPath)
            with _ ->
                Map.empty

        let pinRepairs =
            Drift.pinDisagreements setReleases (Path.GetFullPath target) steady
            |> List.choose (fun pin ->
                let declared = steady[pin.SystemId]

                match pin.Source, pin.Version with
                | "foundations", Some stale ->
                    let label = $"'{pin.SystemId}' pin repair {stale} -> {declared}:"

                    match WebPackageBinding.foundationsEdit label (Path.GetFullPath target) pin.SystemId stale declared with
                    | Ok edit -> edit
                    | Error problems ->
                        problems |> List.iter errors.Add
                        None
                | _ ->
                    errors.Add
                        $"'{pin.SystemId}' {pin.Path} pins \"{pin.Specifier}\", but conditor.json declares {declared}; Conditor cannot align this pin kind by itself, so it refuses rather than report the component as current (CON-352)."

                    None)

        let manifestIds = manifest.Components |> List.map _.Id |> Set.ofList

        let workstationProfile =
            targetProfile
            |> Option.map (fun profile ->
                { profile with
                    Components =
                        profile.Components
                        |> List.filter (fun release -> manifestIds.Contains release.Id) })

        let workstationPlan =
            workstationProfile
            |> Option.bind (fun profile ->
                if profile.Components.IsEmpty then
                    None
                else
                    let prerequisites = Engine.discover probe profile.Prerequisites
                    let plan = Engine.plan ctx profile rid prerequisites []
                    plan.Refusals |> List.iter errors.Add
                    Some plan)

        let addedIds = added |> List.map _.Id |> Set.ofList

        let genericInitPlan =
            targetProfile
            |> Option.bind (fun profile ->
                let components =
                    profile.Components
                    |> List.filter (fun release -> addedIds.Contains release.Id && release.Lifecycle.IsSome)
                    |> List.map (fun release -> { release with Role = Some "repository-lifecycle" })

                if components.IsEmpty then
                    None
                else
                    let plan = Lifecycle.plan ctx { profile with Components = components } rid (Path.GetFullPath target) LifecycleOperation.Init
                    plan.Refusals |> List.iter errors.Add
                    Some plan)

        let changedIds = transitionList |> List.map _.Id |> Set.ofList

        let genericChangedProfile =
            targetProfile
            |> Option.map (fun profile ->
                { profile with
                    Components =
                        profile.Components
                        |> List.filter (fun release ->
                            changedIds.Contains release.Id && release.Lifecycle.IsSome)
                        |> List.map (fun release -> { release with Role = Some "repository-lifecycle" }) })

        let genericUpgradePlan =
            genericChangedProfile
            |> Option.bind (fun profile ->
                if profile.Components.IsEmpty then None
                else
                    let plan = Lifecycle.plan ctx profile rid (Path.GetFullPath target) LifecycleOperation.Upgrade
                    plan.Refusals |> List.iter errors.Add
                    Some plan)

        let genericVerifyProfile =
            targetProfile
            |> Option.map (fun profile ->
                { profile with
                    Components =
                        profile.Components
                        |> List.filter (fun release ->
                            manifestIds.Contains release.Id && release.Lifecycle.IsSome)
                        |> List.map (fun release -> { release with Role = Some "repository-lifecycle" }) })

        let genericVerifyPlan =
            genericVerifyProfile
            |> Option.bind (fun profile ->
                if profile.Components.IsEmpty then None
                else
                    let plan = Lifecycle.plan ctx profile rid (Path.GetFullPath target) LifecycleOperation.Verify
                    plan.Refusals |> List.iter errors.Add
                    Some plan)

        let targetManifestText =
            match renderTargetManifest manifestPath normalizedDigest transitionList with
            | Ok text -> text
            | Error error ->
                errors.Add error
                File.ReadAllText manifestPath

        let currentManifestSha = sha256File manifestPath
        let transitionText =
            transitionList
            |> List.sortBy (fun (transition: CurrentUpgradeTransition) -> transition.Id)
            |> List.map (fun (transition: CurrentUpgradeTransition) ->
                $"{transition.Id}|{transition.FromVersion}|{transition.ToVersion}|{transition.Role}|{transition.Mode}")
            |> String.concat "\n"

        let profileIdentity =
            targetProfile
            |> Option.map (fun profile ->
                let sourceIdentity = profile.SourceIdentity |> Option.defaultValue "-"
                $"profile={profile.Id}@{profile.Version}|{sourceIdentity}")
            |> Option.defaultValue "profile=<invalid>"

        let planLines =
                [ "conditor.current-upgrade-plan/v1"
                  $"target={Path.GetFullPath target}"
                  $"manifest=sha256:{currentManifestSha}"
                  $"targetSet=sha256:{normalizedDigest}"
                  profileIdentity
                  workstationPlan |> Option.map (fun plan -> $"workstation={plan.Digest}") |> Option.defaultValue "workstation=-"
                  genericUpgradePlan |> Option.map (fun plan -> $"lifecycleUpgrade={plan.Digest}") |> Option.defaultValue "lifecycleUpgrade=-"
                  genericVerifyPlan |> Option.map (fun plan -> $"lifecycleVerify={plan.Digest}") |> Option.defaultValue "lifecycleVerify=-"
                  transitionText
                  packageTransitions
                  |> Seq.sortBy _.Transition.Id
                  |> Seq.map (fun item ->
                      let upgrade = String.concat " " item.UpgradeArguments
                      let verify = String.concat " " item.VerifyArguments
                      $"package-lifecycle|{item.Transition.Id}|{item.Package}@{item.Transition.ToVersion}|sha256:{item.ArtifactSha256}|upgrade={upgrade}|verify={verify}")
                  |> String.concat "\n"
                  webTransitions
                  |> Seq.sortBy _.Id
                  |> Seq.map WebPackageTransition.digestMaterial
                  |> String.concat "\n" ]

        // Only a plan that changes a NuGet feed carries these lines, so every
        // other plan's digest is unchanged.
        let feedLines =
            feedChanges
            |> Seq.sortBy (fun (release, _) -> release.Id)
            |> Seq.map (fun (release, previous) ->
                let packages =
                    release.Packages
                    |> List.map (fun package -> $"{package.ArtifactName}=sha256:{package.Sha256}")
                    |> String.concat ","

                let from = previous |> Option.defaultValue "-"
                $"nuget-feed|{release.Id}|{from}->{release.Version}|manifest=sha256:{release.ReleaseManifestSha256}|{packages}")
            |> List.ofSeq

        // Only a plan that maps package sources carries this line.
        let sourceLines =
            if packageSources.IsEmpty then [] else [ $"nuget-sources|{JsonSerializer.Serialize(packageSources |> List.map (fun (key, patterns) -> key :: patterns))}" ]

        // Only a plan that opts in carries these lines, so every other plan's
        // digest -- and any authorization already given for it -- is
        // unchanged.
        let optInLines =
            if added.IsEmpty then
                []
            else
                [ added
                  |> List.sortBy _.Id
                  |> List.map (fun request -> $"opt-in|{request.Id}@{request.Version |> Option.defaultValue String.Empty}")
                  |> String.concat "\n"
                  genericInitPlan |> Option.map (fun plan -> $"lifecycleInit={plan.Digest}") |> Option.defaultValue "lifecycleInit=-" ]

        // Only a plan that moves a NuGet application binding carries these
        // lines, so every other plan's digest is unchanged.
        let bindingLines =
            bindingTransitions
            |> Seq.sortBy _.Id
            |> Seq.map NugetBinding.digestMaterial
            |> List.ofSeq

        // Only a plan that moves or repairs a foundations capability carries
        // these lines, so every other plan's digest is unchanged.
        let foundationsLines =
            (foundationsEdits |> List.map (fun edit -> "foundations", edit))
            @ (pinRepairs |> List.map (fun edit -> "pin-repair", edit))
            |> List.sortBy (fun (_, edit) -> edit.Capability)
            |> List.map (fun (kind, edit) -> WebPackageBinding.foundationsDigestLine kind edit)

        let digestMaterial =
            String.concat "\n" (planLines @ optInLines @ feedLines @ sourceLines @ bindingLines @ foundationsLines)

        targetProfile
        |> Option.map (fun profile ->
            { Target = Path.GetFullPath target
              ManifestPath = Path.GetFullPath manifestPath
              CurrentManifestSha256 = currentManifestSha
              TargetSetPath = Path.GetFullPath targetSetPath
              TargetSetSha256 = normalizedDigest
              TargetProfile = profile
              TargetManifestText = targetManifestText
              Transitions = transitionList
              OptIns = added
              WorkstationPlan = workstationPlan
              GenericInitPlan = genericInitPlan
              GenericUpgradePlan = genericUpgradePlan
              GenericVerifyPlan = genericVerifyPlan
              EmbeddedTransitions = embeddedTransitions |> Seq.toList
              PackageLifecycleTransitions = packageTransitions |> Seq.toList |> List.sortBy _.Transition.Id
              WebPackageTransitions = webTransitions |> Seq.toList |> List.sortBy _.Id
              NugetFeedChanges = feedChanges |> Seq.toList |> List.sortBy (fun (release, _) -> release.Id)
              PackageSources = packageSources
              ReplacedPackages = feedChanges |> Seq.toList |> List.collect (fst >> NugetFeed.changedPackages target)
              NugetBindingTransitions = bindingTransitions |> Seq.toList |> List.sortBy _.Id
              FoundationsEdits = foundationsEdits
              PinRepairs = pinRepairs
              Refusals = errors |> Seq.distinct |> Seq.toList
              Digest = "sha256:" + sha256Text digestMaterial })

    /// The current-upgrade plan under an explicit release-attestation trust
    /// set (tests); `preview` uses the keys pinned in this build.
    let previewTrusting trust target manifestPath manifest targetSetPath targetDigest ctx probe =
        if not (File.Exists manifestPath) then
            Error [ $"Manifest not found: {manifestPath}" ]
        elif not (File.Exists targetSetPath) then
            Error [ $"Target resolved set not found: {targetSetPath}" ]
        else
            match prepare trust target manifestPath manifest targetSetPath targetDigest ctx probe with
            | None -> Error [ "Unable to construct a current-upgrade plan from the target Registry release set." ]
            | Some plan -> Ok plan

    let preview target manifestPath manifest targetSetPath targetDigest ctx probe =
        previewTrusting ReleaseAttestation.embedded.Value target manifestPath manifest targetSetPath targetDigest ctx probe

    let private writeAtomically (path: string) (bytes: byte array) =
        let parent = Path.GetDirectoryName path |> Option.ofObj |> Option.defaultValue "."
        Directory.CreateDirectory parent |> ignore
        let temporary = $"{path}.conditor-current-{Guid.NewGuid():N}.tmp"

        try
            File.WriteAllBytes(temporary, bytes)
            File.Move(temporary, path, true)
        finally
            if File.Exists temporary then File.Delete temporary

    let private executeEmbedded
        (target: string)
        (ctx: WorkstationContext)
        ((transition, definition, release): CurrentUpgradeTransition * ComponentDefinition * ProfileComponent)
        =
        let executable = installedExecutable ctx release
        let upgrade = ProcessRunner.runProcess target executable definition.UpgradeArguments

        if upgrade.ExitCode <> 0 then
            Error
                [ $"Current upgrade stopped at {transition.Id}@{transition.ToVersion} upgrade."
                  $"Executable: {executable}"
                  upgrade.StandardOutput.Trim()
                  upgrade.StandardError.Trim() ]
            |> Result.mapError (List.filter (String.IsNullOrWhiteSpace >> not))
        else
            let verify =
                ProcessRunner.runProcess
                    target
                    executable
                    (VerificationGate.argumentsFor transition.ToVersion definition)

            // Review signals are collected by the full verification that
            // follows every transition; this step only has to pass the gate.
            VerificationGate.interpret transition.Id transition.ToVersion definition verify
            |> Result.map ignore
            |> Result.mapError (fun reasons ->
                $"Current upgrade installed {transition.Id}@{transition.ToVersion}, but its repository verification failed."
                :: reasons)

    /// Runs the qualified package's own upgrade at exactly the target version,
    /// then its verify contract; either failing stops the current upgrade
    /// before any governance changes.
    let private executePackageLifecycle (target: string) (item: PackageLifecycleTransition) =
        let transition = item.Transition

        let run kind arguments =
            ProcessRunner.run
                target
                { Sequence = 0
                  ComponentId = transition.Id
                  ComponentVersion = transition.ToVersion
                  Kind = kind
                  Execution = Planner.lifecycleProcess target transition.ToVersion item.Definition arguments }

        let upgrade = run UpgradeLifecycle item.UpgradeArguments

        if upgrade.ExitCode <> 0 then
            [ $"Current upgrade stopped at {transition.Id}@{transition.ToVersion} upgrade ({item.Package}@{transition.ToVersion})."
              upgrade.StandardOutput.Trim()
              upgrade.StandardError.Trim() ]
            |> List.filter (String.IsNullOrWhiteSpace >> not)
            |> Error
        else
            run VerifyLifecycle item.VerifyArguments
            |> VerificationGate.interpret transition.Id transition.ToVersion item.Definition
            |> Result.map ignore
            |> Result.mapError (fun reasons ->
                $"Current upgrade ran {transition.Id}@{transition.ToVersion} upgrade, but its repository verification failed."
                :: reasons)

    let applyTrusting
        (trust: TrustedKey list)
        target
        manifestPath
        manifest
        targetSetPath
        targetDigest
        ctx
        probe
        authorization
        =
        let preview target manifestPath manifest targetSetPath targetDigest ctx probe =
            previewTrusting trust target manifestPath manifest targetSetPath targetDigest ctx probe

        match preview target manifestPath manifest targetSetPath targetDigest ctx probe with
        | Error errors -> Error errors
        | Ok plan when plan.Digest <> authorization ->
            Error
                [ $"Authorization {authorization} does not match the current-upgrade plan {plan.Digest}."
                  "Run conditor upgrade --current --check again and review the exact current plan." ]
        | Ok plan when not plan.Refusals.IsEmpty ->
            Error plan.Refusals
        | Ok plan ->
            // Every file Conditor itself edits, as it was before this upgrade,
            // so a failed consistency invariant restores them (CON-351).
            let edited =
                [ for transition in plan.WebPackageTransitions do
                      for binding in transition.Bindings do
                          yield binding.PackageJsonPath
                          yield binding.LockPath
                      match transition.Foundations with
                      | Some edit -> yield edit.Path
                      | None -> ()
                  for edit in plan.FoundationsEdits @ plan.PinRepairs do
                      yield edit.Path
                  for binding in plan.NugetBindingTransitions do
                      yield! NugetBinding.editedPaths target binding ]
                |> List.distinct
                |> List.filter File.Exists
                |> List.map (fun path -> path, File.ReadAllBytes path)

            let restoreEdited (errors: string list) =
                edited |> List.iter (fun (path: string, bytes: byte array) -> File.WriteAllBytes(path, bytes))
                errors

            // CON-356: the repository before this run's first effect. Any
            // refusal or failure from here on returns every repository file
            // to exactly this state, including files a component's own
            // lifecycle wrote (docs, .echelon/ros.json, new schemas), not only
            // the files Conditor edits itself.
            let snapshot = RepositorySnapshot.take target

            let rollbackOnError (result: Result<CurrentUpgradeResult, string list>) =
                match result with
                | Ok value -> Ok value
                | Error errors ->
                    let restored = RepositorySnapshot.restore snapshot

                    let summary =
                        match restored with
                        | [] -> "No repository file had changed; conditor.json, the authority and the lock are unchanged."
                        | paths ->
                            let shown = String.concat ", " paths
                            $"Every repository file this run changed was restored to its state before the run ({paths.Length}: {shown}); conditor.json, the authority and the lock are unchanged."

                    Error(errors @ [ summary ])

            let workstationResult =
                match plan.WorkstationPlan with
                | None -> Ok()
                | Some workstation ->
                    match Engine.apply ctx probe workstation workstation.Digest true with
                    | Error error -> Error [ $"Workstation current-upgrade failed: {error}" ]
                    | Ok result ->
                        match result.Failed with
                        | Some(step, detail) -> Error [ $"Workstation current-upgrade failed at {step}: {detail}" ]
                        | None -> Ok()

            workstationResult
            |> Result.bind (fun () ->
                // An opted-in tool, just installed, establishes itself in the
                // repository before anything verifies it.
                match plan.GenericInitPlan with
                | None -> Ok()
                | Some lifecycle ->
                    match Lifecycle.apply ctx probe lifecycle lifecycle.Digest with
                    | Error error -> Error [ $"Repository lifecycle opt-in failed: {error}" ]
                    | Ok result ->
                        match result.Failed with
                        | Some(step, detail) -> Error [ $"Repository lifecycle opt-in failed at {step}: {detail}" ]
                        | None -> Ok())
            |> Result.bind (fun () ->
                match plan.GenericUpgradePlan with
                | None -> Ok()
                | Some lifecycle ->
                    match Lifecycle.apply ctx probe lifecycle lifecycle.Digest with
                    | Error error -> Error [ $"Repository lifecycle current-upgrade failed: {error}" ]
                    | Ok result ->
                        match result.Failed with
                        | Some(step, detail) -> Error [ $"Repository lifecycle current-upgrade failed at {step}: {detail}" ]
                        | None -> Ok())
            |> Result.bind (fun () ->
                plan.EmbeddedTransitions
                |> List.fold
                    (fun state transition ->
                        state |> Result.bind (fun () -> executeEmbedded target ctx transition))
                    (Ok()))
            |> Result.bind (fun () ->
                plan.PackageLifecycleTransitions
                |> List.fold
                    (fun state transition ->
                        state |> Result.bind (fun () -> executePackageLifecycle target transition))
                    (Ok()))
            |> Result.bind (fun () ->
                WebPackageBinding.executeAll
                    (WebPackageBinding.fetchArtifact ctx)
                    ProcessRunner.runProcess
                    plan.WebPackageTransitions)
            |> Result.bind (fun () ->
                // Every package is proven against the Registry digest before
                // its feed changes; the final repository verification below
                // proves the feed again.
                plan.NugetFeedChanges
                |> List.fold
                    (fun state (release, previous) ->
                        state
                        |> Result.bind (fun () ->
                            NugetFeed.ensure (NugetFeed.fetchVendored target (NugetFeed.fetchWith ctx.ArtifactMirror ctx.Offline)) target previous release
                            |> Result.mapError (fun errors -> $"NuGet feed {release.Id}@{release.Version} failed:" :: errors)))
                    (Ok()))
            |> Result.bind (fun () ->
                // Pins are re-proven against the plan before any file is
                // written; CON-351 below proves the moved pins again.
                plan.NugetBindingTransitions
                |> List.fold (fun state binding -> state |> Result.bind (fun () -> NugetBinding.apply target binding)) (Ok()))
            |> Result.bind (fun () ->
                // CON-350, CON-352: move or repair foundations capabilities.
                (plan.FoundationsEdits @ plan.PinRepairs)
                |> List.fold
                    (fun state edit ->
                        state
                        |> Result.bind (fun () ->
                            WebPackageBinding.applyFoundations edit
                            |> Result.mapError (fun problem -> [ $"'{edit.Capability}' {problem}" ])))
                    (Ok())
                |> Result.mapError restoreEdited)
            |> Result.bind (fun () ->
                // CON-351: every pin kind drift reads names the version this
                // upgrade leaves declared, or nothing is committed.
                let transitionsById = plan.Transitions |> List.map (fun transition -> transition.Id, transition.ToVersion) |> Map.ofList

                let expected =
                    manifest.Components
                    |> List.choose (fun request ->
                        match transitionsById |> Map.tryFind request.Id with
                        | Some version -> Some(request.Id, version)
                        | None -> request.Version |> Option.map (fun version -> request.Id, version))
                    |> Map.ofList

                let releases = Drift.releasesFromSet (File.ReadAllBytes plan.TargetSetPath)

                match Drift.pinDisagreements releases (Path.GetFullPath target) expected with
                | [] -> Ok()
                | disagreements ->
                    disagreements
                    |> List.map (fun pin ->
                        let shown = pin.Version |> Option.defaultValue $"\"{pin.Specifier}\""
                        $"Pin consistency invariant failed: '{pin.SystemId}' {pin.Path} ({pin.Source}) names {shown}, not {expected[pin.SystemId]} (CON-351).")
                    |> restoreEdited
                    |> Error)
            |> Result.bind (fun () ->
                match plan.GenericVerifyPlan with
                | None -> Ok()
                | Some lifecycle ->
                    match Lifecycle.apply ctx probe lifecycle lifecycle.Digest with
                    | Error error -> Error [ $"Post-upgrade generic verification failed: {error}" ]
                    | Ok result ->
                        match result.Failed with
                        | Some(step, detail) -> Error [ $"Post-upgrade generic verification failed at {step}: {detail}" ]
                        | None -> Ok())
            |> Result.bind (fun () ->
                let authorityBytes = File.ReadAllBytes plan.TargetSetPath
                let observed = sha256Bytes authorityBytes

                if observed <> plan.TargetSetSha256 then
                    Error
                        [ $"Target Registry authority changed after authorization: expected sha256:{plan.TargetSetSha256}, observed sha256:{observed}." ]
                elif sha256File manifestPath <> plan.CurrentManifestSha256 then
                    Error [ "conditor.json changed after current-upgrade authorization; governance was not modified." ]
                else
                    let pendingRelative = $".conditor/authority/current-upgrade-{Guid.NewGuid():N}.json"
                    let pendingPath = Path.Combine(Path.GetFullPath target, pendingRelative)
                    Directory.CreateDirectory(Path.GetDirectoryName pendingPath |> Option.ofObj |> Option.defaultValue target) |> ignore
                    File.WriteAllBytes(pendingPath, authorityBytes)

                    match Manifest.parseText plan.TargetManifestText with
                    | Error errors ->
                        File.Delete pendingPath
                        Error errors
                    | Ok targetManifest ->
                        let verificationManifest =
                            { targetManifest with
                                RegistryAuthority =
                                    Some
                                        { Kind = "resolved-release-set"
                                          Path = pendingRelative.Replace('\\', '/')
                                          Sha256 = plan.TargetSetSha256 } }

                        // Verify with the tools this upgrade installed. The
                        // workstation step puts them in its bin directory and
                        // adds that to future shells' PATH, not this
                        // process's, so resolving bare names through PATH
                        // here found nothing newly installed (an optional
                        // native CLI such as strata) or a different copy
                        // that happened to be on PATH.
                        let installed =
                            match plan.WorkstationPlan with
                            | Some _ -> [ WorkstationPaths.binDir ctx ]
                            | None -> []

                        let verification =
                            Requirements.verify target verificationManifest
                            |> Result.bind (fun () ->
                                Planner.createTrusting trust target Verify verificationManifest
                                |> Result.bind (fun verifyPlan ->
                                    Installer.executeWithSignalsUsing (ProcessRunner.runIn installed) target String.Empty verifyPlan
                                    |> Result.map snd))

                        match verification with
                        | Error errors ->
                            File.Delete pendingPath
                            Error(
                                "Full repository verification failed after component upgrades; existing Conditor governance was left unchanged."
                                :: errors
                            )
                        | Ok reviewSignals ->
                            let finalAuthorityPath = Path.Combine(Path.GetFullPath target, AuthorityPath)
                            let oldAuthority =
                                if File.Exists finalAuthorityPath then Some(File.ReadAllBytes finalAuthorityPath) else None
                            let oldManifest = File.ReadAllBytes manifestPath

                            let commitResult =
                                try
                                    writeAtomically finalAuthorityPath authorityBytes
                                    writeAtomically manifestPath (Encoding.UTF8.GetBytes plan.TargetManifestText)

                                    match Manifest.load manifestPath with
                                    | Error errors -> Error errors
                                    | Ok committedManifest ->
                                        match Planner.createTrusting trust target Init committedManifest with
                                        | Error errors -> Error errors
                                        | Ok lockPlan ->
                                            let lockFile = Path.Combine(Path.GetFullPath target, ".conditor", "lock.json")
                                            let oldLock = if File.Exists lockFile then Some(File.ReadAllBytes lockFile) else None
                                            let lockPath = LockFile.writeWith target manifestPath lockPlan reviewSignals

                                            // A lock never depends on untracked or
                                            // ignored files (kemiller2002/ordo#75).
                                            match LockFile.untrackedSignalPaths target with
                                            | _ :: _ as untracked ->
                                                match oldLock with
                                                | Some bytes -> writeAtomically lockFile bytes
                                                | None -> File.Delete lockFile

                                                let shown = String.concat ", " untracked
                                                Error [ $"The new lock names review-signal paths Git does not track ({shown}); a lock must not depend on untracked or ignored files." ]
                                            | [] ->

                                            let remaining =
                                                match preview target manifestPath committedManifest targetSetPath targetDigest ctx probe with
                                                | Ok second -> second.Transitions.IsEmpty && second.PinRepairs.IsEmpty
                                                | Error _ -> false

                                            Ok
                                                { ChangedComponents = plan.Transitions |> List.map _.Id
                                                  OptedIn =
                                                    plan.OptIns
                                                    |> List.map (fun request -> $"{request.Id}@{request.Version |> Option.defaultValue String.Empty}")
                                                  LockPath = lockPath
                                                  AuthorityPath = finalAuthorityPath
                                                  NoRemainingVersionChanges = remaining }
                                with ex ->
                                    writeAtomically manifestPath oldManifest

                                    match oldAuthority with
                                    | Some bytes -> writeAtomically finalAuthorityPath bytes
                                    | None -> if File.Exists finalAuthorityPath then File.Delete finalAuthorityPath

                                    Error [ $"Unable to commit current-upgrade governance atomically: {ex.Message}" ]

                            if File.Exists pendingPath then File.Delete pendingPath

                            // A refusal after the new authority and manifest were
                            // written (for example when the lock plan cannot be
                            // built) must not leave them behind with a stale lock.
                            match commitResult with
                            | Error errors ->
                                writeAtomically manifestPath oldManifest

                                match oldAuthority with
                                | Some bytes -> writeAtomically finalAuthorityPath bytes
                                | None -> if File.Exists finalAuthorityPath then File.Delete finalAuthorityPath

                                Error("Committing the current upgrade failed; the previous authority and conditor.json were restored." :: errors)
                            | Ok _ -> commitResult)
            |> rollbackOnError

    let apply target manifestPath manifest targetSetPath targetDigest ctx probe authorization =
        applyTrusting ReleaseAttestation.embedded.Value target manifestPath manifest targetSetPath targetDigest ctx probe authorization
