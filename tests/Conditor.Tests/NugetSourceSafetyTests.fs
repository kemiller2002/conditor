module NugetSourceSafetyTests

// What the committed mapping does to other machines, what a source name may
// reveal, and the messages people act on (docs/nuget-feed-contract.md). The
// commands are run as people run them. Everything here is synthetic.

open System
open System.IO
open System.Text
open Conditor.Core
open Conditor.Core.Workstation
open NugetSourcesTests

let private repository (f: Fixture) = Path.Combine(f.Target, "nuget.config")
let private joined (lines: string list) = String.concat "\n" lines

/// The error of a refused set-up, or "" when it was not refused.
let private refusalOf f =
    match ensure f with
    | Ok() -> ""
    | Error errors -> joined errors

/// A personal mapping must not reach other machines in a form that stops
/// their packages from restoring.
let private otherMachines (check: string -> bool -> unit) =
    let gives label (user: string) (own: string option) expected =
        withFixture (fun f ->
            write f.User user
            own |> Option.iter (write (repository f))
            let refusal = refusalOf f
            check $"{label}: {refusal}" (refusal = "" && mapped (written f) = Map.ofList ((NugetFeed.SourceKey, [ packageId ]) :: expected))
            let text = written f
            check $"{label}: a second run changes nothing" ((ensure f).IsOk && written f = text))

    let refuses label (user: string) (own: string option) (part: string) =
        withFixture (fun f ->
            write f.User user
            own |> Option.iter (write (repository f))
            let before = written f
            let refusal = refusalOf f
            check $"{label} is refused with a way forward" (refusal.Contains part && refusal.Contains f.User && refusal.Contains "packageSourceMapping")
            check $"{label} changes nothing" (written f = before))

    let onlyCorp = mapping (maps "corp" everything)
    let gallery = source "NuGet" "https://api.nuget.org/v3/index.json"
    let both = [ "nuget.org", everything; "corp", everything ]
    gives "a personal mapping without any nuget.org source" (config ("<clear />" + corp) onlyCorp) None both
    gives "a personal mapping beside a disabled nuget.org" (config (publicOrg + corp) (onlyCorp + disabled "nuget.org")) None both
    gives "a personal mapping of nuget.org under another name" (config (gallery + corp) (mapping (maps "NuGet" [ "*"; "Public.*" ] + maps "corp" [ "Corp.*" ]))) None [ "NuGet", [ "*"; "Public.*" ]; "nuget.org", [ "*"; "Public.*" ]; "corp", [ "Corp.*" ] ]
    gives "a mapping of nuget.org where there is none" (config corp (mapping (maps "nuget.org" [ "Public.*" ] + maps "corp" everything))) None [ "nuget.org", [ "Public.*"; "*" ]; "corp", everything ]
    gives "a personal mapping, and a repository that inherits no source" (config corp onlyCorp) (Some(config ("<clear />" + corp) "")) [ "corp", everything ]
    gives "nuget.org under another name, without a mapping" (config (gallery + corp) "") None [ "NuGet", everything; "corp", everything; "nuget.org", everything ]

    refuses "a personal mapping that leaves out nuget.org" (config (publicOrg + corp) onlyCorp) None "nuget.org"
    refuses "a personal mapping that narrows nuget.org" (config (publicOrg + corp) (mapping (maps "corp" everything + maps "nuget.org" [ "Public.*" ]))) None "nuget.org"
    refuses "a personal mapping that leaves out nuget.org under another name" (config (gallery + corp) onlyCorp) None "'NuGet'"
    let mine = Some(config ("<clear />" + publicOrg + lab) "")
    gives "sources of the repository that only this machine disables" (config corp (disabled "nuget.org")) mine [ "lab", everything; "nuget.org", everything ]
    gives "the same with a personal mapping" (config corp (mapping (maps "corp" everything + maps "lab" [ "Lab.*" ]) + disabled "nuget.org")) mine [ "corp", everything; "lab", [ "Lab.*" ]; "nuget.org", everything ]
    refuses "a personal mapping that narrows the repository's nuget.org" (config corp (mapping (maps "lab" everything + maps "nuget.org" [ "Public.*" ]))) mine "nuget.org"

    let mirror = source "nuget.org" "https://mirror.test/v3/index.json"
    let twoFeeds = mapping (maps "nuget.org" everything + maps "NuGet" [ "Public.*" ])
    gives "one public feed under two names" (config (publicOrg + gallery) twoFeeds) None [ "NuGet", [ "Public.*" ]; "nuget.org", [ "*"; "Public.*" ] ]
    refuses "a public feed beside a mirror that does not serve its packages" (config (mirror + gallery) twoFeeds) None "'NuGet'"
    refuses "a personal mapping that leaves out a source of the repository" (config (publicOrg + corp) (mapping (maps "corp" everything + maps "nuget.org" everything))) (Some(config lab "")) "'lab'"

