module NugetSourcesTests

// Every package source a repository already used keeps working once Conditor
// maps a feed (docs/nuget-feed-contract.md): sources .NET inherits from a
// parent directory or the user's configuration, mappings the user wrote, and
// files an earlier Conditor release mapped to nuget.org alone. All sources
// here are synthetic and nothing is contacted.

open System
open System.IO
open System.Text
open System.Text.Json
open System.Xml.Linq
open Conditor.Core
open Conditor.Core.Workstation

let write (path: string) (text: string) =
    Directory.CreateDirectory(Path.GetDirectoryName path |> Option.ofObj |> Option.defaultValue ".") |> ignore
    File.WriteAllText(path, text)

/// A repository in a parent directory, with its own user and machine
/// configuration locations, none of which are the test runner's.
type Fixture =
    { Root: string
      Target: string
      Parent: string
      User: string
      Machine: string }

let withFixture (action: Fixture -> unit) =
    let root = Path.Combine(Path.GetTempPath(), $"conditor-sources-{Guid.NewGuid():N}")
    let at (parts: string list) = Path.Combine(Array.ofList (root :: parts))

    let fixture =
        { Root = root
          Target = at [ "parent"; "repo" ]
          Parent = at [ "parent"; "nuget.config" ]
          User = if OperatingSystem.IsWindows() then at [ "home"; "NuGet"; "NuGet.Config" ] else at [ "home"; ".nuget"; "NuGet"; "NuGet.Config" ]
          Machine = at [ "machine"; "NuGet"; "Config"; "tools.config" ] }

    let variables =
        [ "DOTNET_CLI_HOME", at [ "home" ]
          "HOME", at [ "home" ]
          "APPDATA", at [ "home" ]
          "NUGET_COMMON_APPLICATION_DATA", at [ "machine" ]
          "ProgramFiles(x86)", at [ "machine" ] ]

    let before = variables |> List.map (fun (name, _) -> name, Environment.GetEnvironmentVariable name)

    try
        Directory.CreateDirectory fixture.Target |> ignore
        variables |> List.iter Environment.SetEnvironmentVariable
        action fixture
    finally
        before |> List.iter Environment.SetEnvironmentVariable
        if Directory.Exists root then Directory.Delete(root, true)

let packageId = "EchelonFoundry.Arca.Core"

let release version : NugetFeedRelease =
    let bytes = Encoding.UTF8.GetBytes $"fixture {version}"

    { Id = "arca"
      Version = version
      Repository = "example/arca"
      Tag = "v" + version
      ReleaseManifestSha256 = String.replicate 64 "a"
      Packages =
        [ { PackageId = packageId
            Version = version
            ArtifactName = $"{packageId}.{version}.nupkg"
            Sha256 = NugetFeed.sha256Bytes bytes
            DownloadUrl = NugetFeed.downloadUrl "example/arca" ("v" + version) $"{packageId}.{version}.nupkg" } ] }

let private fetch: NugetFeed.Fetch = fun package -> Ok(Encoding.UTF8.GetBytes $"fixture {package.Version}")

let ensure fixture = NugetFeed.ensure fetch fixture.Target None (release "1.0.0")

let configPath fixture =
    Directory.GetFiles fixture.Target
    |> Array.tryFind (fun path -> path.EndsWith("nuget.config", StringComparison.OrdinalIgnoreCase))
    |> Option.defaultValue (Path.Combine(fixture.Target, "missing"))

let written fixture =
    let path = configPath fixture
    if File.Exists path then File.ReadAllText path else "<configuration />"

let private value (name: string) (entry: XElement) =
    entry.Attribute(XName.Get name) |> Option.ofObj |> Option.map _.Value |> Option.defaultValue ""

/// Each mapped source and its patterns.
let mapped (text: string) =
    XDocument.Parse(text).Descendants(XName.Get "packageSource")
    |> Seq.map (fun source -> value "key" source, source.Elements() |> Seq.map (value "pattern") |> List.ofSeq)
    |> Map.ofSeq

let private sourcesOf (text: string) =
    XDocument.Parse(text).Descendants(XName.Get "packageSources")
    |> Seq.collect (fun section -> section.Elements(XName.Get "add"))
    |> Seq.map (value "key")
    |> List.ofSeq

