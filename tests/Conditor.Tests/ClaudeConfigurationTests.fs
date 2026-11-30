module ClaudeConfigurationTests

// Versioned Claude Code defaults for governed repositories (Praxis issue
// #316, DF-CON-2026-A009): a thin CLAUDE.md only where none exists, and
// `.claude/settings.json` defaults merged additively so a repository's own
// keys and permission entries are never removed.

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open Conditor.Core

let private joined (values: string list) = String.concat "; " values

let private libraryManifest =
    """{"schemaVersion":1,"name":"arca","components":[{"id":"praxis","version":"3.1.4"},{"id":"ordo","version":"1.4.0"}],"requirements":[],"execution":{"enabled":false},"scaffold":{"kind":"fsharp-nuget-library","name":"Arca"}}"""

let private withTarget (action: string -> unit) =
    let target = Path.Combine(Path.GetTempPath(), $"conditor-claude-{Guid.NewGuid():N}")
    Directory.CreateDirectory target |> ignore

    try
        action target
    finally
        if Directory.Exists target then
            Directory.Delete(target, true)

let private planFor (target: string) =
    let path = Path.Combine(Path.GetTempPath(), $"conditor-claude-{Guid.NewGuid():N}.json")

    try
        File.WriteAllText(path, libraryManifest)
        Manifest.load path |> Result.bind (Planner.create target Init)
    finally
        if File.Exists path then
            File.Delete path

/// Plans init and executes only its scaffold actions (no lifecycle
/// processes, no lock).
let private scaffold (target: string) : Result<unit, string list> =
    planFor target
    |> Result.bind (fun plan ->
        let files =
            { plan with
                Operation = Verify
                Actions = plan.Actions |> List.filter (fun action -> action.Kind = ScaffoldFile) }

        let refuse _ _ =
            { ExitCode = 1
              StandardOutput = ""
              StandardError = "no process may run in this test" }

        Installer.executeWithSignalsUsing refuse target "conditor.json" files |> Result.map ignore)

let private settingsPath target = Path.Combine(target, ".claude", "settings.json")
let private entryPath target = Path.Combine(target, "CLAUDE.md")

let private strings (node: JsonNode | null) =
    match node with
    | :? JsonArray as array ->
        array
        |> Seq.choose (fun item ->
            match item with
            | :? JsonValue as value ->
                match value.TryGetValue<string>() with
                | true, text -> Option.ofObj text
                | _ -> None
            | _ -> None)
        |> List.ofSeq
    | _ -> []

let private settingsOf target : JsonObject option =
    match JsonNode.Parse(File.ReadAllText(settingsPath target)) with
    | :? JsonObject as root -> Some root
    | _ -> None

let private textOf (node: JsonNode | null) =
    match node with
    | :? JsonValue as value ->
        match value.TryGetValue<string>() with
        | true, text -> Option.ofObj text
        | _ -> None
    | _ -> None

let private denies (root: JsonObject) =
    match root["permissions"] with
    | :? JsonObject as permissions -> strings permissions["deny"]
    | _ -> []

let private allows (root: JsonObject) =
    match root["permissions"] with
    | :? JsonObject as permissions -> strings permissions["allow"]
    | _ -> []

let private snapshot (target: string) =
    Directory.GetFiles(target, "*", SearchOption.AllDirectories)
    |> Array.sort
    |> Array.map (fun path -> Path.GetRelativePath(target, path), File.ReadAllBytes path)
    |> Array.toList

let private runPure (check: string -> bool -> unit) =
    let defaults = ClaudeDefaults.settings

    match JsonNode.Parse defaults with
    | :? JsonObject as root ->
        check "Claude defaults select the sonnet model" (textOf root["model"] = Some "sonnet")

        check
            "Claude defaults deny reads of secrets and generated output"
            ([ "Read(./.env)"; "Read(./.env.*)"; "Read(./**/node_modules/**)"; "Read(./**/bin/**)"; "Read(./**/obj/**)"; "Read(./**/*.min.js)" ]
             |> List.forall (fun rule -> denies root |> List.contains rule))

        let evidence = [ "csv"; "jsonl"; "lock"; "log"; "requirements"; "package-lock.json" ]

        check
            "Claude defaults never deny CSV, JSONL, lockfiles, logs or generated requirements"
            (denies root
             |> List.forall (fun (rule: string) -> evidence |> List.forall (fun word -> not (rule.Contains(word, StringComparison.OrdinalIgnoreCase)))))
    | _ -> check "Claude defaults are a JSON object" false

    check "a fresh merge writes the defaults" (ManagedJson.ensure ".claude/settings.json" None defaults = Ok(Some defaults))
    check "merging the defaults into themselves changes nothing" (ManagedJson.ensure ".claude/settings.json" (Some defaults) defaults = Ok None)

    let local =
        """{
  "model": "opus",
  "env": { "FEATURE": "1" },
  "permissions": {
    "allow": [ "Bash(make *)" ],
    "deny": [ "Read(./secrets/**)", "Read(./.env)" ]
  },
  "hooks": { "Stop": [] }
}
"""

    match ManagedJson.ensure ".claude/settings.json" (Some local) defaults with
    | Ok(Some merged) ->
        match JsonNode.Parse merged with
        | :? JsonObject as root ->
            check "a merge keeps the repository's own model" (textOf root["model"] = Some "opus")
            check "a merge keeps the repository's own keys" (root.ContainsKey "env" && root.ContainsKey "hooks")
            check "a merge keeps the repository's allow entries" (allows root = [ "Bash(make *)" ])

            check
                "a merge keeps local deny entries first, unions the defaults, and adds no duplicate"
                (denies root = "Read(./secrets/**)" :: "Read(./.env)" :: (ClaudeDefaults.readDenies |> List.filter ((<>) "Read(./.env)")))

            check "a merged file is a fixed point of the merge" (ManagedJson.ensure ".claude/settings.json" (Some merged) defaults = Ok None)
        | _ -> check "a merge yields a JSON object" false
    | other -> check $"a merge with local entries rewrites the file: {other}" false

    check
        "a settings file that is not a JSON object is refused, never overwritten"
        (match ManagedJson.ensure ".claude/settings.json" (Some "[1, 2") defaults with
         | Error _ -> true
         | Ok _ -> false)

