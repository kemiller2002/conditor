namespace Conditor.Core

// The current-upgrade contract for package-distributed web bindings: Registry
// `project-binding` selections whose distribution class is `web-package`
// (Limen, Forma, Folio). Conditor proves the exact source and target releases,
// changes the repository's pins only through its package manager, proves the
// result against the Registry package digest, and refuses every state it
// cannot prove. See docs/web-package-upgrade-contract.md.

open System
open System.IO
open System.Net.Http
open System.Security.Cryptography
open System.Text.Json
open System.Text.Json.Nodes
open System.Text.RegularExpressions
open Conditor.Core.Workstation

type DependencySection =
    | Dependencies
    | DevDependencies
    | OptionalDependencies
    | PeerDependencies

/// One package.json declaration of the component, observed at its exact source.
type WebPackageBinding =
    { ProjectDirectory: string
      Section: DependencySection
      Package: string
      Specifier: string
      PackageJsonPath: string
      PackageJsonSha256: string
      LockPath: string
      LockSha256: string }

/// The `.echelon/foundations.json` capability version a web-package
/// transition moves with its package pins (CON-331): a surgical edit of
/// exactly the capability's `version` value, computed and proven at plan time.
type FoundationsEdit =
    { Path: string
      Sha256: string
      Capability: string
      FromVersion: string
      ToVersion: string
      /// The capability's `releaseArtifact` moving with the version (source
      /// URL, target URL), when it records one. Both URLs are the embedded
      /// descriptor's `releaseArtifacts` for the two versions (WI-0055).
      ReleaseArtifact: (string * string) option }

/// A release at which a web package breaks what applications author
/// against it. A transition from below `Release` to it or later crosses the
/// boundary: npm moves the pin, but only the application can migrate its own
/// source, so the plan names the migration and binds it into the digest
/// rather than moving the pin silently.
type WebPackageBoundary =
    { Id: string
      Release: string
      Migration: string }

type WebPackageTransition =
    { Id: string
      FromVersion: string
      SourcePackage: string
      Target: WebPackageRelease
      Bindings: WebPackageBinding list
      /// The foundations capability version this transition also moves.
      Foundations: FoundationsEdit option
      /// True when the component is being declared to Conditor by this
      /// upgrade (CON-332): its source is proven by the repository's pins and
      /// lockfile, not by a recorded Registry authority.
      OptIn: bool
      /// How the target release is qualified (CON-344): `exact` (this build's
      /// qualifiedVersions) or `attested:<range>:<keyId>` (a verified Registry
      /// release attestation inside the descriptor's qualifiedRange).
      Qualification: string
      /// The breaking release boundaries this transition crosses, each with
      /// what the application must migrate (see WebPackageBoundary). Empty
      /// for a transition inside one release line.
      Boundaries: WebPackageBoundary list }

module DependencySection =
    let all = [ Dependencies; DevDependencies; OptionalDependencies; PeerDependencies ]

    let jsonName =
        function
        | Dependencies -> "dependencies"
        | DevDependencies -> "devDependencies"
        | OptionalDependencies -> "optionalDependencies"
        | PeerDependencies -> "peerDependencies"

    let npmSaveFlag =
        function
        | Dependencies -> "--save-prod"
        | DevDependencies -> "--save-dev"
        | OptionalDependencies -> "--save-optional"
        | PeerDependencies -> "--save-peer"

module FoundationsEdit =
    /// The key under which the frozen indy-init scaffold records a capability's
    /// release-asset URL (Folio 0.3.0). Unlike other release-naming keys,
    /// Conditor can prove its value for any version its embedded descriptor
    /// lists in `releaseArtifacts`, so it moves with the version (WI-0055).
    [<Literal>]
    let ReleaseArtifactKey = "releaseArtifact"

    /// One digest line for a foundations edit. The release-asset suffix is
    /// present only on an edit that moves one, so every other plan's digest
    /// is unchanged.
    let digestLine (kind: string) (edit: FoundationsEdit) =
        let artifact =
            edit.ReleaseArtifact
            |> Option.map (fun (source, target) -> $"|{ReleaseArtifactKey}:{source}->{target}")
            |> Option.defaultValue ""

        $"{kind}|{edit.Path}|{edit.Capability}|{edit.FromVersion}->{edit.ToVersion}|sha256:{edit.Sha256}{artifact}"

module WebPackageTransition =
    [<Literal>]
    let DeclarationMode = "web-package-declaration"

    [<Literal>]
    let BindingMode = "web-package-binding"

    let mode (transition: WebPackageTransition) =
        if transition.Bindings.IsEmpty then DeclarationMode else BindingMode

    let private quiet = [ "--ignore-scripts"; "--no-audit"; "--no-fund" ]

    /// The ordered npm invocations, each as (working directory, arguments).
    let steps (transition: WebPackageTransition) =
        transition.Bindings
        |> List.collect (fun binding ->
            let removal =
                if binding.Package <> transition.Target.Package then
                    [ binding.ProjectDirectory, [ "uninstall" ] @ quiet @ [ binding.Package ] ]
                else
                    []

            removal
            @ [ binding.ProjectDirectory,
                [ "install"; "--save-exact"; DependencySection.npmSaveFlag binding.Section ]
                @ quiet
                @ [ $"{transition.Target.Package}@{transition.Target.Specifier}" ] ])

    let digestMaterial (transition: WebPackageTransition) =
        let target = transition.Target

        let header =
            $"web|{transition.Id}|{transition.FromVersion}|{transition.SourcePackage}|{target.Version}|{target.Package}|{target.Specifier}|package=sha256:{target.ArtifactSha256}|release=sha256:{target.ReleaseManifestSha256}"

        // Only a transition that moves a foundations capability or opts a
        // component in carries these lines, so every other plan's digest is
        // unchanged.
        let foundations =
            transition.Foundations
            |> Option.map (fun edit -> "  " + FoundationsEdit.digestLine "foundations" edit)
            |> Option.toList

        let optIn = if transition.OptIn then [ "  opt-in" ] else []

        let qualification =
            if transition.Qualification = "exact" then [] else [ $"  qualification|{transition.Qualification}" ]

        // Only a transition that crosses a breaking boundary carries these
        // lines, so every other plan's digest is unchanged.
        let boundaries =
            transition.Boundaries
            |> List.map (fun boundary -> $"  crosses|{boundary.Id}|{boundary.Release}|{boundary.Migration}")

        transition.Bindings
        |> List.map (fun binding ->
            $"  {binding.PackageJsonPath}|{DependencySection.jsonName binding.Section}|{binding.Package}|{binding.Specifier}|sha256:{binding.PackageJsonSha256}|{binding.LockPath}|sha256:{binding.LockSha256}")
        |> fun lines -> String.concat "\n" (header :: lines @ foundations @ optIn @ qualification @ boundaries)

