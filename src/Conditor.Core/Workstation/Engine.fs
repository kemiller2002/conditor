namespace Conditor.Core.Workstation

open System
open System.Formats.Tar
open System.IO
open System.IO.Compression
open System.Net.Http
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Text.Json.Nodes
open Conditor.Core

/// What a plan step does to the host (CON-181).
[<RequireQualifiedAccess>]
type StepOperation =
    | Create
    | Modify
    | Download
    | AdoptReuse
    | ExternalTrust

[<RequireQualifiedAccess>]
module StepOperation =
    let toWire o =
        match o with
        | StepOperation.Create -> "CREATE"
        | StepOperation.Modify -> "MODIFY"
        | StepOperation.Download -> "DOWNLOAD"
        | StepOperation.AdoptReuse -> "ADOPT/REUSE"
        | StepOperation.ExternalTrust -> "EXTERNAL TRUST"

/// A typed expected receipt (CON-140; Ordo ORD-EXEC-100/101).
[<RequireQualifiedAccess>]
type Expected =
    | FileSha256 of path: string * sha256: string
    | DirectoryWithFile of path: string * file: string
    | CommandReports of executable: string * arguments: string list * contains: string
    /// The executable emits a JSON identity whose properties (matched
    /// case-insensitively) equal these Registry facts exactly.
    | IdentityReports of executable: string * arguments: string list * identity: (string * string) list
    | ManagedBlock of file: string * block: string
    | PrerequisitePresent of id: string

[<RequireQualifiedAccess>]
module Expected =
    let describe e =
        match e with
        | Expected.FileSha256(p, sha) -> $"file {p} has sha256:{sha}"
        | Expected.DirectoryWithFile(p, f) -> $"directory {p} contains {f}"
        | Expected.CommandReports(exe, args, contains) ->
            let joined = String.concat " " args
            $"`{exe} {joined}` exits 0 and reports {contains}"
        | Expected.IdentityReports(exe, args, identity) ->
            let joined = String.concat " " args
            let facts = identity |> List.map (fun (k, v) -> $"{k}={v}") |> String.concat ", "
            $"`{exe} {joined}` exits 0 and reports identity {facts}"
        | Expected.ManagedBlock(f, b) -> $"{f} holds exactly one current conditor:{b} block"
        | Expected.PrerequisitePresent id -> $"{id} is present and adopted, never modified"

[<RequireQualifiedAccess>]
type Outcome =
    | Match
    | Mismatch
    | Indeterminate

[<RequireQualifiedAccess>]
module Outcome =
    let toWire o =
        match o with
        | Outcome.Match -> "match"
        | Outcome.Mismatch -> "mismatch"
        | Outcome.Indeterminate -> "indeterminate"

    let fromWire raw =
        match raw with
        | "match" -> Some Outcome.Match
        | "mismatch" -> Some Outcome.Mismatch
        | "indeterminate" -> Some Outcome.Indeterminate
        | _ -> None

/// A trust class for an external artifact (CON-182).
[<RequireQualifiedAccess>]
type Trust =
    | IntegrityVerified
    | TransportOnly
    | Unknown

type PlanStep =
    { Id: string
      Sequence: int
      Operation: StepOperation
      Component: string option
      /// Resource shown to the operator, relative to the workstation home
      /// (`~/...`), so a plan never leaks an absolute path.
      Resource: string
      /// Artifact identity for downloads: URL and pinned digest.
      Artifact: (string * string) option
      Trust: Trust
      Command: string option
      Expected: Expected
      Ownership: Ownership
      RequiresAuthorization: bool
      DependsOn: string list
      Reversible: bool }

type WorkstationPlan =
    { Profile: WorkstationProfile
      RuntimeIdentifier: string
      Prerequisites: (Prerequisite * PrerequisiteState) list
      Steps: PlanStep list
      Refusals: string list
      Digest: string }

/// Where the workstation's Conditor-owned state lives. `Home` is the user
/// home to act on (a temporary directory in rehearsals).
type WorkstationContext =
    { Home: string
      /// A local mirror of release assets (`<dir>/<asset-name>`), used
      /// instead of downloading when present (offline rehearsals, tests).
      ArtifactMirror: string option
      /// Refuse all network artifact fallback. Every required release asset
      /// must be present in ArtifactMirror when true.
      Offline: bool
      /// A Praxis executable that supports `installation register`, used to
      /// register installations when Project Administration is configured.
      Praxis: string option
      /// The explicit logical workstation identity for registration.
      TargetId: string option }

module WorkstationPaths =
    let conditorDir (ctx: WorkstationContext) = Path.Combine(ctx.Home, ".conditor", "workstation")
    let ledger ctx = Path.Combine(conditorDir ctx, "ledger.jsonl")
    let cache (ctx: WorkstationContext) = Path.Combine(ctx.Home, ".conditor", "cache")
    let installRoot (ctx: WorkstationContext) = Path.Combine(ctx.Home, ".local", "share", "echelon")
    let binDir (ctx: WorkstationContext) = Path.Combine(ctx.Home, ".local", "bin")
    let shellProfile (ctx: WorkstationContext) = Path.Combine(ctx.Home, ".profile")

    let display (ctx: WorkstationContext) (path: string) =
        let rel = Path.GetRelativePath(ctx.Home, path).Replace('\\', '/')
        if rel.StartsWith("..", StringComparison.Ordinal) then rel else "~/" + rel

    let resolve (ctx: WorkstationContext) (display: string) =
        if display.StartsWith("~/", StringComparison.Ordinal) then Path.Combine(ctx.Home, display.Substring 2) else display

