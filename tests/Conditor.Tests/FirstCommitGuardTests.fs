module FirstCommitGuardTests

open System
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Threading
open Conditor.Core
open FirstCommitTests

let private unix = not (OperatingSystem.IsWindows())

let private hook (fixture: Fixture) name (body: string) =
    let path = Path.Combine(fixture.Target, ".git", "hooks", name)
    write fixture.Target $".git/hooks/{name}" $"#!/bin/sh\n{body}\n"
    File.SetUnixFileMode(path, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)

let private hasCommit (fixture: Fixture) =
    (ProcessRunner.runProcess fixture.Target "git" [ "rev-parse"; "--verify"; "--quiet"; "HEAD" ]).ExitCode = 0

let private pending (fixture: Fixture) = Path.Combine(fixture.Target, ".git/conditor/unchecked-commit")
let private recordFile (fixture: Fixture) = Path.Combine(fixture.Target, ".git/conditor/written-files.json")
let private exists (fixture: Fixture) path = File.Exists(Path.Combine(fixture.Target, path))
let private delete (fixture: Fixture) path = File.Delete(Path.Combine(fixture.Target, path))
let private append (fixture: Fixture) path (text: string) = File.AppendAllText(Path.Combine(fixture.Target, path), text)

let private shell (fixture: Fixture) script =
    (ProcessRunner.runProcess fixture.Target "sh" [ "-c"; script ]).ExitCode = 0

let private untouched (fixture: Fixture) = fixture.GitHub.Count = 0 && not (hasCommit fixture) && not (File.Exists(pending fixture))

let private hooks check =
    inRepository (fun fixture ->
        initialize fixture
        write fixture.Target ".git/info/exclude" "late.txt\n"
        hook fixture "pre-commit" "echo secret > late.txt; git add -f late.txt"
        let first = publish fixture false

        check "a file a hook adds stops the run before GitHub, and the commit is undone"
            (says [ "late.txt  (added)"; "The commit was undone"; "hook" ] first && untouched fixture)
        check "undoing the commit leaves the files on disk" (exists fixture "late.txt" && exists fixture "docs/guide.md")
        check "a plain re-run stops again" (publish fixture false |> says [ "late.txt  (added)" ] && untouched fixture)
        delete fixture ".git/hooks/pre-commit"
        check "without the hook the command goes on" (publish fixture false = Ok own))

    inRepository (fun fixture ->
        initialize fixture
        hook fixture "pre-commit" "echo x > made.txt; git add -A"

        check "a file a hook makes and stages with 'git add -A' stops the run too"
            (publish fixture true |> says [ "made.txt  (added)" ] && untouched fixture)
        check "after that the new file is named before anything is committed"
            (publish fixture false |> says [ "1 file "; "made.txt" ] && untouched fixture))

    inRepository (fun fixture ->
        initialize fixture
        hook fixture "pre-commit" "echo formatted > docs/guide.md; git add docs/guide.md"

        check "a hook that changes a checked file stops the run"
            (publish fixture false |> says [ "docs/guide.md  (content or mode changed)"; "The commit was undone" ] && untouched fixture)
        check "the formatted file is then named as changed" (publish fixture false |> says [ "docs/guide.md  (changed since" ])
        check "with the option a formatter that has nothing left to do does not stop the run" (publish fixture true = Ok own))

    inRepository (fun fixture ->
        initialize fixture
        hook fixture "pre-commit" "git rm -q --cached docs/guide.md"
        check "a hook that drops a checked file stops the run"
            (publish fixture false |> says [ "docs/guide.md  (missing)" ] && untouched fixture))

    inRepository (fun fixture ->
        initialize fixture
        hook fixture "pre-commit" "echo 'secret found' >&2; exit 1"
        check "a hook that refuses the commit is obeyed" (publish fixture false |> says [ "secret found" ] && untouched fixture))

    inRepository (fun fixture ->
        initialize fixture
        hook fixture "post-commit" "[ -f late.txt ] || { echo x > late.txt; git add late.txt; git commit -q -m more; }"
        let first = publish fixture false
        check "a commit that is no longer the only one is not undone" (says [ "could not be undone" ] first && hasCommit fixture)

        let second = publish fixture false
        check "a re-run refuses to publish it and says how to go on"
            (says [ "did not finish checking"; "git update-ref -d HEAD"; "unchecked-commit" ] second && fixture.GitHub.Count = 0)
        File.Delete(pending fixture)
        check "after a review the person can publish it" (publish fixture false = Ok(own + set [ "late.txt" ])))

    let interrupted (fixture: Fixture) =
        match plan fixture false with
        | Ok steps ->
            try
                RepositoryCreation.execute
                    (fun executable arguments ->
                        let result = runner fixture executable arguments
                        if List.contains "commit" arguments then failwith "killed after the commit"
                        result)
                    (fun body action ->
                        let path = Path.Combine(fixture.Target, ".git", "body")
                        File.WriteAllText(path, body)
                        action path)
                    steps
                |> ignore
            with _ -> ()
        | Error _ -> ()

    inRepository (fun fixture ->
        initialize fixture
        interrupted fixture
        check "a run killed between the commit and its check goes on when the commit is right"
            (hasCommit fixture && File.Exists(pending fixture) && publish fixture false = Ok own))

    inRepository (fun fixture ->
        initialize fixture
        hook fixture "pre-commit" "echo x > late.txt; git add -f late.txt"
        interrupted fixture
        check "a run killed between the commit and its check never publishes a wrong commit"
            (hasCommit fixture && publish fixture false |> says [ "late.txt  (added)" ] && fixture.GitHub.Count = 0))