let run (check: string -> bool -> unit) =
    runPure check

    // Fresh install.
    withTarget (fun target ->
        match scaffold target with
        | Error errors -> check $"Claude defaults install into a fresh repository: {joined errors}" false
        | Ok() ->
            check "a fresh install writes the thin CLAUDE.md entry point" (File.ReadAllText(entryPath target) = ClaudeDefaults.entryPoint)

            check
                "the CLAUDE.md entry point points to AGENTS.md"
                (ClaudeDefaults.entryPoint.Contains("[`AGENTS.md`](AGENTS.md)", StringComparison.Ordinal))

            check "a fresh install writes the Claude settings defaults" (File.ReadAllText(settingsPath target) = ClaudeDefaults.settings)

            // Re-run idempotency: a second init changes no byte.
            let before = snapshot target

            match scaffold target with
            | Error errors -> check $"a second install succeeds: {joined errors}" false
            | Ok() -> check "a second install is idempotent: no file changes" (snapshot target = before)

            // A repository at the defaults is at its declared state: upgrade's
            // established-scaffold check sees no pending settings change.
            match Manifest.parseText libraryManifest |> Result.bind (Planner.scaffoldPlan target) with
            | Error errors -> check $"plans the installed scaffold: {joined errors}" false
            | Ok changes ->
                check
                    "an installed repository plans no Claude settings change"
                    (changes |> List.forall (fun (path, _) -> path <> ClaudeDefaults.SettingsPath)))

    // A repository with its own CLAUDE.md and settings.
    withTarget (fun target ->
        let ownEntry = "# Our agents\n\nSee CONTRIBUTING.md.\n"
        File.WriteAllText(entryPath target, ownEntry)
        Directory.CreateDirectory(Path.Combine(target, ".claude")) |> ignore

        File.WriteAllText(
            settingsPath target,
            """{"model":"opus","permissions":{"allow":["Bash(make *)"],"deny":["Read(./secrets/**)"]},"env":{"FEATURE":"1"}}"""
        )

        match scaffold target with
        | Error errors -> check $"Claude defaults merge into an existing configuration: {joined errors}" false
        | Ok() ->
            check "an existing CLAUDE.md is never touched" (File.ReadAllText(entryPath target) = ownEntry)

            match settingsOf target with
            | None -> check "merged settings stay a JSON object" false
            | Some root ->
                check "existing settings keep their own model" (textOf root["model"] = Some "opus")
                check "existing settings keep their own keys" (root.ContainsKey "env")
                check "existing settings keep their own allow entries" (allows root = [ "Bash(make *)" ])

                check
                    "existing settings keep their own deny entries and gain every default deny"
                    (denies root = "Read(./secrets/**)" :: ClaudeDefaults.readDenies)

            let before = snapshot target

            match scaffold target with
            | Error errors -> check $"re-running over merged settings succeeds: {joined errors}" false
            | Ok() -> check "re-running over merged settings is idempotent" (snapshot target = before))

    // An earlier action (for example `praxis init`) writes CLAUDE.md after
    // planning: the entry point is kept, never an error (empty-repository smoke).
    withTarget (fun target ->
        match planFor target with
        | Error errors -> check $"plans before CLAUDE.md exists: {joined errors}" false
        | Ok plan ->
            let written = "# Claude Code entry point\n\nRead and follow AGENTS.md.\n"
            File.WriteAllText(entryPath target, written)

            let files =
                { plan with
                    Operation = Verify
                    Actions = plan.Actions |> List.filter (fun action -> action.Kind = ScaffoldFile) }

            let refuse _ _ =
                { ExitCode = 1
                  StandardOutput = ""
                  StandardError = "no process may run in this test" }

            match Installer.executeWithSignalsUsing refuse target "conditor.json" files with
            | Error errors -> check $"a CLAUDE.md written after planning does not stop the install: {joined errors}" false
            | Ok _ -> check "a CLAUDE.md written after planning is kept as it is" (File.ReadAllText(entryPath target) = written))

    // A settings file Conditor cannot merge is refused at plan time.
    withTarget (fun target ->
        Directory.CreateDirectory(Path.Combine(target, ".claude")) |> ignore
        File.WriteAllText(settingsPath target, "not json")

        match planFor target with
        | Ok _ -> check "an unmergeable settings file refuses the plan" false
        | Error errors ->
            check
                "an unmergeable settings file refuses the plan and names the file"
                (errors |> List.exists (fun error -> error.Contains(".claude/settings.json", StringComparison.Ordinal)))

            check "a refused plan leaves the settings file unchanged" (File.ReadAllText(settingsPath target) = "not json"))