let source key value = $"<add key=\"{key}\" value=\"{value}\" />"
let publicOrg = source "nuget.org" "https://api.nuget.org/v3/index.json"
let corp = source "corp" "https://corp.test/v3/index.json"
let lab = source "lab" "../lab"
let config (sources: string) (rest: string) = $"<configuration><packageSources>{sources}</packageSources>{rest}</configuration>"
let disabled (key: string) = $"<disabledPackageSources><add key=\"{key}\" value=\"true\" /></disabledPackageSources>"
let mapping (entries: string) = $"<packageSourceMapping>{entries}</packageSourceMapping>"

let maps key patterns =
    let served = patterns |> List.map (fun pattern -> $"<package pattern=\"{pattern}\" />") |> String.concat ""
    $"<packageSource key=\"{key}\">{served}</packageSource>"

let everything = [ "*" ]
let private vendor = NugetFeed.SourceKey, [ packageId ]

/// Sets up the feed, then checks the whole mapping, the declared sources,
/// `verify`, and that a second run changes nothing.
let private keeps (check: string -> bool -> unit) label (arrange: Fixture -> unit) (expected: (string * string list) list) (declared: string list) =
    withFixture (fun fixture ->
        arrange fixture

        match ensure fixture with
        | Error errors -> check $"""{label}: {String.concat "; " errors}""" false
        | Ok() ->
            let text = written fixture
            check $"{label}: maps every source in use" (mapped text = Map.ofList (vendor :: expected))
            check $"{label}: declares only what it must" (List.sort (sourcesOf text) = List.sort (NugetFeed.SourceKey :: declared))
            check $"{label}: verifies" (NugetFeed.verify fixture.Target (release "1.0.0")).IsEmpty
            check $"{label}: a second run changes nothing" ((ensure fixture).IsOk && written fixture = text))

let private inherited (check: string -> bool -> unit) =
    let keeps = keeps check
    let repository fixture = Path.Combine(fixture.Target, "nuget.config")

    keeps "no configuration anywhere" ignore [ "nuget.org", everything ] [ "nuget.org" ]

    keeps "sources in the user's configuration" (fun f -> write f.User (config (publicOrg + corp) "")) [ "nuget.org", everything; "corp", everything ] []

    keeps "a source in a parent directory" (fun f -> write f.Parent (config lab "")) [ "nuget.org", everything; "lab", everything ] []

    keeps "a machine-wide source" (fun f -> write f.Machine (config (source "Offline Packages" "/offline") "")) [ "nuget.org", everything; "Offline Packages", everything ] []

    keeps
        "sources at every level"
        (fun f ->
            write f.User (config (publicOrg + corp) "")
            write f.Parent (config lab "")
            write (repository f) (config (source "own" "https://own.test/v3/index.json") ""))
        [ "nuget.org", everything; "corp", everything; "lab", everything; "own", everything ]
        [ "own" ]

    keeps
        "<clear/> in the repository drops what it would inherit"
        (fun f ->
            write f.User (config (publicOrg + corp) "")
            write (repository f) (config ("<clear />" + lab) ""))
        [ "lab", everything ]
        [ "lab" ]

    // Another machine may have only nuget.org, so it stays mapped.
    keeps
        "<clear/> in a parent directory drops the user's sources"
        (fun f ->
            write f.User (config corp "")
            write f.Parent (config ("<clear />" + lab) ""))
        [ "nuget.org", everything; "lab", everything ]
        []

    keeps
        "a source the user disabled is not in use"
        (fun f -> write f.User (config (publicOrg + corp + lab) (disabled "lab")))
        [ "nuget.org", everything; "corp", everything ]
        []

    keeps
        "a source the repository enables again is in use"
        (fun f ->
            write f.User (config (publicOrg + corp) (disabled "corp"))
            write (repository f) (config "" "<disabledPackageSources><clear /></disabledPackageSources>"))
        [ "nuget.org", everything; "corp", everything ]
        []

    // Declaring nuget.org in the repository would replace the mirror.
    keeps "nuget.org is a mirror" (fun f -> write f.User (config (source "nuget.org" "https://mirror.test/v3/index.json") "")) [ "nuget.org", everything ] []

    keeps
        "a mapping in the user's configuration"
        (fun f -> write f.User (config (publicOrg + corp + lab) (mapping (maps "corp" [ "Corp.*"; "Tools" ] + maps "nuget.org" everything))))
        [ "nuget.org", everything; "corp", [ "Corp.*"; "Tools" ] ]
        []

    keeps
        "the repository's own mapping"
        (fun f ->
            write f.User (config (publicOrg + lab) "")
            write (repository f) (config corp (mapping (maps "corp" [ "Corp.*"; "EchelonFoundry.*" ] + maps "nuget.org" [ "*"; "Public.*" ]))))
        [ "nuget.org", [ "*"; "Public.*" ]; "corp", [ "Corp.*"; "EchelonFoundry.*" ] ]
        [ "corp" ]

    keeps
        "a mapping that leaves out nuget.org on purpose"
        (fun f -> write (repository f) (config corp (mapping (maps "corp" everything))))
        [ "corp", everything ]
        [ "corp" ]

    keeps
        "a mapping that sends everything to nuget.org on purpose"
        (fun f ->
            write f.User (config (publicOrg + lab) "")
            write (repository f) (config (publicOrg + corp) (mapping (maps "nuget.org" everything))))
        [ "nuget.org", everything ]
        [ "nuget.org"; "corp" ]