module WebPackageBoundary =
    /// Every breaking boundary Conditor knows of, by component.
    let all: WebPackageBoundary list =
        [ { Id = "forma"
            Release = "1.0.0"
            Migration =
              "Forma 1.0.0 renames its ef- namespace to forma- (FORMA-NS-001: every .ef-* class, --ef-* property, data-ef-* attribute and <ef-*> tag; data-ef-brand is data-forma-brand) and removes Echelon branding (BNR-001, EDS-ADR-002: dist/brands/echelon.css and the Echelon marketing bundles are gone). Before authorizing, migrate the application's source with the target release's codemod (dotnet run --project <package>/tools/NamespaceMigrator/NamespaceMigrator.fsproj -- <paths>, then --check), and declare echelon-theme for an Echelon application." }
          { Id = "forma"
            Release = "2.0.0"
            Migration =
              "Forma 2.0.0 removes and renames no class, attribute or token, but changes the layout of existing markup: layout slots are query containers, so a component in a narrow column takes its narrow layout, several components stack below 20rem, and tile rows wrap. Its checker also refuses markup that 1.x accepted (for example a described select, checkbox or switch without aria-labelledby, FORMA-P027). Before authorizing, review the application's pages at wide and narrow widths against the target release, and run its own checks." } ]

    /// The boundaries a move of `id` from `fromVersion` to `toVersion`
    /// crosses. Unparseable versions cross nothing; the transition's own
    /// qualification refuses them.
    let crossed (id: string) (fromVersion: string) (toVersion: string) =
        match SemanticVersion.tryParse fromVersion, SemanticVersion.tryParse toVersion with
        | Some source, Some target ->
            all
            |> List.filter (fun boundary ->
                boundary.Id = id
                && SemanticVersion.tryParse boundary.Release
                   |> Option.exists (fun release -> source < release && target >= release))
        | _ -> []

