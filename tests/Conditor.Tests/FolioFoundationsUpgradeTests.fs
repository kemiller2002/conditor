module FolioFoundationsUpgradeTests

// WI-0055: a repository bootstrapped from the frozen indy-init preset records
// Folio 0.3.0's release asset as `releaseArtifact` in its foundations folio
// capability. `upgrade --current` to a set that selects Folio 0.4.1 refused
// the whole plan, because the foundations edit treated every key other than
// the version as unprovable. Conditor's own descriptor names the release asset
// of each qualified Folio version, so the move is provable: the version and
// the release asset move together, and anything Conditor cannot prove (a
// foreign URL, a sourceCommit, a version without a release asset) is still
// refused.

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open Conditor.Core

let private folioAsset (version: string) =
    $"https://github.com/kemiller2002/folio/releases/download/v{version}/echelon-foundry-print-components-{version}.tgz"

let private indyWebManifest =
    """{"schemaVersion":1,"name":"Indy Web","components":[{"id":"praxis","version":"3.7.2"},{"id":"ordo","version":"1.5.0"},{"id":"percepta","version":"0.1.0"},{"id":"aegis","version":"1.0.0"},{"id":"limen","version":"0.7.1"},{"id":"forma","version":"0.5.0"},{"id":"folio","version":"0.3.0"}],"requirements":[],"execution":{"enabled":false},"scaffold":{"kind":"fsharp-limen-web","name":"Indy Web"}}"""

let private joined (values: string list) = String.concat "; " values

let private withRepository (action: string -> unit) =
    let root = Path.Combine(Path.GetTempPath(), $"conditor-folio-foundations-{Guid.NewGuid():N}")
    Directory.CreateDirectory(Path.Combine(root, ".echelon")) |> ignore

    try
        action root
    finally
        if Directory.Exists root then
            Directory.Delete(root, true)

let private isFoundations (path: string) =
    path.Replace('\\', '/').EndsWith(".echelon/foundations.json", StringComparison.Ordinal)

/// The `.echelon/foundations.json` the indy-init web scaffold writes for
/// Folio 0.3.0.
let private scaffoldedFoundations () =
    let manifestPath = Path.Combine(Path.GetTempPath(), $"conditor-folio-manifest-{Guid.NewGuid():N}.json")
    let target = Path.Combine(Path.GetTempPath(), $"conditor-folio-target-{Guid.NewGuid():N}")

    try
        File.WriteAllText(manifestPath, indyWebManifest)

        Manifest.load manifestPath
        |> Result.bind (Planner.create target Init)
        |> Result.bind (fun plan ->
            plan.Actions
            |> List.tryPick (fun action ->
                match action.Kind, action.Execution with
                | ScaffoldFile, EnsureFile(path, content) when isFoundations path -> Some content
                | _ -> None)
            |> Option.map Ok
            |> Option.defaultValue (Error [ "the scaffold writes no foundations declaration" ]))
    finally
        if File.Exists manifestPath then
            File.Delete manifestPath

/// The capability object `id`, when the declaration has one.
let private capabilityIn (document: JsonNode | null) (id: string) : JsonObject option =
    match document with
    | :? JsonObject as root ->
        match root["capabilities"] with
        | :? JsonObject as capabilities ->
            match capabilities[id] with
            | :? JsonObject as capability -> Some capability
            | _ -> None
        | _ -> None
    | _ -> None

let private stringIn (capability: JsonObject) (key: string) =
    match capability[key] with
    | :? JsonValue as value ->
        match value.TryGetValue<string>() with
        | true, text -> Some text
        | _ -> None
    | _ -> None

let private indented = JsonSerializerOptions(WriteIndented = true, IndentSize = 2)