/// A token can be anywhere in an address, so a name that may be one is
/// neither written nor printed.
let private names (check: string -> bool -> unit) =
    let secret = "synthetic-token"

    for key in [ $"https://feeds.test/{secret}/index.json"; $"user:{secret}@feeds.test" ] do
        withFixture (fun f ->
            write f.User (config (publicOrg + source key "https://feeds.test/x") "")
            let refusal = refusalOf f
            check $"an inherited source with an address for a name is refused, unprinted ({key[..4]})" (refusal.Contains "plain name" && not (refusal.Contains secret))
            check $"that refusal writes nothing ({key[..4]})" (not (Directory.Exists(Path.Combine(f.Target, "vendor")))))

        // The repository's file already holds the name.
        for label, text in [ "a", config; "an old", (fun sources _ -> oldWay sources) ] do
            withFixture (fun f ->
                write (repository f) (text (publicOrg + source key "https://feeds.test/x") "")
                let shown = NugetFeed.plannedSources f.Target |> NugetFeed.plannedText |> Option.defaultValue secret
                check $"{label} repository file's own address name is mapped, unprinted ({key[..4]})" (refusalOf f = "" && (mapped (written f)).ContainsKey key && not (shown.Contains secret)))

        withFixture (fun f ->
            write (repository f) (oldWay (publicOrg + source key "https://feeds.test/x"))
            let problems = NugetFeed.verify f.Target (release "1.0.0") |> joined
            check $"verify reports such a source without printing it ({key[..4]})" (problems.Contains "leaves out" && not (problems.Contains secret))
            write (repository f) (config publicOrg (mapping (maps key [ packageId ] + maps "nuget.org" everything)))
            let conflicts = refusalOf f + joined (NugetFeed.verify f.Target (release "1.0.0"))
            check $"a conflict with such a source does not print it ({key[..4]})" (conflicts.Contains "already maps" && not (conflicts.Contains secret)))

        withFixture (fun f ->
            ensure f |> ignore
            write f.User (config (publicOrg + source key "https://feeds.test/x") "")
            let text = written f
            check $"a machine's own source with such a name does not stop a set-up repository ({key[..4]})" ((ensure f).IsOk && written f = text)
            write f.User (config publicOrg (mapping (maps key [ packageId ])))
            let problems = NugetFeed.verify f.Target (release "1.0.0") |> joined
            check $"an inherited conflict does not print it ({key[..4]})" (problems.Contains packageId && not (problems.Contains secret)))

    withFixture (fun f ->
        write f.User (config (publicOrg + source "team-feed@Release" "https://feeds.test/x") "")
        let shown = NugetFeed.plannedSources f.Target |> NugetFeed.plannedText |> Option.defaultValue ""
        check "the name of a feed view is mapped and printed" (refusalOf f = "" && (mapped (written f)).ContainsKey "team-feed@Release" && shown.Contains "'team-feed@Release'"))

    for path, key in List.allPairs [ (fun f -> f.User); repository ] [ " corp"; "corp "; "" ] do
        withFixture (fun f ->
            write (path f) (config (publicOrg + source key "https://corp.test/v3/index.json") "")
            check $"a source named '{key}' is refused, because no mapping matches it" ((refusalOf f).Contains "white space"))