/// Nothing secret, and no address of an inherited source, reaches the
/// repository or a message.
let private secrets (check: string -> bool -> unit) =
    let credentials = "<packageSourceCredentials><corp><add key=\"Username\" value=\"synthetic-user\" /><add key=\"ClearTextPassword\" value=\"synthetic-secret\" /></corp></packageSourceCredentials>"

    withFixture (fun f ->
        write f.User (config (publicOrg + source "corp" "https://u:synthetic-secret@corp.test/v3/index.json") credentials)
        let result = ensure f
        let everyFile = Directory.GetFiles(f.Target, "*", SearchOption.AllDirectories) |> Array.map File.ReadAllText |> String.concat "\n"
        check "an inherited source with credentials is mapped by name" (result.IsOk && (mapped (written f)).ContainsKey "corp")
        check "no credential or inherited address is written" (not (everyFile.Contains "synthetic") && not (everyFile.Contains "corp.test")))

    withFixture (fun f ->
        write f.User (config (publicOrg + source "https://u:synthetic-secret@corp.test/index.json" "https://u:synthetic-secret@corp.test/index.json") "")

        match ensure f with
        | Ok() -> check "a source named by an address with credentials must be refused" false
        | Error errors ->
            let text = String.concat "\n" errors
            check "a source named by an address with credentials is refused, without printing it" (text.Contains f.User && not (text.Contains "synthetic-secret"))
            check "that refusal writes nothing" ((Directory.GetFileSystemEntries f.Target).Length = 0))

    withFixture (fun f ->
        write (Path.Combine(f.Target, "nuget.config")) (config (publicOrg + corp) credentials)
        check "credentials already in the repository's file stay there" ((ensure f).IsOk && (written f).Contains "synthetic-user"))

    withFixture (fun f ->
        write (Path.Combine(f.Target, "nuget.config")) (config (source "echelon-vendor" "https://u:synthetic-secret@corp.test/index.json") "")

        match ensure f with
        | Ok() -> check "another echelon-vendor source must be refused" false
        | Error errors -> check "refusing another echelon-vendor source prints no credential" (not ((String.concat "\n" errors).Contains "synthetic-secret")))

