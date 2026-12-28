module FirstCommitTests

open System
open System.IO
open Conditor.Core

/// `conditor repo create` in a repository without commits: real Git, `gh`
/// answered here, and a local bare repository in place of GitHub.
let request includeOtherFiles =
    { Owner = "acme"
      Name = "app"
      Visibility = PrivateRepository
      Deploy = NoDeployment
      IncludeOtherFiles = includeOtherFiles }

let private succeeded = { ExitCode = 0; StandardOutput = ""; StandardError = "" }

let git directory arguments =
    let result = ProcessRunner.runProcess directory "git" arguments

    if result.ExitCode <> 0 then
        let command = String.concat " " arguments
        failwith $"git {command}: {result.StandardError}"

    result.StandardOutput

let write (directory: string) (path: string) (content: string) =
    let full = Path.Combine(directory, path)
    Path.GetDirectoryName full |> Option.ofObj |> Option.iter (Directory.CreateDirectory >> ignore)
    File.WriteAllText(full, content)

let private identify directory =
    git directory [ "config"; "user.email"; "conditor-test@example.invalid" ] |> ignore
    git directory [ "config"; "user.name"; "Conditor Test" ] |> ignore

type Fixture =
    { Target: string
      Remote: string
      GitHub: ResizeArray<string list> }

let inRepository (test: Fixture -> unit) =
    let root = Path.Combine(Path.GetTempPath(), $"conditor-first-{Guid.NewGuid():N}")
    let target = Path.Combine(root, "target")
    let remote = Path.Combine(root, "remote.git")
    Directory.CreateDirectory target |> ignore

    try
        git root [ "init"; "--quiet"; "--bare"; "-b"; "main"; remote ] |> ignore
        git target [ "init"; "--quiet"; "-b"; "main" ] |> ignore
        identify target
        test { Target = target; Remote = remote; GitHub = ResizeArray() }
    finally
        // Git writes its objects read-only, which only Windows minds.
        if OperatingSystem.IsWindows() then
            for file in Directory.EnumerateFiles(root, "*", EnumerationOptions(RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint)) do
                File.SetAttributes(file, FileAttributes.Normal)

        Directory.Delete(root, true)

let record (fixture: Fixture) (action: unit -> unit) =
    WrittenFiles.recording ProcessRunner.runProcess fixture.Target action

/// Conditor writes files, and a component it runs writes more.
let initialize (fixture: Fixture) =
    record fixture (fun () ->
        write fixture.Target "conditor.json" "{}\n"
        write fixture.Target "docs/guide.md" "guide\n"
        write fixture.Target ".gitignore" "bin/\n"
        write fixture.Target ".ros/context/current state.json" "{}\n")

let runner (fixture: Fixture) executable (arguments: string list) =
    match executable, arguments with
    | "gh", "api" :: "repos/acme/app" :: _ -> { succeeded with ExitCode = 1; StandardError = "gh: Not Found (HTTP 404)" }
    | "gh", _ ->
        fixture.GitHub.Add arguments
        succeeded
    | "git", [ "remote"; "add"; "origin"; _ ] ->
        ProcessRunner.runProcess fixture.Target "git" [ "remote"; "add"; "origin"; fixture.Remote ]
    | _ -> ProcessRunner.runProcess fixture.Target executable arguments

let planFrom (fixture: Fixture) directory includeOtherFiles =
    let run = runner { fixture with Target = directory }
    let remote = RepositoryCreation.observeRemote run (request includeOtherFiles)
    RepositoryCreation.plan (request includeOtherFiles) (RepositoryCreation.observeLocal run directory) remote None

let plan (fixture: Fixture) = planFrom fixture fixture.Target

let execute (fixture: Fixture) steps =
    let withBody (body: string) (action: string -> ProcessResult) =
        let path = Path.Combine(Path.GetTempPath(), $"conditor-first-{Guid.NewGuid():N}")

        try
            File.WriteAllText(path, body)
            action path
        finally
            File.Delete path

    RepositoryCreation.execute (runner fixture) withBody steps

let pushed (fixture: Fixture) =
    (git fixture.Remote [ "ls-tree"; "-r"; "-z"; "--name-only"; "main" ]).Split('\000', StringSplitOptions.RemoveEmptyEntries)
    |> Set.ofArray