let run (check: string -> bool -> unit) =
    match scaffoldedFoundations () with
    | Error errors -> check $"WI-0055 the indy-init web scaffold plans: {joined errors}" false
    | Ok foundations ->
        let sourceAsset = folioAsset "0.3.0"
        let targetAsset = folioAsset "0.4.1"

        check
            "WI-0055 fixture: the indy-init scaffold records Folio 0.3.0's release asset in its foundations"
            (capabilityIn (JsonNode.Parse foundations) "folio"
             |> Option.bind (fun folio -> stringIn folio "releaseArtifact") = Some sourceAsset)

        // The regression: the move is planned, not refused.
        withRepository (fun root ->
            let path = Path.Combine(root, WebPackageBinding.FoundationsPath)
            File.WriteAllText(path, foundations)

            match WebPackageBinding.foundationsEdit "'folio' 0.3.0 -> 0.4.1:" root "folio" "0.3.0" "0.4.1" with
            | Error problems ->
                check $"WI-0055 Folio 0.3.0 -> 0.4.1 moves a scaffolded foundations capability: {joined problems}" false
            | Ok None -> check "WI-0055 Folio 0.3.0 -> 0.4.1 plans a foundations edit" false
            | Ok(Some edit) ->
                check "WI-0055 Folio 0.3.0 -> 0.4.1 moves a scaffolded foundations capability" true

                check
                    "WI-0055 the edit names the capability and both versions"
                    (edit.Capability = "folio" && edit.FromVersion = "0.3.0" && edit.ToVersion = "0.4.1")

                check
                    "WI-0055 the edit binds the descriptor-proven release-asset move into the plan digest"
                    ((WebPackageBinding.foundationsDigestLine "foundations" edit).Contains(targetAsset, StringComparison.Ordinal))

                check "WI-0055 planning changes nothing on disk" (File.ReadAllText path = foundations)

                match WebPackageBinding.applyFoundations edit with
                | Error problem -> check $"WI-0055 the folio foundations edit applies: {problem}" false
                | Ok() ->
                    let after = JsonNode.Parse(File.ReadAllText path)
                    let folio = capabilityIn after "folio"

                    check
                        "WI-0055 the folio capability declares 0.4.1 after the move"
                        (folio |> Option.bind (fun capability -> stringIn capability "version") = Some "0.4.1")

                    check
                        "WI-0055 the folio release asset moves to Conditor's 0.4.1 release asset"
                        (folio |> Option.bind (fun capability -> stringIn capability "releaseArtifact") = Some targetAsset)

                    let expected = JsonNode.Parse foundations

                    capabilityIn expected "folio"
                    |> Option.iter (fun capability ->
                        capability["version"] <- JsonValue.Create "0.4.1"
                        capability["releaseArtifact"] <- JsonValue.Create targetAsset)

                    check "WI-0055 the edit changes only folio's version and release asset" (JsonNode.DeepEquals(expected, after))

                    check
                        "WI-0055 re-applying the moved edit verifies rather than refuses (CON-357)"
                        (WebPackageBinding.applyFoundations edit = Ok())

                    check
                        "WI-0055 a moved capability needs no further edit"
                        (WebPackageBinding.foundationsEdit "'folio' 0.3.0 -> 0.4.1:" root "folio" "0.3.0" "0.4.1" = Ok None))

        // Folio 0.4.3 (echelon-registry#130) is a release asset Conditor's
        // descriptor names too: a scaffolded 0.3.0 capability moves straight to
        // it, and a capability already moved to 0.4.1 moves on from there.
        for fromVersion in [ "0.3.0"; "0.4.1" ] do
            withRepository (fun root ->
                let path = Path.Combine(root, WebPackageBinding.FoundationsPath)
                let source = JsonNode.Parse foundations

                capabilityIn source "folio"
                |> Option.iter (fun capability ->
                    capability["version"] <- JsonValue.Create fromVersion
                    capability["releaseArtifact"] <- JsonValue.Create(folioAsset fromVersion))

                File.WriteAllText(path, (source |> Option.ofObj |> Option.map (fun node -> node.ToJsonString indented + "\n") |> Option.defaultValue ""))
                let label = $"'folio' {fromVersion} -> 0.4.3:"

                match WebPackageBinding.foundationsEdit label root "folio" fromVersion "0.4.3" with
                | Ok(Some edit) ->
                    match WebPackageBinding.applyFoundations edit with
                    | Error problem -> check $"Folio {fromVersion} -> 0.4.3 foundations edit applies: {problem}" false
                    | Ok() ->
                        let folio = capabilityIn (JsonNode.Parse(File.ReadAllText path)) "folio"

                        check
                            $"Folio {fromVersion} -> 0.4.3 moves the foundations version and release asset to Conditor's 0.4.3 release asset"
                            (folio |> Option.bind (fun capability -> stringIn capability "version") = Some "0.4.3"
                             && folio |> Option.bind (fun capability -> stringIn capability "releaseArtifact") = Some(folioAsset "0.4.3"))
                | Ok None -> check $"Folio {fromVersion} -> 0.4.3 plans a foundations edit" false
                | Error problems -> check $"Folio {fromVersion} -> 0.4.3 plans a foundations edit: {joined problems}" false)

        // The protective intent: a value Conditor cannot prove is refused.
        let refused label (id: string) (mutate: JsonObject -> unit) (fromVersion: string) (toVersion: string) (needle: string) =
            withRepository (fun root ->
                let document = JsonNode.Parse foundations
                capabilityIn document id |> Option.iter mutate
                let written = document |> Option.ofObj |> Option.map (fun node -> node.ToJsonString indented + "\n")
                File.WriteAllText(Path.Combine(root, WebPackageBinding.FoundationsPath), written |> Option.defaultValue "")
                let edit = "'" + id + "' " + fromVersion + " -> " + toVersion + ":"

                match WebPackageBinding.foundationsEdit edit root id fromVersion toVersion with
                | Error problems ->
                    check
                        $"WI-0055 {label} is refused naming {needle}: {joined problems}"
                        (problems |> List.exists (fun problem -> problem.Contains(needle, StringComparison.Ordinal)))
                | Ok _ -> check $"WI-0055 {label} is refused" false)

        refused
            "a release asset that is not Conditor's 0.3.0 release asset"
            "folio"
            (fun folio -> folio["releaseArtifact"] <- JsonValue.Create "https://example.com/elsewhere/print-components-0.3.0.tgz")
            "0.3.0"
            "0.4.1"
            "releaseArtifact"

        refused
            "a folio capability that also names a sourceCommit"
            "folio"
            (fun folio -> folio["sourceCommit"] <- JsonValue.Create(String.replicate 40 "9"))
            "0.3.0"
            "0.4.1"
            "sourceCommit"

        refused
            "a release asset on a component whose descriptor names none"
            "forma"
            (fun forma -> forma["releaseArtifact"] <- JsonValue.Create "https://example.com/forma-0.5.0.tgz")
            "0.5.0"
            "0.9.0"
            "releaseArtifact"