/// What .NET makes of one key twice in a file, checked against its SDK.
let private duplicates (check: string -> bool -> unit) =
    let elsewhere = source "nuget.org" "https://mirror.test/v3/index.json"
    let declaresPublic text = (written text).Contains "api.nuget.org"

    for label, arrange, expected in
        [ "the last one in a parent file", (fun f -> write f.User (config "" ""); write f.Parent (config (publicOrg + elsewhere) "")), false
          "the last one in a parent file, nuget.org", (fun f -> write f.User (config "" ""); write f.Parent (config (elsewhere + publicOrg) "")), true
          "the first one in the farthest file", (fun f -> write f.User (config (publicOrg + elsewhere) "")), true
          "the first one in the farthest file, a mirror", (fun f -> write f.User (config (elsewhere + publicOrg) "")), false ] do
        withFixture (fun f ->
            arrange f
            check $"of two sources with one key, {label} counts" ((ensure f).IsOk && declaresPublic f = expected))

let private links (check: string -> bool -> unit) =
    withFixture (fun f ->
        write f.Parent (config lab "")
        let link = Path.Combine(f.Root, "links")
        write (Path.Combine(link, "nuget.config")) (config corp "")
        Directory.CreateSymbolicLink(Path.Combine(link, "repo"), f.Target) |> ignore
        let result = NugetFeed.ensure (fun package -> Ok(Encoding.UTF8.GetBytes $"fixture {package.Version}")) (Path.Combine(link, "repo")) None (release "1.0.0")
        let keys = mapped (written f)
        check "a linked target inherits from the folder it is in" (result.IsOk && keys.ContainsKey "lab" && not (keys.ContainsKey "corp")))

/// Each guard here once had no test that failed without it.
let private guards (check: string -> bool -> unit) =
    withFixture (fun f ->
        ensure f |> ignore
        write f.User (config (publicOrg + corp + lab) (mapping (maps "corp" [ "Corp.*" ])))
        write (configPath f) (oldWay publicOrg)
        let text = written f
        check "a source an inherited mapping leaves out is not mapped" ((ensure f).IsOk && not ((mapped (written f)).ContainsKey "lab"))
        check "nor reported" ((NugetFeed.lostSources f.Target).Inherited.IsEmpty && text.Contains "echelon-vendor"))

    withFixture (fun f ->
        write (repository f) (oldWay (publicOrg + source "gallery" "https://www.nuget.org/api/v2/" + corp + source "twin" "https://api.nuget.org/v3/index.json"))
        let lost = (NugetFeed.lostSources f.Target).Declared
        check "a source with the address of a mapped one is still searched" (lost = [ "corp" ]))

    withFixture (fun f ->
        let folder = Path.Combine(Path.GetDirectoryName f.User |> Option.ofObj |> Option.defaultValue "", "config")
        write (Path.Combine(folder, "extra.config")) (config lab "")
        check "the user's additional configuration files are read" ((ensure f).IsOk && (mapped (written f)).ContainsKey "lab"))

    withFixture (fun f ->
        ensure f |> ignore
        let package = (release "1.0.0").Packages.Head
        let fetch = NugetFeed.fetchVendored f.Target (fun _ -> Error "fetched")
        check "a vendored package with the Registry's bytes is used again" (fetch package).IsOk
        File.WriteAllText(Path.Combine(f.Target, NugetFeed.packagePath package), "changed")
        check "a changed vendored package is fetched again" (fetch package = Error "fetched"))

    withFixture (fun f ->
        write f.Parent (oldWay publicOrg)
        let refusal = refusalOf f
        check "a repository inside another one with a feed is told how to go on" (refusal.Contains f.Parent && refusal.Contains "worktree" && refusal.Contains "<clear />" && refusal.Contains "api.nuget.org")
        // The way forward the message gives.
        write (repository f) (config ("<clear />" + publicOrg) "")
        check "and following it works" ((ensure f).IsOk && (mapped (written f)).ContainsKey "nuget.org"))

let private cli (f: Fixture) (arguments: string list) =
    let output = DirectoryInfo(Path.TrimEndingDirectorySeparator AppContext.BaseDirectory)
    let framework, configuration = output.Name, output.Parent |> Option.ofObj |> Option.map _.Name |> Option.defaultValue ""

    let rec root (directory: DirectoryInfo | null) =
        match directory with
        | null -> failwith "repository root not found"
        | known when File.Exists(Path.Combine(known.FullName, "Conditor.slnx")) -> known.FullName
        | known -> root known.Parent

    let command = Path.Combine(root output, "src", "Conditor.Cli", "bin", configuration, framework, "conditor.dll")
    let result = ProcessRunner.runProcess f.Target "dotnet" (command :: arguments @ [ "--target"; f.Target ])
    result.ExitCode, result.StandardOutput + result.StandardError