let private credited check =
    inRepository (fun fixture ->
        write fixture.Target "old name.txt" "the person's text\n"
        write fixture.Target "big.bin" (String('x', 2_000_000))
        write fixture.Target "empty" ""
        record fixture (fun () ->
            File.Move(Path.Combine(fixture.Target, "old name.txt"), Path.Combine(fixture.Target, "backup.txt"))
            File.Copy(Path.Combine(fixture.Target, "big.bin"), Path.Combine(fixture.Target, "copy.bin"))
            write fixture.Target ".gitkeep" ""
            write fixture.Target "made.txt" "made\n")

        let result = publish fixture false
        check "a renamed or copied file of the person's is not credited to Conditor"
            (says [ "4 files"; "backup.txt"; "copy.bin" ] result)
        check "a new empty file is" (not (says [ ".gitkeep" ] result)))

    inRepository (fun fixture ->
        record fixture (fun () ->
            write fixture.Target "conditor.json" "{}\n"
            write fixture.Target ".gitignore" "generated.txt\n"
            write fixture.Target "generated.txt" "x\n"
            git fixture.Target [ "add"; "--force"; "conditor.json"; "generated.txt" ] |> ignore)

        check "files a component stages are recorded, ignored ones too"
            (publish fixture false = Ok(set [ "conditor.json"; ".gitignore"; "generated.txt" ])))

    inRepository (fun fixture ->
        write fixture.Target "mine.txt" "mine\n"
        git fixture.Target [ "add"; "mine.txt" ] |> ignore
        record fixture (fun () -> write fixture.Target "mine.txt" "mine, and more\n")
        check "a file the person staged before stays the person's" (publish fixture false |> says [ "1 file "; "mine.txt" ]))

    inRepository (fun fixture ->
        record fixture (fun () ->
            write fixture.Target "a.txt" "a\n"
            record fixture (fun () -> write fixture.Target "b.txt" "b\n"))

        check "two commands at once both keep their files" (publish fixture false = Ok(set [ "a.txt"; "b.txt" ])))

    inRepository (fun fixture ->
        let sub = Path.Combine(fixture.Target, "new", "sub")
        WrittenFiles.recording ProcessRunner.runProcess sub (fun () -> write sub "conditor.json" "{}\n")
        check "a target that does not exist yet is recorded" (publish fixture false = Ok(set [ "new/sub/conditor.json" ])))

    inRepository (fun fixture ->
        record fixture (fun () ->
            write fixture.Target ".gitignore" "bin/\n"
            write fixture.Target "docs/.gitignore" "bin/\n")

        append fixture "docs/.gitignore" "x\n"
        check "only the .gitignore at the top may be edited without being named"
            (publish fixture false |> says [ "1 file "; "docs/.gitignore  (changed" ])

        if unix then
            delete fixture "docs/.gitignore"
            delete fixture ".gitignore"
            File.CreateSymbolicLink(Path.Combine(fixture.Target, ".gitignore"), "/etc/hostname") |> ignore
            check "a .gitignore replaced by a link is named" (publish fixture false |> says [ "1 file "; ".gitignore  (changed" ]))