let publish (fixture: Fixture) includeOtherFiles =
    match plan fixture includeOtherFiles with
    | Error errors -> Error(String.concat "\n" errors)
    | Ok steps ->
        let outcome = execute fixture steps

        match outcome.Failed with
        | Some(step, result) -> Error $"{step.Description}: {result.StandardError}"
        | None -> Ok(pushed fixture)

let own = set [ "conditor.json"; "docs/guide.md"; ".gitignore"; ".ros/context/current state.json" ]

let says (needles: string list) result =
    match result with
    | Error(text: string) -> needles |> List.forall (fun needle -> text.Contains(needle, StringComparison.Ordinal))
    | Ok _ -> false

/// Everything a refusal must leave alone.
let private state (fixture: Fixture) =
    git fixture.Target [ "status"; "--porcelain"; "--untracked-files=all"; "--ignored"; "-z" ],
    git fixture.Target [ "ls-files"; "--stage"; "-z" ],
    (ProcessRunner.runProcess fixture.Target "git" [ "rev-parse"; "--verify"; "HEAD" ]).ExitCode,
    git fixture.Target [ "remote" ],
    fixture.GitHub.Count

let private refusal check =
    inRepository (fun fixture ->
        initialize fixture
        check "files Conditor and its components wrote are published without asking" (publish fixture false = Ok own))

    inRepository (fun fixture ->
        initialize fixture
        write fixture.Target ".env" "TOKEN=do-not-print\n"
        write fixture.Target "notes.txt" "mine\n"
        let before = state fixture
        let result = publish fixture false

        check "other files stop the command, named, with the way on"
            (says [ ".env  (the name suggests a secret)"; "notes.txt"; "2 files"; ".gitignore"; "--include-other-files" ] result)
        check "a refusal does not name Conditor's files" (not (says [ "guide.md" ] result))
        check "no file content is printed" (not (says [ "do-not-print" ] result))
        check "a refusal changes nothing and creates nothing" (state fixture = before)

        // Ignoring the file, in the .gitignore Conditor wrote, is one way on.
        File.AppendAllText(Path.Combine(fixture.Target, ".gitignore"), ".env\n")
        File.Delete(Path.Combine(fixture.Target, "notes.txt"))
        check "an ignored file is neither named nor published" (publish fixture false = Ok own))

    inRepository (fun fixture ->
        initialize fixture
        write fixture.Target ".env" "TOKEN=1\n"
        write fixture.Target "notes.txt" "mine\n"

        check "with the option every file is published" (publish fixture true = Ok(own + set [ ".env"; "notes.txt" ])))

    inRepository (fun fixture ->
        initialize fixture
        File.AppendAllText(Path.Combine(fixture.Target, "docs/guide.md"), "password: hunter2\n")

        check "a file edited after Conditor wrote it is named as changed"
            (publish fixture false |> says [ "1 file "; "docs/guide.md  (changed since Conditor wrote it)" ]))

