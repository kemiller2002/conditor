module ShellStepTests

open System
open System.IO
open System.Security.Cryptography
open Conditor.Core

/// The shell Conditor ships, run as its host runs it: steps of scaffolded and
/// repository workflows under GitHub's `bash --noprofile --norc -eo pipefail`,
/// and the Unix installer against a local release directory. Every tool,
/// credential and home here is synthetic.

let private withDirectory action =
    let directory = Path.Combine(Path.GetTempPath(), $"conditor-shell-{Guid.NewGuid():N}")
    Directory.CreateDirectory directory |> ignore

    try
        action directory
    finally
        Directory.Delete(directory, true)

let private repositoryRoot () =
    let rec up (directory: DirectoryInfo | null) =
        match directory with
        | null -> failwith "Conditor.slnx not found above the test assembly"
        | d when File.Exists(Path.Combine(d.FullName, "Conditor.slnx")) -> d.FullName
        | d -> up d.Parent

    up (DirectoryInfo AppContext.BaseDirectory)

let private write (root: string) (relative: string) (text: string) =
    let path = Path.Combine(root, relative)
    Directory.CreateDirectory(Path.GetDirectoryName path |> nonNull) |> ignore
    File.WriteAllText(path, text)
    path

let private executable (path: string) =
    File.SetUnixFileMode(path, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)

let private indent (line: string) = line.Length - line.TrimStart().Length

/// The indented lines under the first `key` line of a step.
let private block (key: string) (step: string list) =
    match step |> List.skipWhile (fun line -> line.Trim() <> key) with
    | [] -> []
    | head :: rest ->
        let body = rest |> List.takeWhile (fun line -> line.Trim() = "" || indent line > indent head)
        let margin = body |> List.filter (fun line -> line.Trim() <> "") |> List.map indent |> List.min
        body |> List.map (fun line -> if line.Length >= margin then line.Substring margin else "")

/// The environment and script of one named step.
let private step (name: string) (workflow: string) =
    let lines =
        workflow.Replace("\r\n", "\n").Split '\n'
        |> List.ofArray
        |> List.skipWhile (fun line -> line.Trim() <> $"- name: {name}")

    let own =
        lines.Head
        :: (lines.Tail |> List.takeWhile (fun line -> line.Trim() = "" || indent line > indent lines.Head))

    let environment =
        block "env:" own
        |> List.filter (fun line -> line.Contains ": ")
        |> List.map (fun line -> let at = line.IndexOf ": " in line.Substring(0, at), line.Substring(at + 2))

    environment, block "run: |" own |> String.concat "\n"

/// Runs a script as GitHub runs `shell: bash`.
let private githubBash (directory: string) (environment: (string * string) list) (script: string) =
    let path = write directory ".step.sh" script
    let variables = environment |> List.map (fun (name, value) -> $"{name}={value}")
    ProcessRunner.runProcess directory "env" (variables @ [ "bash"; "--noprofile"; "--norc"; "-eo"; "pipefail"; path ])

let private scaffolded (components: string) (kind: string) (path: string) =
    withDirectory (fun directory ->
        let manifest =
            write directory "conditor.json" $$$"""{"schemaVersion":1,"name":"app","components":[{{{components}}}],"requirements":[],"execution":{"enabled":false},"scaffold":{"kind":"{{{kind}}}","name":"App"}}"""

        match Manifest.load manifest |> Result.bind (Planner.create directory Init) with
        | Error errors -> failwith (String.concat "; " errors)
        | Ok plan ->
            plan.Actions
            |> List.pick (fun action ->
                match action.Execution with
                | EnsureFile(file, content) when file = path -> Some content
                | _ -> None))

let private webWorkflow =
    scaffolded """{"id":"limen","version":"0.7.1"},{"id":"aegis","version":"1.0.0"}""" "fsharp-limen-web"