/// Echelon packages come only from the feed, whatever .NET inherits.
let private onlyFromTheFeed (check: string -> bool -> unit) =
    let refused label (arrange: Fixture -> unit) (part: string) =
        withFixture (fun f ->
            arrange f
            let problems = NugetFeed.planProblems f.Target (release "1.0.0")
            check $"{label} is refused while planning" (problems |> List.exists (fun problem -> problem.Contains part))
            check $"{label} refuses the feed and writes nothing" ((ensure f).IsError && (Directory.GetFileSystemEntries f.Target).Length = 0))

    let taken = config (publicOrg + corp) (mapping (maps "corp" [ packageId.ToLowerInvariant() ] + maps "nuget.org" everything))
    refused "an inherited mapping of a feed package to another source" (fun f -> write f.User taken) "corp"
    refused "an inherited echelon-vendor source" (fun f -> write f.Parent (config (source "echelon-vendor" "elsewhere") "")) "echelon-vendor"
    refused "an inherited setting that disables echelon-vendor" (fun f -> write f.User (config publicOrg (disabled "echelon-vendor"))) "disabled"
    refused "an inherited file .NET cannot read" (fun f -> write f.User "<configuration>") "not valid XML"

    withFixture (fun f ->
        ensure f |> ignore
        write f.User taken
        check "verify reports an inherited mapping that serves a feed package elsewhere" (NugetFeed.verify f.Target (release "1.0.0") |> List.exists (fun problem -> problem.Contains "corp")))

/// What an earlier Conditor release wrote: everything else on nuget.org.
let oldWay (sources: string) =
    config (sources + source "echelon-vendor" "vendor/nuget") (mapping (maps "echelon-vendor" [ packageId ] + maps "nuget.org" everything))

let private repairs (check: string -> bool -> unit) =
    let file f = Path.Combine(f.Target, "nuget.config")
    let both = [ "nuget.org", everything; "corp", everything ]
    keeps check "an old file with a private source" (fun f -> write (file f) (oldWay (publicOrg + corp))) both [ "nuget.org"; "corp" ]

    keeps
        check
        "an old file beside a private source of the user"
        (fun f ->
            write f.User (config (publicOrg + corp) "")
            write (file f) (oldWay publicOrg))
        both
        [ "nuget.org" ]

    // Earlier releases put nuget.org before <clear/>, where .NET drops it.
    keeps
        check
        "an old file whose nuget.org was dropped"
        (fun f -> write (file f) (oldWay (publicOrg + "<clear />" + source "nuget" "https://api.nuget.org/v3/index.json")))
        [ "nuget.org", everything; "nuget", everything ]
        [ "nuget.org"; "nuget" ]

    withFixture (fun f ->
        ensure f |> ignore
        let old = oldWay (publicOrg + corp)
        write (configPath f) old
        let problems () = NugetFeed.verify f.Target (release "1.0.0")
        check "verify reports a source an old file stopped using, and the repair" (problems () |> List.exists (fun problem -> problem.Contains "corp" && problem.Contains "conditor upgrade"))
        write (configPath f) (old.Replace("</packageSourceMapping>", maps "corp" [ "Corp.*" ] + "</packageSourceMapping>"))
        check "a mapping the user narrowed is not reported" (problems ()).IsEmpty
        write (configPath f) (old.Replace("</configuration>", disabled "corp" + "</configuration>"))
        check "a disabled source is not reported" (problems ()).IsEmpty)