let private lock check =
    let sha (text: string) = (Convert.ToHexString(SHA256.HashData(Text.Encoding.UTF8.GetBytes text))).ToLowerInvariant()
    let lockFor manifest = $"""{{"manifestSha256":"{sha manifest}"}}"""

    inRepository (fun fixture ->
        write fixture.Target "conditor.json" "{ }\n"
        record fixture (fun () -> write fixture.Target ".conditor/lock.json" (lockFor "another manifest"))
        check "a manifest the lock does not hold stays the person's" (publish fixture false |> says [ "1 file "; "conditor.json" ]))

    inRepository (fun fixture ->
        write fixture.Target "conditor.json" "{ }\n"
        write fixture.Target ".conditor/lock.json" (lockFor "{ }\n")
        record fixture (fun () -> write fixture.Target "made.txt" "x\n")
        check "a lock Conditor did not write vouches for nothing"
            (publish fixture false |> says [ "2 files"; "conditor.json"; ".conditor/lock.json" ]))

let private trouble check =
    inRepository (fun fixture ->
        write fixture.Target ".git/conditor/written-files.json" """{"schemaVersion":1,"files":{"a\u0000b":"sha256:00"}}"""
        let mutable ran = false

        check "a record with an impossible name does not stop the command, nor the check"
            ((try record fixture (fun () -> ran <- true; write fixture.Target "made.txt" "x\n"); ran with _ -> false)
             && (try (publish fixture false).IsOk with _ -> false)))

    inRepository (fun fixture ->
        write fixture.Target ".git/conditor" "a file where the directory should be"
        let result = try WrittenFiles.recording ProcessRunner.runProcess fixture.Target (fun () -> write fixture.Target "made.txt" "x\n"; 7) with _ -> -1

        check "a record that cannot be written does not fail the command; the files are named instead"
            (result = 7 && publish fixture false |> says [ "1 file "; "made.txt"; "no record"; "killed before it finished" ]))

    check "trouble while looking at the repository does not fail the command"
        ((try WrittenFiles.recording (fun _ _ _ -> failwith "no") (Path.GetTempPath()) (fun () -> 7) with _ -> -1) = 7)

    if OperatingSystem.IsLinux() then
        for staged in [ false; true ] do
            inRepository (fun fixture ->
                initialize fixture
                let add = if staged then "git add ." else "true"
                let made = shell fixture $"echo x > \"$(printf 'bad\\377.txt')\"; {add}"
                let kind = if staged then "staged" else "untracked"
                check $"a name that is not UTF-8 is refused with or without the option ({kind})"
                    (made
                     && publish fixture false |> says [ "Cannot find 1 file "; "not UTF-8" ]
                     && publish fixture true |> says [ "Cannot find 1 file "; "not UTF-8" ]
                     && untouched fixture)
                // .NET cannot delete the file by the name it reads.
                shell fixture "rm -f bad*.txt" |> ignore)

    if unix then
        inRepository (fun fixture ->
            use _ = PosixSignalRegistration.Create(PosixSignal.SIGTERM, fun context -> context.Cancel <- true)
            let mutable recorded = false

            record fixture (fun () ->
                write fixture.Target "made.txt" "x\n"
                shell fixture $"kill -TERM {Environment.ProcessId}" |> ignore
                recorded <- SpinWait.SpinUntil((fun () -> File.Exists(recordFile fixture)), 10_000))

            check "an interrupted command records its files before it ends" recorded)

let private display check =
    for path, shown in
        [ "a\U000E0041b", "\"a\\U000e0041b\""
          "a\u3164b", "\"a\\u3164b\""
          "a\u202Eb", "\"a\\u202eb\""
          "a\u00A0b", "\"a\\u00a0b\""
          "a\uFE0Fb", "\"a\\ufe0fb\""
          "a\u001Bb", "\"a\\u001bb\""
          "a\tb", "\"a\\tb\""
          "naïve é 日本 😀.txt", "naïve é 日本 😀.txt" ] do
        check $"a printed name hides nothing: {shown}" (FirstCommit.display path = shown)

    check "Git's output is read as UTF-8, whatever the console uses"
        ([ "git"; "/usr/bin/git"; "git.exe" ] |> List.forall (fun name -> ProcessRunner.outputEncoding name |> Option.exists (fun encoding -> encoding.WebName = "utf-8"))
         && (ProcessRunner.outputEncoding "praxis").IsNone)

let run (check: string -> bool -> unit) =
    if unix then hooks check
    credited check
    lock check
    trouble check
    display check