let private testStep (check: string -> bool -> unit) =
    let _, script = webWorkflow ".github/workflows/build-and-test.yml" |> step "Test"

    let runWith (output: string) (exitCode: int) =
        withDirectory (fun directory ->
            write directory "bin/dotnet" $"#!/bin/sh\nprintf '%%s\\n' '{output}'\nexit {exitCode}\n" |> executable
            let path = Path.Combine(directory, "bin") + ":" + Environment.GetEnvironmentVariable "PATH"
            githubBash directory [ "PATH", path ] script)

    let failing = runWith "Failed Orders.total is wrong. Failed: 1, Passed: 4" 3
    check "a failing scaffolded test step prints the test output" (failing.StandardOutput.Contains "Failed Orders.total is wrong")
    check "a failing scaffolded test step keeps the exit code of dotnet test" (failing.ExitCode = 3)
    check "a passing scaffolded test step passes" ((runWith "Passed! - Failed: 0, Passed: 4, Skipped: 0" 0).ExitCode = 0)
    let empty = runWith "Failed: 0, Passed: 0, Skipped: 0" 0
    check "a scaffolded test step in which no test passed fails and says so" (empty.ExitCode = 1 && empty.StandardOutput.Contains "No test passed")

let private credentialScan (check: string -> bool -> unit) =
    let _, script = webWorkflow ".github/workflows/deploy-pages.yml" |> step "Scan the site for credentials"
    let deployKey = "github_pat_" + String.replicate 30 "A"
    let other = "ghp_" + String.replicate 30 "B"

    let scan (key: string) (files: (string * string) list) =
        withDirectory (fun directory ->
            ("dist/index.html", "ok") :: files |> List.iter (fun (path, text) -> write directory path text |> ignore)
            githubBash directory [ "DATA_ACCESS_KEY_CAUSA", key ] script)

    let connection (key: string) = "dist/deploy-connection.json", $$$"""{"connection":{"key":"{{{key}}}"}}"""
    let documented = scan deployKey [ connection deployKey ]
    check "the credential scan passes the documented test deployment" (documented.ExitCode = 0 && documented.StandardOutput.Contains "Credential scan: PASS")
    check "the credential scan passes a site without a connection" ((scan "" []).ExitCode = 0)
    check "the credential scan passes a connection file that holds no token literal" ((scan deployKey [ connection "" ]).ExitCode = 0)

    let second = scan deployKey [ "dist/deploy-connection.json", $"{deployKey}\n{other}" ]
    check "the credential scan refuses a second credential in the connection file and says so" (second.ExitCode = 1 && second.StandardOutput.Contains "a credential other than the deploy key")

    let outside = scan deployKey [ connection deployKey; "dist/app.js", deployKey ]
    check "the credential scan refuses the deploy key anywhere else and names the file" (outside.ExitCode = 1 && outside.StandardOutput.Contains "file=dist/app.js")
    check "the credential scan never prints a credential" (not ((second.StandardOutput + outside.StandardOutput).Contains deployKey) && not (second.StandardOutput.Contains other))

let private remoteSummary (check: string -> bool -> unit) =
    withDirectory (fun directory ->
        let environment, script =
            File.ReadAllText(Path.Combine(repositoryRoot (), ".github/workflows/remote-execute-codex.yml")) |> step "Summary"

        // Actions replaces every expression before the shell sees the script.
        let render (text: string) =
            [ "github.repository_owner", "example"; "inputs.target_repository", "app"; "inputs.branch", "main"; "inputs.mode", "start" ]
            |> List.fold (fun (rendered: string) (name, value) -> rendered.Replace($$$"""${{ {{{name}}} }}""", value)) text

        let state = "touch RAN"
        write directory "conditor-target/.ros/context/current.json" $$$"""{"workItems":[{"semanticState":"{{{state}}}"}]}""" |> ignore
        let summary = Path.Combine(directory, "summary.md")

        let result =
            githubBash
                directory
                ([ "RUNNER_TEMP", directory; "GITHUB_STEP_SUMMARY", summary ] @ (environment |> List.map (fun (name, value) -> name, render value)))
                (render script)

        let text = if File.Exists summary then File.ReadAllText summary else ""
        check "the remote execution summary never runs text from the target repository" (not (File.Exists(Path.Combine(directory, "RAN"))))
        check "the remote execution summary shows the state as text" (result.ExitCode = 0 && text.Contains $"`{state}`")
        check "the remote execution summary shows the repository, branch and mode" (text.Contains "`example/app`" && text.Contains "Branch: `main`" && text.Contains "Mode: `start`"))