/// Declares the feed release in the fixture's repository, with the Registry
/// authority that selects it. Answers the manifest, a set to upgrade to, and
/// that set's digest.
let declareFeed (f: Fixture) =
    let set (path: string) =
        let native = Platform.runtimeIdentifier ()
        let package = (release "1.0.0").Packages.Head

        write
            path
            $$"""{ "schema": "echelon.resolved-release-set/v1",
    "profile": { "id": "echelon-current-test", "version": "1.0.0", "sha256": "{{String.replicate 64 "1"}}" },
    "platform": "{{native}}", "resolver": { "name": "test", "version": "1.0.0" },
    "catalogSnapshot": { "sha256": "{{String.replicate 64 "2"}}" },
    "components": [
      { "systemId": "hosttool", "role": "host-tool", "required": true, "version": "1.0.0", "repository": "example/hosttool", "tag": "v1.0.0",
        "commit": "{{String.replicate 40 "b"}}", "releaseStage": "stable", "lifecycleState": "active", "distributionClass": "self-contained-native-cli",
        "executable": "hosttool", "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "d"}}" },
        "distribution": { "mechanism": "github-release", "url": "https://github.com/example/hosttool/releases/tag/v1.0.0" },
        "artifacts": [ { "name": "hosttool.tar.gz", "purpose": "executable", "platform": "{{native}}", "sha256": "{{String.replicate 64 "c"}}" } ] },
      { "systemId": "arca", "role": "project-binding", "required": false, "version": "1.0.0", "repository": "example/arca", "tag": "v1.0.0",
        "commit": "{{String.replicate 40 "a"}}", "releaseStage": "stable", "lifecycleState": "active", "distributionClass": "nuget-library",
        "executable": null, "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "a"}}" },
        "distribution": { "mechanism": "github-release", "url": "https://github.com/example/arca/releases/tag/v1.0.0" },
        "artifacts": [ { "name": "{{package.ArtifactName}}", "purpose": "package", "platform": null, "sha256": "{{package.Sha256}}" } ] } ] }"""

        NugetFeed.sha256Bytes (File.ReadAllBytes path)

    let sha = set (Path.Combine(f.Target, ".conditor", "authority", "resolved-release-set.json"))
    let current = Path.Combine(f.Root, "current.json")
    set current |> ignore
    let manifestPath = Path.Combine(f.Target, "conditor.json")

    write
        manifestPath
        $$"""{ "schemaVersion": 1, "name": "consumer",
    "registryAuthority": { "kind": "resolved-release-set", "path": ".conditor/authority/resolved-release-set.json", "sha256": "{{sha}}" },
    "components": [ { "id": "arca", "version": "1.0.0", "required": true } ], "requirements": [], "execution": { "enabled": false } }"""

    LockFile.write f.Target manifestPath { ProjectName = "consumer"; Operation = Init; Components = []; Actions = [] } |> ignore
    manifestPath, current, sha

let private commands (check: string -> bool -> unit) =
    withFixture (fun f ->
        let manifestPath, current, sha = declareFeed f

        let ctx: WorkstationContext =
            { Home = Path.Combine(f.Root, "home"); ArtifactMirror = None; Offline = true; Praxis = None; TargetId = Some "sources-test" }

        let preview () =
            Manifest.load manifestPath
            |> Result.bind (fun manifest ->
                CurrentUpgrade.preview f.Target manifestPath manifest current sha ctx (ProcessRunner.runProcess f.Target)
                |> Result.map (fun plan -> manifest, plan))

        ensure f |> ignore
        let feeds () = preview () |> Result.map (fun (_, plan) -> plan.Refusals, plan.NugetFeedChanges |> List.map (fun (release, previous) -> release.Id, previous))
        check "upgrade --current plans nothing for a feed in order" (feeds () = Ok([], []))
        write (configPath f) (oldWay (publicOrg + corp))

        check "upgrade --current plans the repair of an old file" (feeds () = Ok([], [ "arca", Some "1.0.0" ]))

        match preview () with
        | Error errors -> check $"""the repair previews: {String.concat "; " errors}""" false
        | Ok(manifest, plan) ->
            // Offline and without a mirror: the vendored packages are proven again.
            match CurrentUpgrade.apply f.Target manifestPath manifest current sha ctx (ProcessRunner.runProcess f.Target) plan.Digest with
            | Error errors -> check $"""upgrade --current repairs an old file: {String.concat "; " errors}""" false
            | Ok _ -> check "upgrade --current repairs an old file" ((mapped (written f)).ContainsKey "corp")

        check "upgrade --current plans the repair once" (feeds () = Ok([], []))

        let warnings () =
            Manifest.load manifestPath
            |> Result.map (fun manifest -> (Doctor.inspect f.Target manifestPath manifest).Findings |> List.filter (fun finding -> finding.Code = "COND-DOC-NUGET-SOURCES"))
            |> Result.defaultValue []

        check "doctor has no source warning when every source is mapped" (warnings ()).IsEmpty
        write f.User (config (publicOrg + lab) "")
        check "a source only this machine has does not fail verify" (NugetFeed.verify f.Target (release "1.0.0")).IsEmpty

        check
            "doctor warns about a source only this machine has"
            (match warnings () with
             | [ finding ] -> finding.Severity = Doctor.Warning && finding.Detail.Contains "lab"
             | _ -> false))

let run (check: string -> bool -> unit) =
    inherited check
    secrets check
    onlyFromTheFeed check
    repairs check
    if not (OperatingSystem.IsWindows()) then commands check