let private commands (check: string -> bool -> unit) =
    withFixture (fun f ->
        let _, current, sha = declareFeed f
        let mirror = Path.Combine(f.Root, "mirror")
        write (Path.Combine(mirror, $"{packageId}.1.0.0.nupkg")) "fixture 1.0.0"
        let before = Environment.GetEnvironmentVariable "CONDITOR_ARTIFACT_MIRROR"
        Environment.SetEnvironmentVariable("CONDITOR_ARTIFACT_MIRROR", mirror)

        try
            write f.User (config (publicOrg + corp) "")
            let names (part: string) (text: string) = text.Contains part && text.Contains "'corp'" && text.Contains "commit"
            let planCode, plan = cli f [ "plan" ]
            check "the plan names the sources it will write" (planCode = 0 && names "stay searched" plan)
            let initCode, init = cli f [ "init" ]
            check $"init names the sources it wrote: {init}" (initCode = 0 && names "stay searched" (init.Substring(max 0 (init.IndexOf "Conditor plan") + 13)) && init.Split("stay searched").Length = 3)
            check "a second init names none" (not ((snd (cli f [ "init" ])).Contains "stay searched"))

            // Following the advice of verify clears its message.
            write (configPath f) (oldWay (publicOrg + lab))
            let verifyCode, verify = cli f [ "verify" ]
            check "verify fails and advises conditor upgrade" (verifyCode = 4 && verify.Contains "'lab'" && verify.Contains "conditor upgrade")
            check "verify says what mapping widens and how to keep a restriction" (verify.Contains "every package there too" && verify.Contains "disabledPackageSources" && verify.Contains "Company.*")
            let previewCode, preview = cli f [ "upgrade"; "--check" ]
            check "upgrade --check names the sources and changes nothing" (previewCode = 0 && preview.Contains "'lab'" && not ((mapped (written f)).ContainsKey "lab"))

            // The authorized plan names its sources, in its digest too.
            let currentUpgrade () = cli f [ "upgrade"; "--current"; "--check"; "--resolved-set"; current; "--resolved-set-sha256"; sha; "--home"; Path.Combine(f.Root, "home") ]
            let digest (text: string) = text.Substring(text.LastIndexOf "--authorize")
            let firstCode, first = currentUpgrade ()
            check $"upgrade --current names the sources: {first}" (firstCode = 0 && names "stay searched" first && first.Contains "'lab'")
            write f.User (config (publicOrg + corp + source "later" "../later") "")
            let _, second = currentUpgrade ()
            check "a source added after --check changes the plan digest" (second.Contains "'later'" && digest first <> digest second)

            let upgradeCode, upgrade = cli f [ "upgrade" ]
            check $"upgrade maps the sources and names them: {upgrade}" (upgradeCode = 0 && names "stay searched" upgrade && upgrade.Contains "'lab'")
            check "then verify passes" (fst (cli f [ "verify" ]) = 0)

            // The same for a source only this machine has.
            write f.User (config (publicOrg + corp + source "mine" "../mine") "")
            let doctor () = snd (cli f [ "doctor" ])
            let warning = doctor ()
            check "doctor warns and advises conditor upgrade" (warning.Contains "COND-DOC-NUGET-SOURCES" && warning.Contains "'mine'" && warning.Contains "'conditor upgrade'")
            check "upgrade maps it" (fst (cli f [ "upgrade" ]) = 0 && (mapped (written f)).ContainsKey "mine")
            check "then doctor does not warn" (not ((doctor ()).Contains "COND-DOC-NUGET-SOURCES"))

            write f.User (config (publicOrg + source "https://feeds.test/synthetic-token/index.json" "https://feeds.test/x") "")
            let unwritable = doctor ()
            check "doctor asks for a plain name first, without printing the name" (unwritable.Contains "plain name" && not (unwritable.Contains "synthetic-token"))
            check "such a source does not stop upgrade" (fst (cli f [ "upgrade" ]) = 0)

            write f.User (config (publicOrg + corp) "")
            write (configPath f) (oldWay (publicOrg + lab))
            let repairCode, repair = cli f [ "repair" ]
            check "repair maps the sources and names them" (repairCode = 0 && names "stay searched" repair)
        finally
            Environment.SetEnvironmentVariable("CONDITOR_ARTIFACT_MIRROR", before))