let private bootstrapSummary (check: string -> bool -> unit) =
    withDirectory (fun directory ->
        let environment, script =
            File.ReadAllText(Path.Combine(repositoryRoot (), ".github/workflows/remote-bootstrap.yml")) |> step "Summary"

        // The branch stands for any text: the shell must never run a value.
        let render (text: string) =
            [ "github.repository_owner", "example"; "inputs.target_repository", "app"; "inputs.preset", "indy-init"; "inputs.branch", "touch RAN" ]
            |> List.fold (fun (rendered: string) (name, value) -> rendered.Replace($$$"""${{ {{{name}}} }}""", value)) text

        let summary = Path.Combine(directory, "summary.md")
        let result = githubBash directory (("GITHUB_STEP_SUMMARY", summary) :: (environment |> List.map (fun (name, value) -> name, render value))) (render script)
        let text = if File.Exists summary then File.ReadAllText summary else ""
        check "the remote bootstrap summary never runs a value" (not (File.Exists(Path.Combine(directory, "RAN"))))

        check
            "the remote bootstrap summary shows the repository, preset and branch"
            (result.ExitCode = 0 && text.Contains "Repository: `example/app`" && text.Contains "Preset: `indy-init`" && text.Contains "Branch: `touch RAN`"))

let private installer (check: string -> bool -> unit) =
    let install (profile: string) =
        withDirectory (fun directory ->
            let tool = write directory "tool" "#!/bin/sh\necho stub\n"
            let digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes tool)).ToLowerInvariant()

            // One asset per platform the installer can detect.
            [ for os in [ "linux"; "linux-musl"; "osx" ] do
                  for architecture in [ "x64"; "arm64" ] -> $"conditor-{os}-{architecture}" ]
            |> List.map (fun name ->
                write directory $"release/{name}" (File.ReadAllText tool) |> ignore
                $"{digest}  {name}\n")
            |> String.concat ""
            |> write directory "release/checksums.txt"
            |> ignore

            let path = write directory "home/.profile" profile
            let home = Path.Combine(directory, "home")

            let result =
                ProcessRunner.runProcess
                    directory
                    "env"
                    [ $"HOME={home}"; "SHELL=/bin/sh"; $"CONDITOR_RELEASE_BASE=file://{directory}/release"; "sh"; Path.Combine(repositoryRoot (), "scripts/install.sh") ]

            result, File.ReadAllText path)

    let mine = "export IMPORTANT=1\nalias deploy=./deploy\n"
    let opening, closing = "# >>> conditor:path >>>\n", "# <<< conditor:path <<<\n"

    let whole, updated = install $"export EDITOR=vi\n{opening}export PATH=\"/old:$PATH\"\n{closing}{mine}"
    check "the installer replaces its own block and keeps the rest of the profile" (whole.ExitCode = 0 && updated.Contains mine && updated.Contains "EDITOR=vi" && not (updated.Contains "/old"))

    for label, damaged in
        [ "without its end", $"export EDITOR=vi\n{opening}export PATH=\"/old:$PATH\"\n{mine}"
          "that starts twice", $"{opening}{mine}{opening}export PATH=\"/old:$PATH\"\n{closing}" ] do
        let result, kept = install damaged
        check $"the installer leaves a profile with a block {label} as it was" (kept = damaged)
        check $"the installer refuses a block {label} and says how to repair it" (result.ExitCode <> 0 && result.StandardError.Contains ".profile" && result.StandardError.Contains "# <<< conditor:path <<<")

let run (check: string -> bool -> unit) =
    if OperatingSystem.IsWindows() then
        check "shell step fixtures are skipped on Windows" true
    else
        testStep check
        credentialScan check
        remoteSummary check
        bootstrapSummary check
        installer check