/// The durable, append-only workstation ledger (CON-190..198).
module Ledger =
    let private options = JsonSerializerOptions(WriteIndented = false)

    let append (ctx: WorkstationContext) (fields: (string * string) list) =
        let node = JsonObject()
        fields |> List.iter (fun (k, v) -> node[k] <- JsonValue.Create v)
        node["at"] <- JsonValue.Create(DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"))
        let path = WorkstationPaths.ledger ctx
        Directory.CreateDirectory(Path.GetDirectoryName path |> Option.ofObj |> Option.defaultValue ".") |> ignore
        File.AppendAllText(path, node.ToJsonString options + "\n")

    let read (ctx: WorkstationContext) : Map<string, string> list =
        let path = WorkstationPaths.ledger ctx

        if not (File.Exists path) then
            []
        else
            File.ReadAllLines path
            |> Array.filter (fun l -> l.Trim().Length > 0)
            |> Array.choose (fun l ->
                match JsonNode.Parse l with
                | :? JsonObject as o ->
                    o
                    |> Seq.choose (fun kv ->
                        match kv.Value with
                        | :? JsonValue as v ->
                            match v.TryGetValue<string>() with
                            | true, s -> s |> Option.ofObj |> Option.map (fun text -> kv.Key, text)
                            | _ -> None
                        | _ -> None)
                    |> Map.ofSeq
                    |> Some
                | _ -> None)
            |> Array.toList

    let private get key (entry: Map<string, string>) = entry |> Map.tryFind key

    /// The latest status of each step: its last observation, reconciliation,
    /// or an attempt with no observation (an unknown effect).
    let stepStatus (entries: Map<string, string> list) (stepId: string) =
        entries
        |> List.filter (fun e -> get "step" e = Some stepId && List.contains (get "entry" e |> Option.defaultValue "") [ "started"; "observed"; "reconciled"; "rolled-back" ])
        |> List.tryLast
        |> Option.map (fun e ->
            match get "entry" e with
            | Some "started" -> "unknown"
            | Some "observed" -> get "outcome" e |> Option.defaultValue "indeterminate"
            | Some "reconciled" -> "reconciled-" + (get "finding" e |> Option.defaultValue "unknown")
            | Some "rolled-back" -> "rolled-back"
            | _ -> "unknown")

    /// Resources Conditor recorded ownership for, with the latest record
    /// per resource.
    let ownership (entries: Map<string, string> list) =
        entries
        |> List.filter (fun e -> get "entry" e = Some "ownership")
        |> List.groupBy (fun e -> get "resource" e |> Option.defaultValue "")
        |> List.map (fun (resource, es) -> resource, List.last es)
        |> List.filter (fun (resource, e) -> resource <> "" && get "state" e <> Some "released")

module Engine =
    let private sha256File (path: string) =
        use stream = File.OpenRead path
        Convert.ToHexString(SHA256.HashData stream).ToLowerInvariant()

    let private sha256Text (text: string) =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes text)).ToLowerInvariant()

    let blockBegin id = $"# >>> conditor:{id} >>>"
    let blockEnd id = $"# <<< conditor:{id} <<<"

    let private pathBlockId = "workstation-path"

    let private pathBlock (ctx: WorkstationContext) =
        let bin = WorkstationPaths.display ctx (WorkstationPaths.binDir ctx)
        let shellBin = "$HOME/" + bin.Substring 2
        String.concat "\n" [ blockBegin pathBlockId; $"case \":$PATH:\" in *\":{shellBin}:\"*) ;; *) PATH=\"{shellBin}:$PATH\" ;; esac"; "export PATH"; blockEnd pathBlockId ]

    // ------------------------------------------------------------ discovery

    let private parseVersion (text: string) =
        text.Split([| ' '; '\n'; '\r'; '\t' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.tryFind (fun token -> token.Length > 0 && Char.IsAsciiDigit token[0] && token.Contains '.')
        |> Option.map (fun token -> token.TrimEnd('.', ','))

    let private versionAtLeast (minimum: string) (actual: string) =
        let parts (v: string) =
            v.Split('.') |> Array.truncate 3 |> Array.map (fun p -> p |> Seq.takeWhile Char.IsAsciiDigit |> Seq.toArray |> String |> fun s -> if s = "" then 0 else int s)

        compare (parts actual |> Array.toList) (parts minimum |> Array.toList) >= 0

    /// A tool that reports its version on stdout (optionally prefixed with "v", as node does); Conditor does not
    /// install it, so a missing or too old tool is external-only with the host-side remedy.
    let private versionedTool (probe: string -> string list -> ProcessResult) (p: Prerequisite) (exe: string) (args: string list) (remedy: string) =
        let r = probe exe args
        let version = parseVersion (r.StandardOutput.Replace(" v", " ").TrimStart('v'))

        match r.ExitCode, version with
        | 0, Some v when p.MinimumVersion |> Option.forall (fun m -> versionAtLeast m v) -> PrerequisiteState.Satisfied v
        | 0, Some v -> PrerequisiteState.ExternalOnly $"{exe} {v} is older than {p.MinimumVersion |> Option.defaultValue String.Empty}; {remedy}"
        | 0, None -> PrerequisiteState.Unknown $"{exe} reported no version"
        | _ -> PrerequisiteState.ExternalOnly $"{exe} is not installed; {remedy}"

    /// A .NET SDK workload (e.g. "dotnet-workload:wasm-tools", which the .NET WebAssembly build needs for native
    /// relinking): satisfied when `dotnet workload list` names it; its manifest version is reported.
    let private dotnetWorkload (probe: string -> string list -> ProcessResult) (workload: string) =
        let r = probe "dotnet" [ "workload"; "list" ]

        let row =
            r.StandardOutput.Split('\n')
            |> Array.map (fun line -> line.Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries))
            |> Array.tryFind (fun cells -> cells.Length >= 2 && cells[0] = workload)

        match r.ExitCode, row with
        | 0, Some cells -> PrerequisiteState.Satisfied cells[1]
        | 0, None -> PrerequisiteState.ExternalOnly $"the .NET workload {workload} is not installed (run: dotnet workload install {workload})"
        | _ -> PrerequisiteState.ExternalOnly $"the .NET SDK is not installed, so the workload {workload} cannot be checked"

    /// Classify each prerequisite without mutating the host (CON-170..175).
    /// `probe` runs a command and returns its result; injected for tests.
    let discover (probe: string -> string list -> ProcessResult) (prerequisites: Prerequisite list) =
        prerequisites
        |> List.map (fun p ->
            let state =
                match p.Id with
                | "git" ->
                    let r = probe "git" [ "--version" ]

                    match r.ExitCode, parseVersion r.StandardOutput with
                    | 0, Some v when p.MinimumVersion |> Option.forall (fun m -> versionAtLeast m v) -> PrerequisiteState.Satisfied v
                    | 0, Some v -> PrerequisiteState.ExternalOnly $"git {v} is older than {p.MinimumVersion |> Option.defaultValue String.Empty}; upgrade it with the host package manager"
                    | 0, None -> PrerequisiteState.Unknown "git reported no version"
                    | _ -> PrerequisiteState.ExternalOnly "git is not installed; install it with the host package manager"
                | "gh" ->
                    let installed = probe "gh" [ "--version" ]

                    if installed.ExitCode <> 0 then
                        PrerequisiteState.ExternalOnly "GitHub CLI is not installed"
                    else
                        // Authentication is checked separately and never persisted.
                        let auth = probe "gh" [ "auth"; "status" ]
                        let version = parseVersion installed.StandardOutput |> Option.defaultValue "unknown"

                        if auth.ExitCode = 0 then PrerequisiteState.Satisfied version
                        else PrerequisiteState.ExternalOnly $"GitHub CLI {version} is installed but not authenticated (run gh auth login)"
                | "dotnet" -> versionedTool probe p "dotnet" [ "--version" ] "install the .NET SDK (https://dot.net) or put it on PATH"
                | "node" -> versionedTool probe p "node" [ "--version" ] "install Node.js or put it on PATH"
                | workload when workload.StartsWith("dotnet-workload:", StringComparison.Ordinal) ->
                    dotnetWorkload probe (workload.Substring "dotnet-workload:".Length)
                | other -> PrerequisiteState.Unknown $"no discovery rule for '{other}'"

            p, state)

    // -------------------------------------------------------------- planning

    /// The Registry identity a lifecycle-contract executable must report.
    let lifecycleIdentity (c: ProfileComponent) (lifecycle: RepositoryLifecycle) =
        [ "systemId", c.Id
          "repository", c.Repository
          "executable", c.Executable
          "releaseVersion", c.Version
          "sourceCommit", lifecycle.SourceCommit ]

    /// What proves an installed executable is the selected release.
    let installedReceipt (executable: string) (c: ProfileComponent) =
        match c.Lifecycle with
        | Some lifecycle -> Expected.IdentityReports(executable, c.VersionProbe, lifecycleIdentity c lifecycle)
        | None -> Expected.CommandReports(executable, c.VersionProbe, c.Version)

    let private releaseUrl (c: ProfileComponent) (asset: ReleaseAsset) =
        $"https://github.com/{c.Repository}/releases/download/{c.Tag}/{asset.Name}"

    /// Build the complete, deterministic effect plan before any mutation
    /// (CON-180..186). The digest scopes authorization to exactly these
    /// disclosed effects.
    let plan (ctx: WorkstationContext) (profile: WorkstationProfile) (rid: string) (prerequisites: (Prerequisite * PrerequisiteState) list) (selectedOptional: string list) : WorkstationPlan =
        let ownedByLedger =
            Ledger.read ctx |> Ledger.ownership |> List.map fst |> Set.ofList

        let prerequisiteSteps =
            prerequisites
            |> List.mapi (fun i (p, state) ->
                { Id = $"prerequisite-{p.Id}"
                  Sequence = i + 1
                  Operation = StepOperation.AdoptReuse
                  Component = None
                  Resource = p.Id
                  Artifact = None
                  Trust = Trust.Unknown
                  Command = None
                  Expected = Expected.PrerequisitePresent p.Id
                  Ownership = Ownership.Adopted
                  RequiresAuthorization = false
                  DependsOn = []
                  Reversible = false })
            |> List.filter (fun s ->
                prerequisites
                |> List.exists (fun (p, st) -> $"prerequisite-{p.Id}" = s.Id && (match st with PrerequisiteState.Satisfied _ -> true | _ -> false)))

        let componentSteps =
            profile.Components
            |> List.collect (fun c ->
                match c.Assets |> Map.tryFind rid with
                | None -> []
                | Some asset ->
                    let cached = Path.Combine(WorkstationPaths.cache ctx, c.Id, c.Version, asset.Name)
                    let installDir = Path.Combine(WorkstationPaths.installRoot ctx, c.Id, c.Version)
                    let shim = Path.Combine(WorkstationPaths.binDir ctx, c.Executable)
                    let display = WorkstationPaths.display ctx
                    let owned path = if ownedByLedger.Contains(display path) || not (File.Exists path || Directory.Exists path) then Ownership.ConditorCreated else Ownership.UserOwned

                    [ { Id = $"{c.Id}-download"
                        Sequence = 0
                        Operation = StepOperation.Download
                        Component = Some c.Id
                        Resource = display cached
                        Artifact = Some(releaseUrl c asset, "sha256:" + asset.Sha256)
                        Trust = Trust.IntegrityVerified
                        Command = None
                        Expected = Expected.FileSha256(display cached, asset.Sha256)
                        Ownership = owned cached
                        RequiresAuthorization = true
                        DependsOn = []
                        Reversible = true }
                      { Id = $"{c.Id}-extract"
                        Sequence = 0
                        Operation = StepOperation.Create
                        Component = Some c.Id
                        Resource = display installDir
                        Artifact = None
                        Trust = Trust.IntegrityVerified
                        Command = None
                        Expected = Expected.DirectoryWithFile(display installDir, c.Executable)
                        Ownership = owned installDir
                        RequiresAuthorization = true
                        DependsOn = [ $"{c.Id}-download" ]
                        Reversible = true }
                      { Id = $"{c.Id}-shim"
                        Sequence = 0
                        Operation = StepOperation.Create
                        Component = Some c.Id
                        Resource = display shim
                        Artifact = None
                        Trust = Trust.IntegrityVerified
                        Command = Some(String.concat " " (c.Executable :: c.VersionProbe))
                        Expected = installedReceipt (display shim) c
                        Ownership = owned shim
                        RequiresAuthorization = true
                        DependsOn = [ $"{c.Id}-extract" ]
                        Reversible = true } ])

        let profileFile = WorkstationPaths.shellProfile ctx

        let pathStep =
            if componentSteps.IsEmpty then
                []
            else
                [ { Id = "shell-path"
                    Sequence = 0
                    Operation = StepOperation.Modify
                    Component = None
                    Resource = WorkstationPaths.display ctx profileFile
                    Artifact = None
                    Trust = Trust.IntegrityVerified
                    Command = None
                    Expected = Expected.ManagedBlock(WorkstationPaths.display ctx profileFile, pathBlockId)
                    // The file is the user's; only the managed block is Conditor's.
                    Ownership = Ownership.Shared
                    RequiresAuthorization = true
                    DependsOn = []
                    Reversible = true } ]

        let refusals =
            [ for c in profile.Components do
                  if not (c.Assets.ContainsKey rid) then
                      yield $"{c.Id} {c.Version} publishes no asset for {rid}"
              for (p, st) in prerequisites do
                  match st with
                  | PrerequisiteState.Satisfied _ -> ()
                  | PrerequisiteState.ExternalOnly why
                  | PrerequisiteState.Unsupported why
                  | PrerequisiteState.Unknown why when p.Required -> yield $"required prerequisite {p.Id}: {why}"
                  | _ -> ()
              for o in selectedOptional do
                  match profile.Optional |> List.tryFind (fun (id, _) -> id = o) with
                  | Some(id, reason) -> yield $"optional capability {id} is not installable by this profile version ({reason})"
                  | None -> yield $"'{o}' is not an optional capability of profile {profile.Id}" ]

        let steps =
            prerequisiteSteps @ pathStep @ componentSteps
            |> List.mapi (fun i s -> { s with Sequence = i + 1 })

        let canonical =
            steps
            |> List.map (fun s ->
                let artifact = s.Artifact |> Option.map (fun (u, d) -> u + "@" + d) |> Option.defaultValue "-"
                $"{s.Sequence}|{s.Id}|{StepOperation.toWire s.Operation}|{s.Resource}|{artifact}|{Ownership.toWire s.Ownership}|{Expected.describe s.Expected}")
            |> String.concat "\n"

        { Profile = profile
          RuntimeIdentifier = rid
          Prerequisites = prerequisites
          Steps = steps
          Refusals = refusals
          Digest =
            let sourceIdentity = profile.SourceIdentity |> Option.defaultValue "-"
            "sha256:" + sha256Text ($"{profile.Id}@{profile.Version}\n{sourceIdentity}\n{canonical}") }

    // -------------------------------------------------------------- receipts

    /// Observe a step's expected receipt on the host.
    let observe (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (expected: Expected) : Outcome * string =
        match expected with
        | Expected.FileSha256(display, sha) ->
            let path = WorkstationPaths.resolve ctx display

            if not (File.Exists path) then Outcome.Mismatch, "absent"
            else
                let actual = sha256File path
                (if actual = sha then Outcome.Match else Outcome.Mismatch), "sha256:" + actual
        | Expected.DirectoryWithFile(display, file) ->
            let dir = WorkstationPaths.resolve ctx display

            if File.Exists(Path.Combine(dir, file)) then Outcome.Match, "present"
            elif Directory.Exists dir then Outcome.Indeterminate, "directory present without its executable (partial extraction?)"
            else Outcome.Mismatch, "absent"
        | Expected.CommandReports(display, args, contains) ->
            let exe = WorkstationPaths.resolve ctx display

            if not (File.Exists exe) then
                Outcome.Mismatch, "absent"
            else
                let r = probe exe args

                if r.ExitCode = -1 then Outcome.Indeterminate, r.StandardError.Trim()
                elif r.ExitCode = 0 && r.StandardOutput.Contains contains then Outcome.Match, r.StandardOutput.Trim()
                else Outcome.Mismatch, $"exit {r.ExitCode}: {r.StandardOutput.Trim()}"
        | Expected.IdentityReports(display, args, identity) ->
            let exe = WorkstationPaths.resolve ctx display

            if not (File.Exists exe) then
                Outcome.Mismatch, "absent"
            else
                let r = probe exe args

                if r.ExitCode = -1 then
                    Outcome.Indeterminate, r.StandardError.Trim()
                elif r.ExitCode <> 0 then
                    Outcome.Mismatch, $"exit {r.ExitCode}: {r.StandardOutput.Trim()}"
                else
                    let reported =
                        try
                            match JsonNode.Parse r.StandardOutput with
                            | :? JsonObject as o ->
                                o
                                |> Seq.choose (fun kv ->
                                    match kv.Value with
                                    | :? JsonValue as v ->
                                        match v.TryGetValue<string>() with
                                        | true, text -> text |> Option.ofObj |> Option.map (fun t -> kv.Key.ToLowerInvariant(), t)
                                        | _ -> None
                                    | _ -> None)
                                |> Map.ofSeq
                                |> Some
                            | _ -> None
                        with :? JsonException ->
                            None

                    match reported with
                    | None -> Outcome.Mismatch, "identity output is not a JSON object"
                    | Some facts ->
                        let wrong =
                            identity
                            |> List.choose (fun (key, expected) ->
                                match facts |> Map.tryFind (key.ToLowerInvariant()) with
                                | Some actual when actual = expected -> None
                                | actual ->
                                    let shown = actual |> Option.defaultValue "<absent>"
                                    Some $"{key}: expected {expected}, reported {shown}")

                        if wrong.IsEmpty then
                            Outcome.Match, identity |> List.map (fun (k, v) -> $"{k}={v}") |> String.concat "; "
                        else
                            Outcome.Mismatch, String.concat "; " wrong
        | Expected.ManagedBlock(display, block) ->
            let file = WorkstationPaths.resolve ctx display

            if not (File.Exists file) then
                Outcome.Mismatch, "absent"
            else
                let text = File.ReadAllText file
                let occurrences = text.Split(blockBegin block).Length - 1

                match occurrences with
                | 1 when text.Contains(pathBlock ctx) -> Outcome.Match, "one managed block"
                | 0 -> Outcome.Mismatch, "no managed block"
                | 1 -> Outcome.Mismatch, "managed block content differs (edited?)"
                | n -> Outcome.Mismatch, $"{n} managed blocks (duplicates)"
        | Expected.PrerequisitePresent _ -> Outcome.Match, "discovered"

    // ------------------------------------------------------------- effects

    let private fetch (ctx: WorkstationContext) (url: string) (tag: string) (assetName: string) (destination: string) =
        Directory.CreateDirectory(Path.GetDirectoryName destination |> Option.ofObj |> Option.defaultValue ".") |> ignore
        let temp = destination + ".partial"

        // A mirror may be laid out by tag (`<mirror>/<tag>/<asset>`) or flat.
        let mirrored =
            ctx.ArtifactMirror
            |> Option.bind (fun m -> [ Path.Combine(m, tag, assetName); Path.Combine(m, assetName) ] |> List.tryFind File.Exists)

        match mirrored with
        | Some local -> File.Copy(local, temp, true)
        | None when ctx.Offline ->
            invalidOp $"Offline workstation mode refused network fallback for {assetName}. Expected the artifact in --artifact-mirror."
        | None ->
            use client = new HttpClient()
            HttpRetry.download client url temp

        File.Move(temp, destination, true)

    let private extract (archive: string) (destination: string) =
        let staging = destination + ".staging"
        if Directory.Exists staging then Directory.Delete(staging, true)
        Directory.CreateDirectory staging |> ignore

        if archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) then
            ZipFile.ExtractToDirectory(archive, staging)
        else
            use file = File.OpenRead archive
            use gzip = new GZipStream(file, CompressionMode.Decompress)
            TarFile.ExtractToDirectory(gzip, staging, true)

        // Release bundles wrap their content in one top-level directory.
        let content =
            match Directory.GetDirectories staging, Directory.GetFiles staging with
            | [| single |], [||] -> single
            | _ -> staging

        if Directory.Exists destination then Directory.Delete(destination, true)
        Directory.CreateDirectory(Path.GetDirectoryName destination |> Option.ofObj |> Option.defaultValue ".") |> ignore
        Directory.Move(content, destination)
        if Directory.Exists staging then Directory.Delete(staging, true)

    let private installNativeAsset (artifact: string) (destination: string) (executable: string) =
        if artifact.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
           || artifact.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) then
            extract artifact destination
        else
            let staging = destination + ".staging"
            if Directory.Exists staging then Directory.Delete(staging, true)
            Directory.CreateDirectory staging |> ignore
            let target = Path.Combine(staging, executable)
            File.Copy(artifact, target, true)

            if not (OperatingSystem.IsWindows()) then
                File.SetUnixFileMode(
                    target,
                    UnixFileMode.UserRead
                    ||| UnixFileMode.UserWrite
                    ||| UnixFileMode.UserExecute
                    ||| UnixFileMode.GroupRead
                    ||| UnixFileMode.GroupExecute
                    ||| UnixFileMode.OtherRead
                    ||| UnixFileMode.OtherExecute
                )

            if Directory.Exists destination then Directory.Delete(destination, true)
            Directory.CreateDirectory(Path.GetDirectoryName destination |> Option.ofObj |> Option.defaultValue ".") |> ignore
            Directory.Move(staging, destination)

    let private writeShim (shim: string) (target: string) =
        Directory.CreateDirectory(Path.GetDirectoryName shim |> Option.ofObj |> Option.defaultValue ".") |> ignore
        File.WriteAllText(shim, $"#!/bin/sh\n# Managed by Conditor; see ~/.conditor/workstation/ledger.jsonl\nexec \"{target}\" \"$@\"\n")

        if not (OperatingSystem.IsWindows()) then
            File.SetUnixFileMode(shim, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute ||| UnixFileMode.GroupRead ||| UnixFileMode.GroupExecute ||| UnixFileMode.OtherRead ||| UnixFileMode.OtherExecute)

    /// The text before and after the managed block, or None without one. A
    /// block that does not end before the next one starts is refused: nothing
    /// says where Conditor's lines stop and the user's begin.
    let private aroundBlock (ctx: WorkstationContext) (file: string) (text: string) : Result<(string * string) option, string> =
        let opening, closing = blockBegin pathBlockId, blockEnd pathBlockId

        match text.IndexOf(opening, StringComparison.Ordinal) with
        | -1 -> Ok None
        | start ->
            let body = start + opening.Length
            let finish = text.IndexOf(closing, body, StringComparison.Ordinal)
            let next = text.IndexOf(opening, body, StringComparison.Ordinal)

            if finish < 0 || (next >= 0 && next < finish) then
                Error
                    $"{WorkstationPaths.display ctx file} has a line '{opening}' without its closing line '{closing}', so it was not changed; delete that line and Conditor's PATH lines below it, or add the closing line after them, then plan again"
            else
                Ok(Some(text.Substring(0, start), text.Substring(finish + closing.Length)))

    let private ensureBlock (ctx: WorkstationContext) (file: string) =
        let block = pathBlock ctx
        let existing = if File.Exists file then File.ReadAllText file else ""

        match aroundBlock ctx file existing with
        | Error reason -> invalidOp reason
        // Replace the existing managed block; never append a duplicate.
        | Ok(Some(head, tail)) -> File.WriteAllText(file, head + block + tail)
        | Ok None ->
            let separator = if existing = "" || existing.EndsWith "\n" then "" else "\n"
            File.WriteAllText(file, existing + separator + block + "\n")

    let private removeBlock (ctx: WorkstationContext) (file: string) =
        if File.Exists file then
            match aroundBlock ctx file (File.ReadAllText file) with
            | Error reason -> invalidOp reason
            | Ok(Some(head, tail)) -> File.WriteAllText(file, head + tail.TrimStart('\n'))
            | Ok None -> ()

    /// Perform one step's effect.
    let private perform (ctx: WorkstationContext) (profile: WorkstationProfile) (rid: string) (step: PlanStep) =
        let comp = step.Component |> Option.bind (fun id -> profile.Components |> List.tryFind (fun c -> c.Id = id))

        match step.Id, comp with
        | id, Some c when id = $"{c.Id}-download" ->
            let asset = c.Assets[rid]
            fetch ctx (releaseUrl c asset) c.Tag asset.Name (WorkstationPaths.resolve ctx step.Resource)
        | id, Some c when id = $"{c.Id}-extract" ->
            let artifact = Path.Combine(WorkstationPaths.cache ctx, c.Id, c.Version, c.Assets[rid].Name)
            installNativeAsset artifact (WorkstationPaths.resolve ctx step.Resource) c.Executable
        | id, Some c when id = $"{c.Id}-shim" ->
            writeShim (WorkstationPaths.resolve ctx step.Resource) (Path.Combine(WorkstationPaths.installRoot ctx, c.Id, c.Version, c.Executable))
        | "shell-path", _ -> ensureBlock ctx (WorkstationPaths.resolve ctx step.Resource)
        | _ -> ()

    /// Undo one Conditor-owned effect (rollback and uninstall).
    let undo (ctx: WorkstationContext) (resource: string) =
        let path = WorkstationPaths.resolve ctx resource

        if resource = WorkstationPaths.display ctx (WorkstationPaths.shellProfile ctx) then removeBlock ctx path
        elif Directory.Exists path then Directory.Delete(path, true)
        elif File.Exists path then File.Delete path

    // -------------------------------------------------------- registration

    /// A registration outcome and why (conditor#95). Outcomes Praxis reports
    /// pass through unchanged (`recorded`, `replayed`, `unchanged`,
    /// `submitted`, `refused`, `invalid`, `unavailable`, `misconfigured`).
    /// Conditor itself uses the Registry's integration vocabulary
    /// (spec/echelon-integration-standard.md): `unavailable` when no Praxis is
    /// configured, `misconfigured` when a configured Praxis cannot produce an
    /// installation result. Neither fails the install.
    type Registration = { Outcome: string; Reason: string }

    /// Outcomes that mean the installation is in the inventory.
    let registered (outcome: string) = List.contains outcome [ "recorded"; "replayed"; "unchanged"; "submitted" ]

    /// What the registrations of an apply say about the workstation.
    [<RequireQualifiedAccess>]
    type RegistrationVerdict =
        /// Every attempted registration is in the inventory (or none was needed).
        | Registered
        /// Praxis was missing (`unavailable`) or could not produce an
        /// installation result (`misconfigured`, e.g. a frozen older Praxis
        /// with no `installation` command), so these were not registered. The
        /// install stands (DF-CON-2026-A006).
        | NotPerformed of components: string list
        /// Praxis understood the request and answered `invalid` or `refused`
        /// for these components. The workstation must not report "ready".
        | Failed of (string * Registration) list

    /// Judge an apply's registrations. Registration failure is never hidden
    /// behind a ready workstation. `unavailable` and `misconfigured` (no usable
    /// registrar) are non-fatal by DF-CON-2026-A006 and are reported as not
    /// performed; Praxis's own `invalid`/`refused` are failures.
    let registrationVerdict (registrations: (string * Registration) list) =
        let notPerformed (r: Registration) = r.Outcome = "unavailable" || r.Outcome = "misconfigured"

        match registrations |> List.filter (fun (_, r) -> not (registered r.Outcome) && not (notPerformed r)) with
        | [] ->
            match registrations |> List.filter (fun (_, r) -> notPerformed r) with
            | [] -> RegistrationVerdict.Registered
            | missing -> RegistrationVerdict.NotPerformed(missing |> List.map fst)
        | failed -> RegistrationVerdict.Failed failed

    /// Where the Praxis that registers installations comes from
    /// (DF-CON-2026-A006).
    [<RequireQualifiedAccess>]
    type PraxisSource =
        /// `--praxis PATH` or `CONDITOR_PRAXIS`; always wins.
        | Explicit of string
        /// The workstation's own `~/.local/bin/praxis`, used only when the
        /// ledger shows Conditor installed it and it still verifies.
        | LedgerOwned of path: string * version: string
        | NotConfigured of reason: string

    let private shimTarget = Text.RegularExpressions.Regex("^exec \"(?<target>[^\"]+)\" \"\\$@\"$", Text.RegularExpressions.RegexOptions.Multiline)

    /// The workstation's `~/.local/bin/praxis`, when it is the shim Conditor
    /// installed and verified: the ledger records it as Conditor-created for
    /// component `praxis`, its install step's last receipt matched, it is
    /// still exactly the shim Conditor writes, it points into a
    /// Conditor-created `praxis/<version>` install directory, and it reports
    /// that version now. Anything else is a reason, never a guess.
    let ledgerOwnedPraxis (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) : Result<string * string, string> =
        let shim = Path.Combine(WorkstationPaths.binDir ctx, "praxis")
        let display = WorkstationPaths.display ctx shim
        let entries = Ledger.read ctx
        let owned = Ledger.ownership entries |> Map.ofList
        let ownedByConditor resource = owned |> Map.tryFind resource |> Option.bind (Map.tryFind "class") = Some(Ownership.toWire Ownership.ConditorCreated)

        match owned |> Map.tryFind display with
        | None -> Error $"{display} is not in the workstation ledger"
        | Some record when not (ownedByConditor display) || Map.tryFind "component" record <> Some "praxis" ->
            Error $"{display} is not a Conditor-created praxis shim in the ledger"
        | Some _ ->
            match Ledger.stepStatus entries "praxis-shim" with
            | status when status <> Some "match" ->
                let last = defaultArg status "absent"
                Error $"the ledger's last receipt for praxis-shim is {last}, not match"
            | _ when not (File.Exists shim) -> Error $"{display} is absent"
            | _ ->
                let text = File.ReadAllText shim
                let m = shimTarget.Match text
                let installRoot = Path.Combine(WorkstationPaths.installRoot ctx, "praxis")

                if not (text.Contains "Managed by Conditor") || not m.Success then
                    Error $"{display} is not the shim Conditor writes"
                else
                    let target = m.Groups["target"].Value
                    let versionDir = Path.GetDirectoryName target |> Option.ofObj |> Option.defaultValue ""
                    let version = PathText.fileNameOr "" versionDir

                    if not (String.Equals(Path.GetDirectoryName versionDir |> Option.ofObj |> Option.defaultValue "", installRoot, StringComparison.Ordinal)) || Path.GetFileName target <> "praxis" then
                        Error $"{display} points outside Conditor's praxis install directory"
                    elif not (ownedByConditor (WorkstationPaths.display ctx versionDir)) then
                        Error $"{WorkstationPaths.display ctx versionDir} is not a Conditor-created install directory in the ledger"
                    elif not (File.Exists target) then
                        Error $"{WorkstationPaths.display ctx target} is absent"
                    else
                        let r = probe shim [ "--version" ]

                        if r.ExitCode = 0 && r.StandardOutput.Contains version then Ok(shim, version)
                        else Error $"{display} --version did not report {version} (exit {r.ExitCode})"

    /// Explicit configuration wins; otherwise the ledger-owned shim; otherwise
    /// not configured, with the reason.
    let praxisSource (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) =
        match ctx.Praxis with
        | Some praxis -> PraxisSource.Explicit praxis
        | None ->
            match ledgerOwnedPraxis ctx probe with
            | Ok(path, version) -> PraxisSource.LedgerOwned(path, version)
            | Error why -> PraxisSource.NotConfigured why

    let describePraxisSource (ctx: WorkstationContext) (source: PraxisSource) =
        match source with
        | PraxisSource.Explicit path -> $"{path} (explicit --praxis or CONDITOR_PRAXIS)"
        | PraxisSource.LedgerOwned(path, version) -> $"{WorkstationPaths.display ctx path} (Conditor-installed Praxis {version}, verified from the ledger)"
        | PraxisSource.NotConfigured why -> $"not configured: no --praxis or CONDITOR_PRAXIS, and {why}"

    let private firstLine (text: string) =
        text.Trim().Split('\n') |> Array.tryHead |> Option.map (fun l -> l.Trim()) |> Option.defaultValue ""

    /// Interpret `praxis installation ... --json` output. A result without an
    /// outcome is `misconfigured`, with what Praxis actually said.
    let interpretRegistration (praxis: string) (r: ProcessResult) : Registration =
        let text (node: JsonNode) (name: string) =
            match node[name] with
            | :? JsonValue as v ->
                match v.TryGetValue<string>() with
                | true, s -> s |> Option.ofObj |> Option.filter (fun s -> s.Trim() <> "")
                | _ -> None
            | _ -> None

        let parsed =
            try
                match JsonNode.Parse r.StandardOutput with
                | :? JsonObject as node -> Some(node :> JsonNode)
                | _ -> None
            with _ ->
                None

        match parsed |> Option.bind (fun node -> text node "outcome" |> Option.map (fun o -> node, o)) with
        | Some(node, outcome) ->
            let reason =
                match text node "code", text node "message", text node "eventId" with
                | Some code, Some message, _ -> $"{code}: {message}"
                | None, Some message, _ -> message
                | _, None, Some eventId -> $"event {eventId}"
                | _ -> $"praxis reported {outcome}"

            { Outcome = outcome; Reason = reason }
        | None ->
            let said = [ firstLine r.StandardError; firstLine r.StandardOutput ] |> List.filter (fun l -> l <> "") |> String.concat " / "
            let said = if said = "" then "no output" else said

            if r.ExitCode = -1 then
                { Outcome = "misconfigured"; Reason = $"{praxis} could not be run: {said}" }
            else
                { Outcome = "misconfigured"; Reason = $"{praxis} exited {r.ExitCode} without an installation result: {said}" }

    /// The logical ID of the workstation's environment target when
    /// `--target-id` is not given. Praxis requires one and never infers it
    /// from the hostname, so Conditor supplies a fixed, valid one rather than
    /// letting every registration be refused.
    [<Literal>]
    let DefaultTargetId = "workstation"

    let effectiveTargetId (ctx: WorkstationContext) = defaultArg ctx.TargetId DefaultTargetId

    /// Register an installed component through Praxis's
    /// `praxis installation register` (Project Administration's
    /// capability). Called only after the component's receipt matched.
    let register (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (verb: string) (c: ProfileComponent) (rid: string) (stepId: string) : Registration =
        let praxis =
            match praxisSource ctx probe with
            | PraxisSource.Explicit path -> Ok path
            | PraxisSource.LedgerOwned(path, _) -> Ok path
            | PraxisSource.NotConfigured why -> Error why

        match praxis with
        | Error why -> { Outcome = "unavailable"; Reason = $"no Praxis configured for installation registration: no --praxis or CONDITOR_PRAXIS, and {why}" }
        | Ok praxis ->
            let asset = c.Assets |> Map.tryFind rid

            let target = [ "--target-kind"; "environment"; "--target-id"; effectiveTargetId ctx ]

            let args =
                [ "installation"; verb; "--system"; c.Id; "--version"; c.Version ]
                @ target
                @ [ "--source-repository"; c.Repository; "--distribution"; "github-release"; "--release"; c.Tag ]
                @ (asset |> Option.map (fun a -> [ "--artifact"; a.Name; "--digest"; "sha256:" + a.Sha256 ]) |> Option.defaultValue [])
                @ [ "--evidence"; $"receipt=conditor-workstation-ledger#{stepId}"; "--json" ]

            interpretRegistration praxis (probe praxis args)

    let private recordRegistration (ctx: WorkstationContext) (fields: (string * string) list) (r: Registration) =
        Ledger.append ctx (fields @ [ "outcome", r.Outcome; "detail", r.Reason ])

    // ---------------------------------------------------------------- apply

    type ApplyResult =
        { Completed: string list
          Reused: string list
          Failed: (string * string) option
          RolledBack: (string * string) list
          Registrations: (string * Registration) list }

    /// A Conditor-owned file a step is about to replace: what a rollback puts
    /// back, with the ownership record and step receipt it had.
    type private Replaced =
        { Bytes: byte array
          Mode: UnixFileMode option
          Ownership: Map<string, string>
          Receipt: string option }

    /// None for a resource the step creates, and for a download, which is a
    /// cached copy of a published asset.
    let private replacedBy (ctx: WorkstationContext) (step: PlanStep) : Replaced option =
        let path = WorkstationPaths.resolve ctx step.Resource
        let entries = Ledger.read ctx

        Ledger.ownership entries
        |> List.tryFind (fun (resource, _) -> resource = step.Resource && step.Operation <> StepOperation.Download && File.Exists path)
        |> Option.map (fun (_, record) ->
            { Bytes = File.ReadAllBytes path
              Mode = if OperatingSystem.IsWindows() then None else Some(File.GetUnixFileMode path)
              Ownership = record
              Receipt = Ledger.stepStatus entries step.Id })

    /// Puts a replaced file back and records that it is owned, and proven, as
    /// it was before the run. True when the file holds its earlier bytes.
    let private putBack (ctx: WorkstationContext) (step: PlanStep) (earlier: Replaced) =
        let path = WorkstationPaths.resolve ctx step.Resource
        File.WriteAllBytes(path, earlier.Bytes)
        earlier.Mode |> Option.iter (fun mode -> File.SetUnixFileMode(path, mode))
        let restored = File.ReadAllBytes path = earlier.Bytes
        Ledger.append ctx [ "entry", "rolled-back"; "step", step.Id; "resource", step.Resource; "outcome", (if restored then "match" else "mismatch"); "restored", "true" ]

        if restored then
            Ledger.append ctx (earlier.Ownership |> Map.remove "at" |> Map.toList)

            if earlier.Receipt = Some "match" then
                Ledger.append ctx [ "entry", "observed"; "step", step.Id; "outcome", "match"; "observed", "the file its earlier receipt matched was put back" ]

        restored

    let private retrySafe (step: PlanStep) =
        match step.Operation with
        | StepOperation.Download -> true // verified by digest after the fact
        | _ -> false

    /// Apply an authorized plan. Refuses a digest that does not match the
    /// disclosed plan, refuses to retry a step whose effect is unknown until
    /// it is reconciled, stops at the first mismatch, and rolls back the
    /// Conditor-owned effects of this run from the ledger (CON-220..225).
    let apply (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (plan: WorkstationPlan) (authorizedDigest: string) (rollbackOnFailure: bool) : Result<ApplyResult, string> =
        if not plan.Refusals.IsEmpty then
            Error("plan has refusals: " + String.concat "; " plan.Refusals)
        elif authorizedDigest <> plan.Digest then
            Error $"authorization {authorizedDigest} does not match the disclosed plan {plan.Digest}; review the plan and authorize its digest"
        else
            let before = Ledger.read ctx

            let unknown =
                plan.Steps
                |> List.filter (fun s -> Ledger.stepStatus before s.Id = Some "unknown" && not (retrySafe s))

            if not unknown.IsEmpty then
                let names = unknown |> List.map (fun s -> s.Id) |> String.concat ", "
                Error $"steps with unknown effects must be reconciled before retry: {names} (conditor workstation reconcile)"
            else
                Ledger.append ctx (
                    [ "entry", "plan"
                      "digest", plan.Digest
                      "profile", $"{plan.Profile.Id}@{plan.Profile.Version}"
                      "rid", plan.RuntimeIdentifier ]
                    @ (plan.Profile.SourceIdentity |> Option.map (fun source -> [ "sourceIdentity", source ]) |> Option.defaultValue []))

                let stop (acc: ApplyResult) (replaced: Map<string, Replaced>) (step: PlanStep) (outcome: Outcome) (observed: string) =
                    let failed = { acc with Failed = Some(step.Id, observed) }

                    if not rollbackOnFailure then
                        failed
                    else
                        let reversible =
                            plan.Steps
                            |> List.filter (fun s -> List.contains s.Id (acc.Completed @ [ step.Id ]) && s.Reversible && s.Ownership <> Ownership.UserOwned)
                            |> List.rev

                        let rolled =
                            reversible
                            |> List.map (fun s ->
                                // Only effects this run created are reversed; a failed step whose
                                // effect is indeterminate is left for reconciliation. A file this
                                // run replaced is put back rather than removed.
                                if s.Id = step.Id && outcome = Outcome.Indeterminate then
                                    s.Id, "retained-indeterminate"
                                else
                                    try
                                        match replaced |> Map.tryFind s.Id with
                                        | Some earlier -> s.Id, (if putBack ctx s earlier then "match" else "mismatch")
                                        | None ->
                                            undo ctx s.Resource
                                            let path = WorkstationPaths.resolve ctx s.Resource
                                            let gone = s.Operation = StepOperation.Modify || not (File.Exists path || Directory.Exists path)
                                            let result = if gone then "match" else "mismatch"
                                            Ledger.append ctx [ "entry", "rolled-back"; "step", s.Id; "resource", s.Resource; "outcome", result ]
                                            if gone then Ledger.append ctx [ "entry", "ownership"; "resource", s.Resource; "class", "conditor-created"; "state", "released" ]
                                            s.Id, result
                                    with ex ->
                                        Ledger.append ctx [ "entry", "rolled-back"; "step", s.Id; "resource", s.Resource; "outcome", "indeterminate"; "detail", ex.Message ]
                                        s.Id, "indeterminate")

                        { failed with RolledBack = rolled }

                let rec loop (remaining: PlanStep list) (acc: ApplyResult) (replaced: Map<string, Replaced>) =
                    match remaining with
                    | [] -> acc
                    | step :: rest ->
                        let pre, _ = observe ctx probe step.Expected

                        if pre = Outcome.Match then
                            // Already satisfied: reuse; never claim ownership of something we did not create.
                            let owned = Ledger.ownership (Ledger.read ctx) |> List.exists (fun (r, _) -> r = step.Resource)
                            Ledger.append ctx [ "entry", "observed"; "step", step.Id; "outcome", "match"; "observed", "pre-existing"; "reused", "true" ]

                            // Validating or reusing an existing tool never claims it (CON-205).
                            if not owned && step.Ownership <> Ownership.Shared then
                                Ledger.append ctx [ "entry", "ownership"; "resource", step.Resource; "class", Ownership.toWire Ownership.Adopted; "component", defaultArg step.Component "" ]

                            loop rest { acc with Reused = acc.Reused @ [ step.Id ] } replaced
                        elif step.Ownership = Ownership.UserOwned then
                            // Never overwrite something Conditor did not create (CON-011, CON-202).
                            Ledger.append ctx [ "entry", "observed"; "step", step.Id; "outcome", "mismatch"; "observed", "refused: resource exists and is user-owned" ]
                            stop acc replaced step Outcome.Mismatch $"{step.Resource} exists and is not Conditor-owned; move it aside or remove it, then plan again"
                        else
                            let replaced = replacedBy ctx step |> Option.map (fun earlier -> Map.add step.Id earlier replaced) |> Option.defaultValue replaced
                            let priorExisted = File.Exists(WorkstationPaths.resolve ctx step.Resource) || Directory.Exists(WorkstationPaths.resolve ctx step.Resource)
                            Ledger.append ctx [ "entry", "started"; "step", step.Id; "operation", StepOperation.toWire step.Operation; "resource", step.Resource ]

                            let performed =
                                try
                                    perform ctx plan.Profile plan.RuntimeIdentifier step
                                    Ok()
                                with ex ->
                                    Error ex.Message

                            let outcome, observed =
                                match performed with
                                | Error message -> (if priorExisted then Outcome.Indeterminate else Outcome.Mismatch), message
                                | Ok() -> observe ctx probe step.Expected

                            Ledger.append ctx [ "entry", "observed"; "step", step.Id; "outcome", Outcome.toWire outcome; "observed", observed ]

                            match outcome with
                            | Outcome.Match ->
                                let ownershipClass = if step.Ownership = Ownership.Shared then Ownership.Shared else Ownership.ConditorCreated

                                Ledger.append
                                    ctx
                                    [ "entry", "ownership"
                                      "resource", step.Resource
                                      "class", Ownership.toWire ownershipClass
                                      "component", defaultArg step.Component ""
                                      "priorExisted", string priorExisted ]

                                let registrations =
                                    match step.Component, step.Id.EndsWith "-shim" with
                                    | Some id, true ->
                                        let c = plan.Profile.Components |> List.find (fun c -> c.Id = id)
                                        let registration = register ctx probe "register" c plan.RuntimeIdentifier step.Id
                                        recordRegistration ctx [ "entry", "registration"; "component", id; "version", c.Version ] registration
                                        [ id, registration ]
                                    | _ -> []

                                loop rest { acc with Completed = acc.Completed @ [ step.Id ]; Registrations = acc.Registrations @ registrations } replaced
                            | _ -> stop acc replaced step outcome observed

                Ok(loop plan.Steps { Completed = []; Reused = []; Failed = None; RolledBack = []; Registrations = [] } Map.empty)

    /// Reconcile an unknown effect by observation, never by assumption
    /// (CON-194; ORD-EXEC-113).
    let reconcile (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (plan: WorkstationPlan) (stepId: string) =
        match plan.Steps |> List.tryFind (fun s -> s.Id = stepId) with
        | None -> Error $"step {stepId} is not in the plan"
        | Some step when Ledger.stepStatus (Ledger.read ctx) stepId <> Some "unknown" && Ledger.stepStatus (Ledger.read ctx) stepId <> Some "indeterminate" ->
            Error $"step {stepId} has no unknown effect to reconcile"
        | Some step ->
            let outcome, observed = observe ctx probe step.Expected
            let path = WorkstationPaths.resolve ctx step.Resource

            let finding =
                match outcome with
                | Outcome.Match -> "occurred"
                | _ when not (File.Exists path || Directory.Exists path) -> "did-not-occur"
                | _ -> "unknown"

            Ledger.append ctx [ "entry", "reconciled"; "step", stepId; "finding", finding; "observed", observed ]

            if finding = "occurred" then
                Ledger.append ctx [ "entry", "observed"; "step", stepId; "outcome", "match"; "observed", observed ]
                Ledger.append ctx [ "entry", "ownership"; "resource", step.Resource; "class", Ownership.toWire (if step.Ownership = Ownership.Shared then Ownership.Shared else Ownership.ConditorCreated); "component", defaultArg step.Component "" ]

            Ok finding

    // ------------------------------------------------------------ uninstall

    [<RequireQualifiedAccess>]
    type UninstallAction =
        | Remove
        | Restore
        | RetainShared
        | RetainAdopted
        | RetainUser
        | Unresolved of reason: string

    let uninstallActionToWire a =
        match a with
        | UninstallAction.Remove -> "remove"
        | UninstallAction.Restore -> "restore"
        | UninstallAction.RetainShared -> "retain-shared"
        | UninstallAction.RetainAdopted -> "retain-adopted"
        | UninstallAction.RetainUser -> "retain-user"
        | UninstallAction.Unresolved _ -> "unresolved"

    type UninstallPlan =
        { Actions: (string * string * UninstallAction) list
          Components: string list
          Digest: string }

    /// The deterministic uninstall plan, derived from recorded ownership
    /// only (CON-210..217). Adopted tools are never removed; project source
    /// and user work are never in scope.
    let uninstallPlan (ctx: WorkstationContext) =
        let ownership = Ledger.read ctx |> Ledger.ownership

        let actions =
            ownership
            |> List.map (fun (resource, record) ->
                let klass = record |> Map.tryFind "class" |> Option.bind Ownership.fromWire |> Option.defaultValue Ownership.UserOwned
                let path = WorkstationPaths.resolve ctx resource

                let action =
                    match klass with
                    | Ownership.ConditorCreated when resource.EndsWith("/bin/" + Path.GetFileName path) && File.Exists path && not ((File.ReadAllText path).Contains "Managed by Conditor") ->
                        UninstallAction.Unresolved "the shim was replaced by something Conditor did not write"
                    | Ownership.ConditorCreated -> UninstallAction.Remove
                    | Ownership.Shared ->
                        match (if File.Exists path then aroundBlock ctx path (File.ReadAllText path) else Ok None) with
                        | Error reason -> UninstallAction.Unresolved reason
                        | Ok _ -> UninstallAction.Restore
                    | Ownership.Adopted
                    | Ownership.External -> UninstallAction.RetainAdopted
                    | Ownership.OtherEchelon -> UninstallAction.RetainShared
                    | Ownership.UserOwned -> UninstallAction.RetainUser

                resource, (record |> Map.tryFind "component" |> Option.defaultValue ""), action)
            |> List.sortBy (fun (r, _, _) -> r)

        let components =
            actions
            |> List.choose (fun (_, c, a) -> if c <> "" && a = UninstallAction.Remove then Some c else None)
            |> List.distinct

        let canonical = actions |> List.map (fun (r, c, a) -> $"{r}|{c}|{uninstallActionToWire a}") |> String.concat "\n"
        { Actions = actions; Components = components; Digest = "sha256:" + sha256Text canonical }

    /// Apply an authorized uninstall plan. Unresolved actions block
    /// destruction entirely. Removal is recorded per resource with a
    /// receipt; installation removal is registered only after the component's
    /// removal receipts matched.
    let uninstall (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (profile: WorkstationProfile option) (plan: UninstallPlan) (authorizedDigest: string) =
        if authorizedDigest <> plan.Digest then
            Error $"authorization {authorizedDigest} does not match the uninstall plan {plan.Digest}"
        elif plan.Actions |> List.exists (fun (_, _, a) -> match a with UninstallAction.Unresolved _ -> true | _ -> false) then
            Error "the uninstall plan has unresolved resources; nothing was removed"
        else
            let results =
                plan.Actions
                |> List.choose (fun (resource, comp, action) ->
                    match action with
                    | UninstallAction.Remove
                    | UninstallAction.Restore ->
                        undo ctx resource
                        let path = WorkstationPaths.resolve ctx resource

                        let removed =
                            match action with
                            | UninstallAction.Restore -> not (File.Exists path) || not ((File.ReadAllText path).Contains(blockBegin pathBlockId))
                            | _ -> not (File.Exists path || Directory.Exists path)

                        let outcome = if removed then "match" else "mismatch"
                        Ledger.append ctx [ "entry", "removed"; "resource", resource; "action", uninstallActionToWire action; "outcome", outcome; "component", comp ]
                        if removed then Ledger.append ctx [ "entry", "ownership"; "resource", resource; "class", "conditor-created"; "state", "released" ]
                        Some(resource, comp, outcome)
                    | _ -> None)

            let registrations =
                plan.Components
                |> List.choose (fun id ->
                    let all = results |> List.filter (fun (_, c, _) -> c = id)

                    match profile |> Option.bind (fun p -> p.Components |> List.tryFind (fun c -> c.Id = id)) with
                    | Some c when all |> List.forall (fun (_, _, o) -> o = "match") ->
                        let registration = register ctx probe "remove" c (Platform.runtimeIdentifier ()) $"{id}-uninstall"
                        recordRegistration ctx [ "entry", "registration"; "component", id; "version", c.Version; "operation", "remove" ] registration
                        Some(id, registration)
                    | _ -> None)

            Ok(results, registrations)

    // ------------------------------------------------ registration backfill

    /// A component Conditor installed whose registration never succeeded.
    type BackfillItem =
        { Component: ProfileComponent
          /// The install step whose matching receipt is the evidence.
          ReceiptStep: string
          /// The last recorded registration outcome for this version, if any.
          LastOutcome: string option }

    /// Register installations that already happened (conditor#95, CON-366):
    /// planned and authorized like every other workstation effect.
    type BackfillPlan =
        { Praxis: PraxisSource
          Items: BackfillItem list
          /// Components not proposed, and why (not installed by Conditor at
          /// this version, or already registered).
          Skipped: (string * string) list
          Refusals: string list
          Digest: string }

    /// The deterministic backfill plan, from the ledger and fresh receipts
    /// only. A component qualifies when the ledger shows Conditor created its
    /// shim, the shim step's last receipt matched, the shim still reports the
    /// selected version now, and no registration of that version succeeded.
    let backfillPlan (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (profile: WorkstationProfile) (rid: string) : BackfillPlan =
        let entries = Ledger.read ctx
        let owned = Ledger.ownership entries |> Map.ofList

        let lastRegistration (c: ProfileComponent) =
            entries
            |> List.filter (fun e ->
                Map.tryFind "entry" e = Some "registration"
                && Map.tryFind "component" e = Some c.Id
                && Map.tryFind "version" e = Some c.Version
                && Map.tryFind "operation" e |> Option.forall (fun op -> op = "register"))
            |> List.tryLast
            |> Option.bind (Map.tryFind "outcome")

        let assess (c: ProfileComponent) =
            let shim = Path.Combine(WorkstationPaths.binDir ctx, c.Executable)
            let display = WorkstationPaths.display ctx shim
            let stepId = $"{c.Id}-shim"
            let record = owned |> Map.tryFind display

            if record |> Option.bind (Map.tryFind "class") <> Some(Ownership.toWire Ownership.ConditorCreated) || record |> Option.bind (Map.tryFind "component") <> Some c.Id then
                Error $"{display} is not a Conditor-created {c.Id} shim in the ledger"
            elif Ledger.stepStatus entries stepId <> Some "match" then
                Error $"the ledger has no matching receipt for {stepId}"
            else
                match observe ctx probe (installedReceipt display c) with
                | Outcome.Match, _ ->
                    match lastRegistration c with
                    | Some outcome when registered outcome -> Error $"{c.Id} {c.Version} is already registered ({outcome})"
                    | last -> Ok { Component = c; ReceiptStep = stepId; LastOutcome = last }
                | _, observed -> Error $"{display} does not report {c.Id} {c.Version} now ({observed})"

        let assessed = profile.Components |> List.map (fun c -> c, assess c)
        let items = assessed |> List.choose (fun (_, r) -> match r with Ok item -> Some item | Error _ -> None)
        let skipped = assessed |> List.choose (fun (c, r) -> match r with Error why -> Some(c.Id, why) | Ok _ -> None)
        let source = praxisSource ctx probe

        let refusals =
            match source with
            | PraxisSource.NotConfigured why when not items.IsEmpty ->
                [ $"unavailable: no Praxis configured for installation registration: no --praxis or CONDITOR_PRAXIS, and {why}" ]
            | _ -> []

        let canonical =
            [ yield "praxis=" + (match source with
                                 | PraxisSource.Explicit path -> "explicit:" + path
                                 | PraxisSource.LedgerOwned(path, version) -> $"ledger:{WorkstationPaths.display ctx path}@{version}"
                                 | PraxisSource.NotConfigured _ -> "none")
              yield "target=" + effectiveTargetId ctx
              yield "source=" + defaultArg profile.SourceIdentity "-"
              for item in items do
                  let c = item.Component
                  let digest = c.Assets |> Map.tryFind rid |> Option.map (fun a -> a.Name + "@sha256:" + a.Sha256) |> Option.defaultValue "-"
                  yield $"register {c.Id}@{c.Version} {c.Repository} {c.Tag} {digest} receipt={item.ReceiptStep}" ]
            |> String.concat "\n"

        { Praxis = source
          Items = items
          Skipped = skipped
          Refusals = refusals
          Digest = "sha256:" + sha256Text ($"backfill {profile.Id}@{profile.Version}\n{canonical}") }

    /// Apply an authorized backfill plan: refuses a digest that is not the
    /// disclosed plan, or a plan with refusals. Each outcome is recorded in
    /// the ledger with the original install receipt as evidence.
    let backfillApply (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (plan: BackfillPlan) (rid: string) (digest: string) =
        if digest <> plan.Digest then
            Error $"authorization {digest} does not match the backfill plan {plan.Digest}; re-run the plan and review it"
        elif not plan.Refusals.IsEmpty then
            Error(String.concat "; " plan.Refusals)
        else
            plan.Items
            |> List.map (fun item ->
                let c = item.Component
                let registration = register ctx probe "register" c rid item.ReceiptStep
                recordRegistration ctx [ "entry", "registration"; "component", c.Id; "version", c.Version; "operation", "register"; "trigger", "backfill" ] registration
                c.Id, registration)
            |> Ok

/// Which host tools, at which versions (CON-360, CON-361, CON-363,
/// DF-CON-2026-A005).
module Selection =
    /// The workstation profile to plan. A profile contributes the host-tool
    /// list, prerequisites and optional capabilities. Versions, sources and
    /// artifact digests come only from the digest-verified Registry set. A
    /// profile that names host tools without a set is refused, so stale
    /// embedded pins can never select a version. A set alone is its whole
    /// native environment.
    let select (profile: WorkstationProfile option) (set: WorkstationProfile option) : Result<WorkstationProfile, string> =
        match profile, set with
        | None, Some registrySet -> Ok registrySet
        | None, None -> Error "Name a workstation profile or a Registry resolved set."
        | Some named, None when named.Components.IsEmpty -> Ok named
        | Some named, None ->
            let tools = named.Components |> List.map _.Id |> String.concat ", "

            Error
                $"Profile {named.Id}@{named.Version} names host tools ({tools}) but no Registry selection. Pass --resolved-set PATH --resolved-set-sha256 SHA from the Registry channel so their versions come from the Registry, not from embedded pins (DF-CON-2026-A005)."
        | Some named, Some registrySet ->
            let selected =
                named.Components
                |> List.map (fun tool ->
                    match registrySet.Components |> List.tryFind (fun item -> item.Id = tool.Id) with
                    | Some chosen -> Ok chosen
                    | None -> Error tool.Id)

            match selected |> List.choose (function Error id -> Some id | Ok _ -> None) with
            | [] ->
                Ok
                    { named with
                        Components = selected |> List.choose (function Ok item -> Some item | Error _ -> None)
                        SourceIdentity = registrySet.SourceIdentity }
            | missing ->
                let names = String.concat ", " missing
                let identity = registrySet.SourceIdentity |> Option.defaultValue $"{registrySet.Id}@{registrySet.Version}"
                Error $"Profile {named.Id} needs {names}, which the Registry set {identity} does not select."

/// Refusing to lower an installed host tool (CON-362).
module Downgrade =
    open System.Text.RegularExpressions

    let private versionPattern =
        Regex(@"\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?", RegexOptions.CultureInvariant)

    /// The release version an executable's version probe reports. A JSON
    /// identity (the repository-lifecycle `version` contract) reports it as
    /// `ReleaseVersion` and also carries contract and schema versions, so only
    /// that member is read; a JSON identity without it is unknown, never
    /// guessed. Plain text reports its first semantic version.
    let releaseVersionIn (output: string) : SemanticVersion option =
        let trimmed = output.Trim()

        if trimmed.StartsWith("{", StringComparison.Ordinal) then
            try
                match JsonNode.Parse trimmed with
                | :? JsonObject as identity ->
                    identity
                    |> Seq.tryFind (fun pair -> String.Equals(pair.Key, "ReleaseVersion", StringComparison.OrdinalIgnoreCase))
                    |> Option.bind (fun pair ->
                        match pair.Value with
                        | :? JsonValue as value ->
                            match value.TryGetValue<string>() with
                            | true, text -> text |> Option.ofObj |> Option.bind SemanticVersion.tryParse
                            | _ -> None
                        | _ -> None)
                | _ -> None
            with :? JsonException ->
                None
        else
            let matched = versionPattern.Match trimmed
            if matched.Success then SemanticVersion.tryParse matched.Value else None

    let private reported (probe: string -> string list -> ProcessResult) (executable: string) (arguments: string list) =
        if File.Exists executable then
            let result = probe executable arguments
            if result.ExitCode = 0 then releaseVersionIn result.StandardOutput else None
        else
            None

    /// True when `ctx.Home` is the user's real home directory.
    let isRealHome (ctx: WorkstationContext) =
        let real = Environment.GetFolderPath Environment.SpecialFolder.UserProfile

        not (String.IsNullOrEmpty real)
        && String.Equals(Path.GetFullPath(ctx.Home).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(real).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal)

    /// The highest version of `tool` installed for this workstation home,
    /// with where it was seen. The candidates are:
    /// - the Conditor install directories;
    /// - the `~/.local/bin` shim;
    /// - the Echelon native-installer copy in `~/.echelon/bin`;
    /// - for the real home only, the executable `PATH` resolves.
    let installed (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (tool: ProfileComponent) : (SemanticVersion * string) option =
        let display = WorkstationPaths.display ctx
        let toolRoot = Path.Combine(WorkstationPaths.installRoot ctx, tool.Id)

        let directories =
            if Directory.Exists toolRoot then
                Directory.EnumerateDirectories toolRoot
                |> Seq.filter (fun directory -> File.Exists(Path.Combine(directory, tool.Executable)))
                |> Seq.choose (fun directory ->
                    PathText.tryFileName directory
                    |> Option.bind SemanticVersion.tryParse
                    |> Option.map (fun version -> version, display directory))
                |> Seq.toList
            else
                []

        let probed (executable: string) =
            reported probe executable tool.VersionProbe |> Option.map (fun version -> version, display executable)

        let shim = probed (Path.Combine(WorkstationPaths.binDir ctx, tool.Executable))
        let nativeInstaller = probed (Path.Combine(ctx.Home, ".echelon", "bin", tool.Executable))

        let onPath =
            if isRealHome ctx then
                ProcessRunner.resolveExecutable tool.Executable |> Option.bind probed
            else
                None

        directories @ List.choose id [ shim; nativeInstaller; onPath ]
        |> List.sortByDescending fst
        |> List.tryHead

    /// Each host tool the profile would install below its installed version,
    /// as (tool, planned, installed, where).
    let find (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (profile: WorkstationProfile) =
        profile.Components
        |> List.choose (fun tool ->
            match SemanticVersion.tryParse tool.Version, installed ctx probe tool with
            | Some planned, Some(current, where) when current > planned -> Some(tool.Id, tool.Version, string current, where)
            | _ -> None)

    let describe (id: string, planned: string, current: string, where: string) =
        $"{id} {planned} would downgrade the installed {id} {current} ({where}); pass --allow-downgrade to authorize it explicitly"

    /// The plan with every downgrade refused, unless `allowDowngrade` lifts
    /// the refusal explicitly; the downgrades are returned for disclosure.
    let guard (allowDowngrade: bool) (ctx: WorkstationContext) (probe: string -> string list -> ProcessResult) (plan: WorkstationPlan) =
        let downgrades = find ctx probe plan.Profile

        if allowDowngrade || downgrades.IsEmpty then
            plan, downgrades
        else
            { plan with Refusals = plan.Refusals @ (downgrades |> List.map describe) }, downgrades