/// What the commands say and leave behind, beyond the plain case.
let private outcomes (check: string -> bool -> unit) =
    let withMirror (bytes: string) (action: Fixture -> string -> unit) =
        withFixture (fun f ->
            let manifestPath, _, _ = declareFeed f
            let mirror = Path.Combine(f.Root, "mirror")
            write (Path.Combine(mirror, $"{packageId}.1.0.0.nupkg")) bytes
            let before = Environment.GetEnvironmentVariable "CONDITOR_ARTIFACT_MIRROR"
            Environment.SetEnvironmentVariable("CONDITOR_ARTIFACT_MIRROR", mirror)

            try
                action f manifestPath
            finally
                Environment.SetEnvironmentVariable("CONDITOR_ARTIFACT_MIRROR", before))

    let good = "fixture 1.0.0"
    let vendored f = Path.Combine(f.Target, "vendor", "nuget", $"{packageId}.1.0.0.nupkg")

    withMirror good (fun f _ ->
        write f.User (config (publicOrg + corp) (mapping (maps "corp" [ "Microsoft.*" ] + maps "nuget.org" everything)))
        let warns (text: string) = text.Contains "'corp' (Microsoft.*)" && text.Contains "on every machine"
        check "the plan warns about copied patterns" (warns (snd (cli f [ "plan" ])))
        let init = snd (cli f [ "init" ])
        check "init warns about copied patterns" (init.Contains "now maps" && warns (init.Substring(init.IndexOf "now maps"))))

    withMirror good (fun f _ ->
        write f.User (config (publicOrg + corp) "")
        check "no pattern, no such warning" (not ((snd (cli f [ "init" ])).Contains "on every machine")))

    // A requirement that cannot be proven fails upgrade after the feed step.
    withMirror good (fun f manifestPath ->
        let commit = String.replicate 40 "a"
        let requirement = $"\"requirements\": [ {{ \"id\": \"spec\", \"source\": {{ \"repository\": \"example/spec\", \"commit\": \"{commit}\", \"path\": \"SPEC.md\" }}, \"targetPath\": \"SPEC.md\" }} ]"
        write manifestPath ((File.ReadAllText manifestPath).Replace("\"requirements\": []", requirement))
        write (Path.Combine(f.Target, "SPEC.md")) "drifted"
        LockFile.write f.Target manifestPath { ProjectName = "consumer"; Operation = Init; Components = []; Actions = [] } |> ignore
        write (repository f) (oldWay (publicOrg + corp))
        write (vendored f) "changed"
        let text = written f
        let code, output = cli f [ "upgrade"; "--offline" ]
        check $"a failed upgrade puts the feed files back and says so: {output}" (code = 9 && written f = text && File.ReadAllText(vendored f) = "changed" && not (File.Exists(Path.Combine(f.Target, "vendor/nuget/arca.lock"))) && output.Contains "spec" && output.Contains "as they were")
        check "a failed upgrade does not claim a change" (not (output.Contains "now maps")))

    withMirror "wrong bytes" (fun f _ ->
        write (repository f) (config (publicOrg + corp) "")
        let text = written f
        let code, output = cli f [ "init" ]
        check "a failed feed step does not claim a change" (code = 4 && written f = text && output.Contains "will map" && not (output.Contains "now maps") && not (output.Contains "as they were")))

    withMirror good (fun f _ ->
        write f.User (config publicOrg "")
        check "a first init replaces nothing" (not ((snd (cli f [ "init" ])).Contains "did not match"))
        write (vendored f) "changed"
        let output = snd (cli f [ "repair" ])
        check "replacing a changed vendored package is said" (output.Contains $"Replaced vendor/nuget/{packageId}.1.0.0.nupkg" && output.Contains "did not match" && File.ReadAllText(vendored f) = good))

let run (check: string -> bool -> unit) =
    otherMachines check
    names check
    duplicates check
    guards check

    if not (OperatingSystem.IsWindows()) then
        links check
        commands check
        outcomes check