let private exactList check =
    inRepository (fun fixture ->
        initialize fixture

        match plan fixture false with
        | Error _ -> check "the fixture plans" false
        | Ok steps ->
            write fixture.Target "late.txt" "appeared after the check\n"
            write fixture.Target "docs/late.txt" "appeared after the check\n"
            write fixture.Target "staged-late.txt" "staged after the check\n"
            git fixture.Target [ "add"; "staged-late.txt" ] |> ignore

            check "a file that appears or is staged after the check is not committed"
                ((execute fixture steps).Failed.IsNone && pushed fixture = own))

    inRepository (fun fixture ->
        initialize fixture

        let names =
            [ "a name with spaces.txt"; "-dash.txt"; "--all"; "naïve é 日本.txt"; "[ab]*.txt"; ":(top)x"; "sub dir/ü.txt" ]
            @ (if OperatingSystem.IsWindows() then [] else [ "quote\"s'.txt"; "new\nline.txt"; "back\\slash"; " outer " ])
            |> List.filter (fun name -> not (OperatingSystem.IsWindows()) || name.IndexOfAny [| '*'; ':' |] < 0)

        for name in names do
            write fixture.Target name "x\n"

        if not (OperatingSystem.IsWindows()) then
            check "an unusual name stays on one line"
                (publish fixture false |> says [ "new\\nline.txt"; "\"quote\\\"s'.txt\""; "\" outer \""; "  --all\n"; "naïve é 日本.txt" ])

        check "unusual names are published as they are" (publish fixture true = Ok(own + set names)))

    inRepository (fun fixture ->
        initialize fixture

        for index in 1..60 do
            write fixture.Target $"data/{index:D3}.txt" "x\n"

        write fixture.Target "zz/id_rsa" "x\n"
        let result = publish fixture false

        check "a long list names twenty files, a likely secret first, and the total"
            (says [ "did not write, or that changed since:\n      zz/id_rsa  (the name suggests a secret)"; "data/019.txt"; "and 41 more, 61 in all"; "61 files" ] result
             && not (says [ "data/020.txt" ] result)))

    inRepository (fun fixture ->
        initialize fixture
        write fixture.Target ".git/info/exclude" "forced.txt\n"
        write fixture.Target "forced.txt" "ignored but staged\n"
        write fixture.Target "staged.txt" "staged version\n"
        write fixture.Target "gone.txt" "staged, then deleted\n"
        git fixture.Target [ "add"; "--force"; "forced.txt"; "staged.txt"; "gone.txt" ] |> ignore
        File.Delete(Path.Combine(fixture.Target, "gone.txt"))
        write fixture.Target "staged.txt" "newer version\n"

        check "files the person staged are named, an ignored one too, a deleted one not"
            (publish fixture false |> says [ "2 files"; "forced.txt"; "staged.txt"; "git rm --cached" ])

        check "staged files are published as they are on disk"
            (publish fixture true = Ok(own + set [ "forced.txt"; "staged.txt" ])
             && git fixture.Remote [ "show"; "main:staged.txt" ] = "newer version\n"))

    inRepository (fun fixture ->
        initialize fixture
        let nested = Path.Combine(fixture.Target, "vendor/lib")
        Directory.CreateDirectory nested |> ignore
        git nested [ "init"; "--quiet" ] |> ignore
        identify nested
        write nested "inner.txt" "x\n"
        git nested [ "add"; "." ] |> ignore
        git nested [ "commit"; "--quiet"; "-m"; "inner" ] |> ignore

        check "a nested repository is named as a link"
            (publish fixture false |> says [ "vendor/lib  (a separate Git repository; only a link to it would be committed)" ])

        check "a nested repository is published as a link, without its files"
            (publish fixture true = Ok(own + set [ "vendor/lib" ])))

    inRepository (fun fixture ->
        initialize fixture
        write fixture.Target "sub/mine.txt" "x\n"

        check "a target below the top of the repository names files outside it"
            (match planFrom fixture (Path.Combine(fixture.Target, "docs")) false with
             | Error errors -> Error(String.concat "\n" errors) |> says [ "1 file "; "sub/mine.txt" ]
             | Ok _ -> false))

    if not (OperatingSystem.IsWindows()) then
        inRepository (fun fixture ->
            record fixture (fun () ->
                write fixture.Target "guide.md" "guide\n"
                File.CreateSymbolicLink(Path.Combine(fixture.Target, "link"), "guide.md") |> ignore)

            let plansWithoutAsking = (plan fixture false).IsOk
            File.Delete(Path.Combine(fixture.Target, "link"))
            File.CreateSymbolicLink(Path.Combine(fixture.Target, "link"), "/etc/hostname") |> ignore

            check "a link Conditor wrote is its own until it points elsewhere"
                (plansWithoutAsking && publish fixture false |> says [ "1 file "; "link  (changed since" ]))