module WebPackageBinding =
    [<Literal>]
    let DistributionClass = WebPackageRelease.DistributionClass
    let private fileName (path: string) =
        PathText.fileNameOr path path

    let private ignoredDirectories = set [ "node_modules"; ".git"; "bin"; "obj"; ".conditor" ]

    let private sha256Bytes (bytes: byte array) =
        bytes |> SHA256.HashData |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

    let private sha256File (path: string) = File.ReadAllBytes path |> sha256Bytes

    let private integrityOf (bytes: byte array) =
        "sha512-" + Convert.ToBase64String(SHA512.HashData bytes)

    let private tryProperty (name: string) (element: JsonElement) =
        let mutable value = Unchecked.defaultof<JsonElement>

        if element.ValueKind = JsonValueKind.Object && element.TryGetProperty(name, &value) then
            Some value
        else
            None

    let private str name element =
        tryProperty name element
        |> Option.bind (fun value ->
            if value.ValueKind = JsonValueKind.String then value.GetString() |> Option.ofObj else None)
        |> Option.filter (String.IsNullOrWhiteSpace >> not)

    let private nodeString (node: JsonNode | null) =
        match node with
        | :? JsonValue as value ->
            match value.TryGetValue<string>() with
            | true, text -> text |> Option.ofObj
            | _ -> None
        | _ -> None

    let private nodeObject (node: JsonNode | null) =
        match node with
        | :? JsonObject as value -> Some value
        | _ -> None

    let private parseObject (path: string) =
        try
            JsonNode.Parse(File.ReadAllText path) |> nodeObject
        with :? JsonException ->
            None

    let private prefix (id: string) (fromVersion: string) (toVersion: string) =
        $"'{id}' {fromVersion} -> {toVersion} web-package binding:"

    // ---- Registry release identity (WebPackageRelease.fs) -----------------

    /// The release attestation outcome of the entry a set selects for `id`,
    /// which must select exactly `version`.
    let private attestationIn (trust: TrustedKey list) (setPath: string) (id: string) (version: string) =
        try
            use document = JsonDocument.Parse(File.ReadAllBytes setPath)

            match tryProperty "components" document.RootElement with
            | Some value when value.ValueKind = JsonValueKind.Array ->
                value.EnumerateArray()
                |> Seq.tryFind (fun entry -> str "systemId" entry = Some id)
                |> Option.map (fun entry ->
                    match str "version" entry with
                    | Some selected when selected = version -> ReleaseAttestation.verify trust entry
                    | Some selected -> NotAttested $"the Registry set selects {selected}, not {version}"
                    | None -> NotAttested "the Registry set names no version")
                |> Option.defaultValue (NotAttested "the Registry set does not select it")
            | _ -> NotAttested "the set selects nothing"
        with ex ->
            NotAttested $"the set cannot be read: {ex.Message}"

    /// The exact release a resolved release set selects for `id`.
    let releaseIn (setPath: string) (id: string) : Result<WebPackageRelease, string list> =
        WebPackageRelease.releaseIn setPath id

    // ---- Repository observation --------------------------------------------

    let rec private packageJsonFiles (directory: string) : string list =
        let here =
            Path.Combine(directory, "package.json")
            |> fun path -> if File.Exists path then [ path ] else []

        let below =
            Directory.EnumerateDirectories directory
            |> Seq.filter (fun child -> not (ignoredDirectories.Contains(fileName child)))
            |> Seq.filter (fun child -> not (File.GetAttributes(child).HasFlag FileAttributes.ReparsePoint))
            |> Seq.sort
            |> Seq.collect packageJsonFiles
            |> Seq.toList

        here @ below

    let private lockKinds =
        [ "package-lock.json", "npm"
          "npm-shrinkwrap.json", "npm"
          "pnpm-lock.yaml", "pnpm"
          "yarn.lock", "yarn"
          "bun.lock", "bun"
          "bun.lockb", "bun" ]

    /// The nearest lockfile directory at or above `directory`, within `root`.
    let rec private nearestLocks (root: string) (directory: string) =
        let present =
            lockKinds
            |> List.map (fun (name, kind) -> Path.Combine(directory, name), kind)
            |> List.filter (fst >> File.Exists)

        if not present.IsEmpty then
            present
        elif String.Equals(Path.GetFullPath directory, Path.GetFullPath root, StringComparison.Ordinal) then
            []
        else
            match Path.GetDirectoryName directory |> Option.ofObj with
            | Some parent when parent.StartsWith(root, StringComparison.Ordinal) -> nearestLocks root parent
            | _ -> []

    let private lockEntry (lockPath: string) (projectDirectory: string) (package: string) =
        parseObject lockPath
        |> Option.bind (fun root -> nodeObject root["packages"])
        |> Option.bind (fun packages ->
            let lockDirectory = Path.GetDirectoryName lockPath |> Option.ofObj |> Option.defaultValue projectDirectory
            let relative = Path.GetRelativePath(lockDirectory, projectDirectory).Replace('\\', '/')

            [ if relative <> "." then yield $"{relative}/node_modules/{package}"
              yield $"node_modules/{package}" ]
            |> List.tryPick (fun key -> nodeObject packages[key]))

    let private isExactSource (fromVersion: string) (specifier: string) =
        specifier = fromVersion
        || Regex.IsMatch(
            specifier,
            $"^https://github\\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/releases/download/[^/\\s]+/[^/\\s]+-{Regex.Escape fromVersion}\\.tgz$",
            RegexOptions.CultureInvariant
        )

    let private observeBinding
        (label: string)
        (root: string)
        (fromVersion: string)
        (sourceSpecifier: string option)
        (sourcePackage: string)
        (target: WebPackageRelease)
        (packageJsonPath: string)
        (manifest: JsonObject)
        (section: DependencySection)
        (package: string)
        (specifier: string)
        : Result<WebPackageBinding, string list> =
        let projectDirectory = Path.GetDirectoryName packageJsonPath |> Option.ofObj |> Option.defaultValue root
        let shown = Path.GetRelativePath(root, packageJsonPath).Replace('\\', '/')
        let where = $"{shown} {DependencySection.jsonName section}"

        let refuse (detail: string) = Error [ $"{label} {where} {detail}" ]

        let sourceAccepted =
            package = sourcePackage
            && (match sourceSpecifier with
                | Some exact -> specifier = exact
                | None -> isExactSource fromVersion specifier)

        if package = target.Package && specifier = target.Specifier then
            refuse
                $"already pins {target.Package}@{target.Specifier}, but conditor.json and the lock declare {fromVersion}; the binding was changed outside Conditor and will not be recorded as a Conditor transition."
        elif not sourceAccepted then
            let expected = sourceSpecifier |> Option.defaultValue fromVersion

            refuse
                $"declares {package}@\"{specifier}\", which is not an exact pin of the declared source {sourcePackage}@{expected}; Conditor refuses unpinned or modified bindings."
        else
            match nodeString manifest["packageManager"] with
            | Some manager when not (manager.StartsWith("npm@", StringComparison.Ordinal)) ->
                refuse $"belongs to a project that declares packageManager '{manager}'; only npm has a qualified Conditor upgrade contract."
            | _ ->
                match nearestLocks root projectDirectory with
                | [] ->
                    refuse "has no lockfile; Conditor will not change a binding whose resolution is not locked (and never writes a lockfile by hand)."
                | [ lockPath, "npm" ] ->
                    match lockEntry lockPath projectDirectory sourcePackage with
                    | None ->
                        refuse $"is not recorded in lockfile {Path.GetRelativePath(root, lockPath)}; the lockfile disagrees with package.json."
                    | Some entry ->
                        let lockedVersion = nodeString entry["version"]
                        let lockedResolved = nodeString entry["resolved"]

                        if lockedVersion <> Some fromVersion then
                            let shownVersion = lockedVersion |> Option.defaultValue "<absent>"
                            refuse $"is locked at {shownVersion} in lockfile {Path.GetRelativePath(root, lockPath)}, not the declared source {fromVersion}."
                        elif specifier <> fromVersion && lockedResolved.IsSome && lockedResolved <> Some specifier then
                            refuse $"resolves to {lockedResolved.Value} in the lockfile, not its declared specifier {specifier}."
                        else
                            Ok
                                { ProjectDirectory = projectDirectory
                                  Section = section
                                  Package = package
                                  Specifier = specifier
                                  PackageJsonPath = packageJsonPath
                                  PackageJsonSha256 = sha256File packageJsonPath
                                  LockPath = lockPath
                                  LockSha256 = sha256File lockPath }
                | [ lockPath, kind ] ->
                    refuse $"is locked by {kind} ({fileName lockPath}); {kind} has no qualified Conditor upgrade contract."
                | several ->
                    let names = several |> List.map (fst >> fileName) |> String.concat ", "
                    refuse $"has ambiguous lockfiles ({names}); Conditor will not choose a package manager."

    let private observe label root fromVersion sourceSpecifier sourcePackage (target: WebPackageRelease) =
        packageJsonFiles root
        |> List.map (fun path ->
            match parseObject path with
            | None -> Error [ $"{label} {Path.GetRelativePath(root, path)} is not a valid JSON object." ]
            | Some manifest ->
                DependencySection.all
                |> List.collect (fun section ->
                    match nodeObject manifest[DependencySection.jsonName section] with
                    | None -> []
                    | Some dependencies ->
                        [ sourcePackage; target.Package ]
                        |> List.distinct
                        |> List.choose (fun package ->
                            match dependencies[package] with
                            | null -> None
                            | node ->
                                match nodeString node with
                                | Some specifier ->
                                    Some(observeBinding label root fromVersion sourceSpecifier sourcePackage target path manifest section package specifier)
                                | None ->
                                    Some(Error [ $"{label} {Path.GetRelativePath(root, path)} declares {package} with a non-string specifier." ])))
                |> List.fold
                    (fun state item ->
                        match state, item with
                        | Ok values, Ok value -> Ok(values @ [ value ])
                        | Error errors, Error more -> Error(errors @ more)
                        | Error errors, Ok _ -> Error errors
                        | Ok _, Error errors -> Error errors)
                    (Ok []))
        |> List.fold
            (fun state item ->
                match state, item with
                | Ok values, Ok more -> Ok(values @ more)
                | Error errors, Error more -> Error(errors @ more)
                | Error errors, Ok _ -> Error errors
                | Ok _, Error errors -> Error errors)
            (Ok [])

    // ---- Foundations capability (CON-331) -----------------------------------

    /// The repository-relative foundations declaration Praxis verifies.
    [<Literal>]
    let FoundationsPath = ".echelon/foundations.json"

    /// Capability keys a version move leaves valid. Any other key (for example
    /// a `sourceCommit` or a release-artifact URL) names one release, and
    /// Conditor cannot prove its new value, so such a capability is refused.
    let private versionNeutralKeys = set [ "required"; "version"; "boundaryManifest" ]

    /// One digest line for a foundations edit (see FoundationsEdit.digestLine).
    let foundationsDigestLine kind edit = FoundationsEdit.digestLine kind edit

    [<Literal>]
    let private ReleaseArtifactKey = FoundationsEdit.ReleaseArtifactKey

    let private capabilityValuePattern (capability: string) (key: string) (value: string) =
        Regex(
            "(\"" + Regex.Escape capability + "\"\\s*:\\s*\\{[^{}]*?\"" + Regex.Escape key + "\"\\s*:\\s*\")"
            + Regex.Escape value
            + "(\")",
            RegexOptions.CultureInvariant
        )

    let private capabilityPattern (capability: string) (version: string) =
        capabilityValuePattern capability "version" version

    let private capabilityVersionIn (text: string) (capability: string) =
        try
            JsonNode.Parse text
            |> nodeObject
            |> Option.bind (fun root -> nodeObject root["capabilities"])
            |> Option.bind (fun capabilities -> nodeObject capabilities[capability])
            |> Option.map (fun entry -> entry, nodeString entry["version"])
        with :? JsonException ->
            None

    /// `text` with exactly one plain `version` value of `capability` moved
    /// from `fromVersion` to `toVersion`, or None when that edit is not a
    /// single, surgical replacement.
    let private replaceCapabilityValue (text: string) (capability: string) (key: string) (fromValue: string) (toValue: string) =
        match (capabilityValuePattern capability key fromValue).Matches text |> Seq.toList with
        | [ single ] ->
            Some(
                text.Substring(0, single.Index)
                + single.Groups[1].Value
                + toValue
                + single.Groups[2].Value
                + text.Substring(single.Index + single.Length)
            )
        | _ -> None

    let private replaceCapabilityVersion (text: string) (capability: string) (fromVersion: string) (toVersion: string) =
        replaceCapabilityValue text capability "version" fromVersion toVersion

    /// `text` with the capability's version and, when the edit carries one,
    /// its release asset moved from source to target: both single, surgical
    /// replacements, or None.
    let private movedText (text: string) (capability: string) (fromVersion: string) (toVersion: string) (releaseArtifact: (string * string) option) =
        replaceCapabilityVersion text capability fromVersion toVersion
        |> Option.bind (fun moved ->
            match releaseArtifact with
            | None -> Some moved
            | Some(source, target) -> replaceCapabilityValue moved capability ReleaseArtifactKey source target)

    /// The descriptor-proven release-asset move of `capability` from
    /// `fromVersion` to `toVersion`, given the URL the declaration records.
    /// The recorded URL must be Conditor's own for the source version, and
    /// the descriptor must name one for the target; anything else is refused.
    let private releaseArtifactMove (capability: string) (fromVersion: string) (toVersion: string) (declared: string option) =
        let artifacts =
            Registry.tryFind capability
            |> Option.map _.ReleaseArtifacts
            |> Option.defaultValue Map.empty

        match declared with
        | None ->
            Error $"capability '{capability}' declares {ReleaseArtifactKey} as something other than one URL; Conditor cannot prove its value for {toVersion}."
        | Some recorded ->
            match artifacts |> Map.tryFind fromVersion, artifacts |> Map.tryFind toVersion with
            | None, _ ->
                Error
                    $"capability '{capability}' declares {ReleaseArtifactKey}, but Conditor's descriptor names no release asset for {fromVersion}; Conditor cannot prove its value for {toVersion}."
            | Some source, _ when recorded <> source ->
                Error
                    $"capability '{capability}' declares {ReleaseArtifactKey} {recorded}, not Conditor's release asset for {fromVersion} ({source}); Conditor cannot prove its value for {toVersion}."
            | Some _, None ->
                Error
                    $"capability '{capability}' declares {ReleaseArtifactKey}, but Conditor's descriptor names no release asset for {toVersion}; Conditor cannot prove its value."
            | Some source, Some target -> Ok(source, target)

    /// The foundations edit that moves `capability` from `fromVersion` to
    /// `toVersion`, or None when the repository declares no such capability
    /// or already declares the target. A declaration of any other version, a
    /// capability that names one release by another key, or an edit Conditor
    /// cannot make surgically is refused.
    let foundationsEdit
        (label: string)
        (root: string)
        (capability: string)
        (fromVersion: string)
        (toVersion: string)
        : Result<FoundationsEdit option, string list> =
        let path = Path.Combine(root, FoundationsPath)

        if not (File.Exists path) then
            Ok None
        else
            let text = File.ReadAllText path
            let refuse (detail: string) = Error [ $"{label} {FoundationsPath} {detail}" ]

            match (try Some(JsonNode.Parse text) with :? JsonException -> None) with
            | None -> refuse "is not valid JSON."
            | Some _ ->
                match capabilityVersionIn text capability with
                | None -> Ok None
                | Some(_, Some declared) when declared = toVersion -> Ok None
                | Some(_, None) -> Ok None
                | Some(_, Some declared) when declared <> fromVersion ->
                    refuse
                        $"declares capability '{capability}' at {declared}, neither the source {fromVersion} nor the target {toVersion}; Conditor will not guess which pin is authoritative."
                | Some(entry, Some _) ->
                    let foreign =
                        entry
                        |> Seq.map (fun pair -> pair.Key)
                        |> Seq.filter (fun key -> not (versionNeutralKeys.Contains key) && key <> ReleaseArtifactKey)
                        |> Seq.sort
                        |> Seq.toList

                    let releaseArtifact =
                        if entry.ContainsKey ReleaseArtifactKey then
                            releaseArtifactMove capability fromVersion toVersion (nodeString entry[ReleaseArtifactKey])
                            |> Result.map Some
                        else
                            Ok None

                    match foreign, releaseArtifact with
                    | _ :: _, _ ->
                        let keys = String.concat ", " foreign

                        refuse
                            $"capability '{capability}' also declares {keys}, which name one release; Conditor cannot prove their values for {toVersion}."
                    | [], Error detail -> refuse detail
                    | [], Ok releaseArtifact ->
                        match movedText text capability fromVersion toVersion releaseArtifact with
                        | Some updated ->
                            // The edit must change exactly the capability's
                            // version (and its proven release asset) and
                            // nothing else.
                            let expected = JsonNode.Parse text

                            match expected with
                            | :? JsonObject as expectedRoot ->
                                match nodeObject expectedRoot["capabilities"] |> Option.bind (fun caps -> nodeObject caps[capability]) with
                                | Some expectedEntry ->
                                    expectedEntry["version"] <- JsonValue.Create toVersion

                                    releaseArtifact
                                    |> Option.iter (fun (_, target) -> expectedEntry[ReleaseArtifactKey] <- JsonValue.Create target)

                                    let actual = JsonNode.Parse updated

                                    if JsonNode.DeepEquals(expected, actual) then
                                        Ok(
                                            Some
                                                { Path = path
                                                  Sha256 = sha256Bytes (File.ReadAllBytes path)
                                                  Capability = capability
                                                  FromVersion = fromVersion
                                                  ToVersion = toVersion
                                                  ReleaseArtifact = releaseArtifact }
                                        )
                                    else
                                        refuse $"cannot be edited surgically for capability '{capability}'."
                                | None -> refuse $"cannot be edited surgically for capability '{capability}'."
                            | _ -> refuse "is not a JSON object."
                        | None -> refuse $"cannot be edited surgically for capability '{capability}' (its version is not a single plain value)."

    /// The capability version a repository's foundations declaration names,
    /// when it declares one.
    let foundationsVersion (root: string) (capability: string) =
        let path = Path.Combine(root, FoundationsPath)

        if File.Exists path then
            capabilityVersionIn (File.ReadAllText path) capability |> Option.bind snd
        else
            None

    // ---- Source authority ----------------------------------------------------

    /// The source release as the repository's recorded Registry authority
    /// selects it, when the repository has one. Without recorded authority the
    /// source is the lock-verified declaration of a Conditor-qualified version.
    let private sourceSelection target (manifest: ProjectManifest) (id: string) (fromVersion: string) =
        match manifest.RegistryAuthority with
        | None -> Ok None
        | Some authority ->
            let path = Path.Combine(Path.GetFullPath target, authority.Path)

            if not (File.Exists path) then
                Error [ $"Recorded Registry authority is missing: {authority.Path}." ]
            elif sha256File path <> authority.Sha256 then
                Error [ $"Recorded Registry authority {authority.Path} does not match its recorded digest sha256:{authority.Sha256}." ]
            else
                match releaseIn path id with
                | Error errors -> Error errors
                | Ok release when release.Version <> fromVersion ->
                    Error
                        [ $"Recorded Registry authority selects '{id}'@{release.Version}, but conditor.json declares {fromVersion}." ]
                | Ok release -> Ok(Some release)

    // ---- Planning -------------------------------------------------------------

    /// How `version` is qualified for `id`: exactly, or under a verified
    /// attestation that `setPath` carries for exactly that version, inside the
    /// descriptor's qualifiedRange. With no Registry set to carry an
    /// attestation (`None`), only exact qualification applies: option D is
    /// gated on signatures in its entirety, for sources as well as targets
    /// (CON-346). A denied version is never qualified (CON-345).
    let private qualify
        (trust: TrustedKey list)
        (setPath: string option)
        (id: string)
        (qualified: Set<string>)
        (version: string)
        : Result<string, string> =
        let attested = Registry.attestedQualification id

        match attested with
        | Some(_, denied) when denied.Contains version -> Error $"version {version} is denied by this Conditor build."
        | _ when qualified.Contains version -> Ok "exact"
        | None -> Error $"version {version} is not qualified by this Conditor build."
        | Some(range, _) ->
            let inRange =
                Option.map2 VersionRange.contains (VersionRange.tryParse range) (SemanticVersion.tryParse version)
                |> Option.defaultValue false

            if not inRange then
                Error $"version {version} is not qualified by this Conditor build and is outside its qualified range {range}."
            else
                match setPath with
                | None ->
                    Error
                        $"version {version} is not qualified by this Conditor build, and no digest-verified Registry set attests it; Conditor never relies on an unsigned contract claim (CON-346)."
                | Some path ->
                    match attestationIn trust path id version with
                    | Attested(keyId, contracts) when contracts |> List.contains ReleaseAttestation.WebPackageBindingContract ->
                        Ok $"attested:{range}:{keyId}"
                    | Attested(keyId, _) ->
                        Error
                            $"version {version} is not qualified by this Conditor build, and its attestation under key '{keyId}' does not claim {ReleaseAttestation.WebPackageBindingContract}."
                    | NotAttested reason ->
                        Error
                            $"version {version} is not qualified by this Conditor build, and {reason}; Conditor never relies on an unsigned contract claim (CON-346)."

    /// The repository's recorded Registry authority, when its bytes still
    /// match the recorded digest: the set the repository was last applied
    /// from, which is the only set that can attest a source version.
    let private recordedAuthority (target: string) (manifest: ProjectManifest) =
        manifest.RegistryAuthority
        |> Option.bind (fun authority ->
            let path = Path.Combine(Path.GetFullPath target, authority.Path)

            if File.Exists path && sha256File path = authority.Sha256 then Some path else None)

    let private planWith
        (trust: TrustedKey list)
        (optIn: bool)
        (target: string)
        (manifest: ProjectManifest)
        (request: ComponentRequest)
        (fromVersion: string)
        (targetSetPath: string)
        : Result<WebPackageTransition, string list> =
        let root = Path.GetFullPath target

        match releaseIn targetSetPath request.Id with
        | Error errors -> Error errors
        | Ok release ->
            let label = prefix request.Id fromVersion release.Version

            match Registry.tryFind request.Id, Registry.qualifiedVersions request.Id with
            | None, _
            | _, None -> Error [ $"{label} Conditor has no descriptor for this component." ]
            | Some definition, Some qualified ->
                let targetQualification = qualify trust (Some targetSetPath) request.Id qualified release.Version

                let descriptorProblems =
                    [ if definition.Distribution <> NpmPackage || definition.ApplicationBinding <> Some NpmDependency then
                          yield $"{label} Conditor's descriptor does not declare an npm application binding."
                      match qualify trust (recordedAuthority target manifest) request.Id qualified fromVersion with
                      | Error reason -> yield $"{label} source {reason}"
                      | Ok _ -> ()
                      match targetQualification with
                      | Error reason -> yield $"{label} target {reason}"
                      | Ok _ -> ()
                      let expected = ComponentDefinition.packageFor release.Version definition

                      if expected <> release.Package then
                          yield
                              $"{label} Registry names package {release.Package}, but Conditor binds {request.Id}@{release.Version} as {expected}." ]

                if not descriptorProblems.IsEmpty then
                    Error descriptorProblems
                else
                    let sourcePackage = ComponentDefinition.packageFor fromVersion definition

                    // An opt-in's source was never governed by a Registry
                    // authority: its pins and lockfile are the only proof, so
                    // they must name exactly the declared release (CON-332).
                    let source =
                        if optIn then Ok None else sourceSelection target manifest request.Id fromVersion

                    source
                    |> Result.bind (fun source ->
                        match source with
                        | Some selected when selected.Package <> sourcePackage ->
                            Error
                                [ $"{label} recorded authority names source package {selected.Package}, but Conditor binds {request.Id}@{fromVersion} as {sourcePackage}." ]
                        | _ -> Ok(source |> Option.map _.Specifier))
                    |> Result.bind (fun sourceSpecifier ->
                        observe label root fromVersion sourceSpecifier sourcePackage release)
                    |> Result.bind (fun bindings ->
                        if request.Required && manifest.Scaffold.IsNone && bindings.IsEmpty then
                            // CON-333: an observed package.json is an explicit
                            // binding target; with none, Conditor would have to
                            // guess one (CON-023).
                            Error
                                [ $"{label} the component is required, the manifest declares no scaffold, and no package.json declares it; Conditor cannot plan or verify a required application dependency without an explicit binding target." ]
                        elif optIn && bindings.IsEmpty then
                            Error
                                [ $"{label} declaring it at {fromVersion} needs a package.json pin of exactly that release, but no package.json declares {sourcePackage}; declare it at the version the target set selects ({release.Version}) instead." ]
                        else
                            foundationsEdit label root request.Id fromVersion release.Version
                            |> Result.map (fun foundations ->
                                { Id = request.Id
                                  FromVersion = fromVersion
                                  SourcePackage = sourcePackage
                                  Target = release
                                  Bindings = bindings
                                  Foundations = foundations
                                  OptIn = optIn
                                  Qualification = targetQualification |> Result.defaultValue "exact"
                                  Boundaries = WebPackageBoundary.crossed request.Id fromVersion release.Version }))

    /// Plans the move of a declared web-package binding to the target set's
    /// selection.
    let planTrusting trust target manifest request fromVersion targetSetPath =
        planWith trust false target manifest request fromVersion targetSetPath

    let plan target manifest request fromVersion targetSetPath =
        planTrusting ReleaseAttestation.embedded.Value target manifest request fromVersion targetSetPath

    /// Plans declaring a web package the repository already consumes
    /// (CON-332) at `declaredVersion` and moving it to the target set's
    /// selection, under one authorization.
    let planOptInTrusting trust target manifest request declaredVersion targetSetPath =
        planWith trust true target manifest request declaredVersion targetSetPath

    let planOptIn target manifest request declaredVersion targetSetPath =
        planOptInTrusting ReleaseAttestation.embedded.Value target manifest request declaredVersion targetSetPath

    /// Proves that declaring a web package at exactly the version the target
    /// set selects records what the repository already pins: every
    /// package.json declaration is that release's exact pin, locked at that
    /// version, and any foundations capability names it.
    let verifyDeclaredAtTargetTrusting
        (trust: TrustedKey list)
        (target: string)
        (request: ComponentRequest)
        (version: string)
        (targetSetPath: string)
        : Result<unit, string list> =
        let root = Path.GetFullPath target
        let label = $"'{request.Id}' declared at {version} web-package binding:"

        match releaseIn targetSetPath request.Id with
        | Error errors -> Error errors
        | Ok release when release.Version <> version ->
            Error [ $"{label} the target set selects {release.Version}, not {version}." ]
        | Ok release ->
            match Registry.tryFind request.Id, Registry.qualifiedVersions request.Id with
            | Some definition, Some qualified when
                (qualify trust (Some targetSetPath) request.Id qualified version |> Result.isOk)
                && ComponentDefinition.packageFor version definition = release.Package ->
                let bindingProblems =
                    packageJsonFiles root
                    |> List.collect (fun path ->
                        let shown = Path.GetRelativePath(root, path).Replace('\\', '/')

                        match parseObject path with
                        | None -> [ $"{label} {shown} is not a valid JSON object." ]
                        | Some manifest ->
                            DependencySection.all
                            |> List.collect (fun section ->
                                match nodeObject manifest[DependencySection.jsonName section] |> Option.bind (fun values -> nodeString values[release.Package]) with
                                | None -> []
                                | Some specifier when specifier <> release.Specifier ->
                                    [ $"{label} {shown} declares {release.Package}@\"{specifier}\", not the exact pin {release.Specifier}." ]
                                | Some _ ->
                                    let directory = Path.GetDirectoryName path |> Option.ofObj |> Option.defaultValue root

                                    match nearestLocks root directory with
                                    | [ lockPath, "npm" ] ->
                                        match lockEntry lockPath directory release.Package |> Option.bind (fun entry -> nodeString entry["version"]) with
                                        | Some locked when locked = version -> []
                                        | locked ->
                                            let shownLock = locked |> Option.defaultValue "<absent>"
                                            [ $"{label} {shown} is locked at {shownLock}, not {version}." ]
                                    | _ -> [ $"{label} {shown} has no single npm lockfile proving its resolution." ]))

                let foundationsProblems =
                    match foundationsVersion root request.Id with
                    | Some declared when declared <> version ->
                        [ $"{label} {FoundationsPath} declares capability '{request.Id}' at {declared}, not {version}." ]
                    | _ -> []

                match bindingProblems @ foundationsProblems with
                | [] -> Ok()
                | problems -> Error problems
            | _ -> Error [ $"{label} {version} is not a version this Conditor build qualifies as {release.Package}." ]

    // ---- Execution ------------------------------------------------------------

    /// The Registry package artifact, from the artifact mirror when present,
    /// otherwise downloaded unless the context is offline.
    let fetchArtifact (ctx: WorkstationContext) (release: WebPackageRelease) : Result<byte array, string> =
        let mirrored =
            ctx.ArtifactMirror
            |> Option.map (fun mirror -> Path.Combine(mirror, release.ArtifactName))
            |> Option.filter File.Exists

        match mirrored with
        | Some path -> Ok(File.ReadAllBytes path)
        | None when ctx.Offline ->
            Error $"{release.ArtifactName} is not in the artifact mirror and the current upgrade is offline."
        | None ->
            try
                use client = new HttpClient()
                Ok(HttpRetry.getBytes client release.DownloadUrl)
            with ex ->
                Error $"Unable to download {release.DownloadUrl}: {ex.Message}"

    let private verifyResult (transition: WebPackageTransition) (expectedIntegrity: string) (binding: WebPackageBinding) =
        let target = transition.Target
        let shown = binding.PackageJsonPath

        let declared =
            parseObject binding.PackageJsonPath
            |> Option.bind (fun manifest -> nodeObject manifest[DependencySection.jsonName binding.Section])

        let pinned = declared |> Option.bind (fun section -> nodeString section[target.Package])

        let staleSource =
            transition.SourcePackage <> target.Package
            && (parseObject binding.PackageJsonPath
                |> Option.exists (fun manifest ->
                    DependencySection.all
                    |> List.exists (fun section ->
                        nodeObject manifest[DependencySection.jsonName section]
                        |> Option.exists (fun values -> values.ContainsKey transition.SourcePackage))))

        let locked = lockEntry binding.LockPath binding.ProjectDirectory target.Package

        [ if pinned <> Some target.Specifier then
              yield $"{shown} does not pin {target.Package}@{target.Specifier} after the package manager ran."
          if staleSource then
              yield $"{shown} still declares the retired package {transition.SourcePackage}."
          match locked with
          | None -> yield $"{binding.LockPath} does not record {target.Package} after the package manager ran."
          | Some entry ->
              if nodeString entry["version"] <> Some target.Version then
                  yield $"{binding.LockPath} does not lock {target.Package} at {target.Version}."

              if nodeString entry["integrity"] <> Some expectedIntegrity then
                  yield
                      $"{binding.LockPath} integrity for {target.Package} does not match the Registry package artifact {target.ArtifactName} (sha256:{target.ArtifactSha256})."

              if target.Mechanism = GitHubReleaseAsset && nodeString entry["resolved"] <> Some target.Specifier then
                  yield $"{binding.LockPath} does not resolve {target.Package} to the Registry release asset." ]

    let private runSteps run (transition: WebPackageTransition) =
        let label = prefix transition.Id transition.FromVersion transition.Target.Version

        WebPackageTransition.steps transition
        |> List.fold
            (fun state (directory, arguments) ->
                state
                |> Result.bind (fun () ->
                    let result: ProcessResult = run directory "npm" arguments

                    if result.ExitCode = 0 then
                        Ok()
                    else
                        let rendered = String.concat " " arguments

                        Error(
                            [ $"{label} 'npm {rendered}' exited {result.ExitCode} in {directory}."
                              result.StandardOutput.Trim()
                              result.StandardError.Trim() ]
                            |> List.filter (String.IsNullOrWhiteSpace >> not)
                        )))
            (Ok())

    let private verifiedArtifact fetch (transition: WebPackageTransition) =
        let target = transition.Target
        let label = prefix transition.Id transition.FromVersion target.Version

        match fetch target with
        | Error error -> Error [ $"{label} {error}" ]
        | Ok bytes when sha256Bytes bytes <> target.ArtifactSha256 ->
            Error
                [ $"{label} package artifact {target.ArtifactName} has sha256:{sha256Bytes bytes}, not the Registry-selected sha256:{target.ArtifactSha256}." ]
        | Ok bytes -> Ok(transition, integrityOf bytes)

    /// Moves one foundations capability version in place (the plan proved the
    /// edit surgical) and checks the post-condition. Two transitions may edit
    /// the same file, so the edit is recomputed from the file's current text.
    ///
    /// A component's own lifecycle may already have moved its capability (the
    /// Praxis upgrade moves `praxis`): a capability already declared at exactly
    /// the target as one plain value is verified, not moved again and not
    /// refused (CON-357).
    let applyFoundations (edit: FoundationsEdit) : Result<unit, string> =
        let text = File.ReadAllText edit.Path
        let targetArtifact = edit.ReleaseArtifact |> Option.map (fun (_, target) -> target, target)

        let atTarget (moved: string) =
            match capabilityVersionIn moved edit.Capability with
            | Some(entry, Some version) when version = edit.ToVersion ->
                match edit.ReleaseArtifact with
                | None -> true
                | Some(_, target) -> nodeString entry[ReleaseArtifactKey] = Some target
            | _ -> false

        match movedText text edit.Capability edit.FromVersion edit.ToVersion edit.ReleaseArtifact with
        | None when
            edit.FromVersion <> edit.ToVersion
            && (movedText text edit.Capability edit.ToVersion edit.ToVersion targetArtifact).IsSome
            && atTarget text
            ->
            Ok()
        | None -> Error $"{FoundationsPath} no longer declares capability '{edit.Capability}' at {edit.FromVersion} as one plain value."
        | Some updated ->
            File.WriteAllText(edit.Path, updated)

            if atTarget (File.ReadAllText edit.Path) then
                Ok()
            else
                Error $"{FoundationsPath} does not declare capability '{edit.Capability}' at {edit.ToVersion} after the edit."

    /// Apply every planned web-package transition through npm as one unit.
    /// Every Registry package artifact is fetched and digest-checked before
    /// anything changes; package.json and lockfiles are restored byte-for-byte
    /// if any npm step or any post-condition fails.
    let executeAll
        (fetch: WebPackageRelease -> Result<byte array, string>)
        (run: string -> string -> string list -> ProcessResult)
        (transitions: WebPackageTransition list)
        : Result<unit, string list> =
        let bound =
            transitions
            |> List.filter (fun transition -> not transition.Bindings.IsEmpty || transition.Foundations.IsSome)

        let artifacts =
            bound
            |> List.map (fun transition ->
                if transition.Bindings.IsEmpty then Ok(transition, String.Empty) else verifiedArtifact fetch transition)
            |> List.fold
                (fun state item ->
                    match state, item with
                    | Ok values, Ok value -> Ok(values @ [ value ])
                    | Error errors, Error more -> Error(errors @ more)
                    | Error errors, Ok _ -> Error errors
                    | Ok _, Error errors -> Error errors)
                (Ok [])

        match artifacts with
        | Error errors -> Error(errors @ [ "No package.json or lockfile was changed." ])
        | Ok [] -> Ok()
        | Ok verified ->
            let backups =
                bound
                |> List.collect (fun transition -> transition.Bindings)
                |> List.collect (fun binding -> [ binding.PackageJsonPath; binding.LockPath ])
                |> List.append (bound |> List.choose (fun transition -> transition.Foundations |> Option.map _.Path))
                |> List.distinct
                |> List.map (fun path -> path, File.ReadAllBytes path)

            let restore errors =
                backups |> List.iter (fun (path: string, content: byte array) -> File.WriteAllBytes(path, content))

                Error(
                    errors
                    @ [ "Every package.json and lockfile was restored byte-for-byte; run 'npm ci' to realign node_modules." ]
                )

            let applied =
                verified
                |> List.fold
                    (fun state (transition, expectedIntegrity) ->
                        state
                        |> Result.bind (fun () -> runSteps run transition)
                        |> Result.bind (fun () ->
                            let label = prefix transition.Id transition.FromVersion transition.Target.Version

                            match
                                transition.Bindings
                                |> List.collect (verifyResult transition expectedIntegrity)
                                |> List.distinct
                            with
                            | [] -> Ok()
                            | problems -> Error(problems |> List.map (fun problem -> $"{label} {problem}")))
                        |> Result.bind (fun () ->
                            let label = prefix transition.Id transition.FromVersion transition.Target.Version

                            match transition.Foundations with
                            | None -> Ok()
                            | Some edit -> applyFoundations edit |> Result.mapError (fun problem -> [ $"{label} {problem}" ])))
                    (Ok())

            match applied with
            | Ok() -> Ok()
            | Error errors -> restore errors

    let verifyDeclaredAtTarget target request version targetSetPath =
        verifyDeclaredAtTargetTrusting ReleaseAttestation.embedded.Value target request version targetSetPath