let private records check =
    inRepository (fun fixture ->
        write fixture.Target "README.md" "mine\n"
        write fixture.Target ".gitignore" "secret-notes\n"
        write fixture.Target "secret-notes" "mine\n"

        record fixture (fun () ->
            write fixture.Target "conditor.json" "{}\n"
            write fixture.Target "README.md" "mine\nplus a Conditor region\n"
            write fixture.Target ".gitignore" "bin/\n"
            write fixture.Target ".env" "saved by the person meanwhile\n")

        let result = publish fixture false

        check "a file that was there before Conditor stays the person's"
            (says [ "4 files"; "README.md"; ".gitignore"; "secret-notes" ] result && not (says [ "conditor.json" ] result))
        check "a file named like a secret is never credited to Conditor" (says [ ".env" ] result))

    inRepository (fun fixture ->
        initialize fixture
        File.AppendAllText(Path.Combine(fixture.Target, "docs/guide.md"), "mine\n")

        record fixture (fun () ->
            write fixture.Target "conditor.json" "{ }\n"
            write fixture.Target "docs/added.md" "x\n"
            File.AppendAllText(Path.Combine(fixture.Target, "docs/guide.md"), "Conditor again\n"))

        check "a second command keeps its own files and does not adopt an edited one"
            (publish fixture false |> says [ "1 file "; "docs/guide.md  (changed" ]))

    inRepository (fun fixture ->
        try
            record fixture (fun () ->
                write fixture.Target "conditor.json" "{}\n"
                failwith "stopped part way")
        with _ -> ()

        check "a command that fails part way still records its files" (publish fixture false = Ok(set [ "conditor.json" ])))

    inRepository (fun fixture ->
        write fixture.Target "conditor.json" "{}\n"

        check "without a record every file is named, with the reason"
            (publish fixture false |> says [ "conditor.json"; "no record of what it wrote" ])

        write fixture.Target ".git/conditor/written-files.json" "not json"
        check "a damaged record counts as none" (publish fixture false |> says [ "no record of what it wrote" ]))

    inRepository (fun fixture ->
        let manifest = """{"schemaVersion":1,"name":"demo","components":[]}"""
        write fixture.Target "conditor.json" manifest

        match Manifest.load (Path.Combine(fixture.Target, "conditor.json")) |> Result.bind (Planner.create fixture.Target Init) with
        | Error errors ->
            let details = String.concat "; " errors
            check $"the manifest fixture plans: {details}" false
        | Ok plan ->
            record fixture (fun () -> Installer.execute fixture.Target (Path.Combine(fixture.Target, "conditor.json")) plan |> ignore)

            check "a manifest the person wrote is Conditor's input, held by its lock, and needs no option"
                ((planFrom fixture fixture.Target false).IsOk)

            write fixture.Target "conditor.json" (manifest + "\n")
            check "a manifest changed after init is named" (publish fixture false |> says [ "conditor.json" ]))

    inRepository (fun fixture ->
        initialize fixture
        publish fixture false |> ignore
        let path = Path.Combine(fixture.Target, ".git/conditor/written-files.json")
        let before = File.ReadAllText path
        record fixture (fun () -> write fixture.Target "later.txt" "x\n")
        check "the record stops with the first commit, and Git never sees it"
            (File.ReadAllText path = before
             && git fixture.Target [ "status"; "--porcelain" ] = "?? later.txt\n"))

let private names check =
    for path in [ ".env"; "a/.ENV.production"; "prod.env"; "server.key"; "x/cert.PEM"; "id_rsa"; ".ssh/config"; ".npmrc"; "credentials.json"; ".secrets"; "client_secret_123.json" ] do
        check $"'{path}' looks like a secret" (SecretNames.isLikely path)

    for path in [ ".env.example"; "id_rsa.pub"; "docs/secrets.md"; "src/Keyboard.fs"; "environment.yml"; "monkey"; "README.md" ] do
        check $"'{path}' does not look like a secret" (not (SecretNames.isLikely path))

let private messages check =
    inRepository (fun fixture ->
        initialize fixture
        write fixture.Target ".env" "TOKEN=do-not-print\n"

        match FirstCommit.observe (runner fixture) fixture.Target with
        | Error _ -> check "the fixture is observed" false
        | Ok commit ->
            let text = FirstCommit.consented commit |> String.concat "\n"
            check "the option still names the files and warns about a likely secret, without its content"
                (text.Contains "1 of 5 files" && text.Contains ".env  (the name suggests" && text.Contains "WARNING: 1 name suggests" && not (text.Contains "do-not-print"))
            check "a commit of Conditor's own files says nothing"
                (FirstCommit.consented { commit with Files = commit.Files |> List.filter (fun file -> file.Origin = WrittenByConditor) } = []))

    inRepository (fun fixture ->
        initialize fixture

        match plan fixture false with
        | Error _ -> check "the failure fixture plans" false
        | Ok steps ->
            let commitFails = steps |> List.truncate 2 |> List.map (fun step -> match step.Command with CommitExactly(_, paths) -> { step with Command = CommitExactly("", paths) } | _ -> step)
            let outcome = execute fixture commitFails
            check "a failed commit has not reached GitHub, and the same command can run again"
                (outcome.Failed.IsSome && not (RepositoryCreation.reachedGitHub outcome) && fixture.GitHub.Count = 0 && publish fixture false = Ok own))

let run (check: string -> bool -> unit) =
    names check
    refusal check
    exactList check
    records check
    messages check
