namespace Conditor.Core

open System
open System.Globalization
open System.IO
open System.Text

type FirstCommitOrigin =
    /// Conditor, or a component it ran, wrote the file as it is now.
    | WrittenByConditor
    /// Conditor or a component wrote the file; its content is different now.
    | ChangedSinceWritten
    | NotWrittenByConditor

/// One path the first commit would hold.
type FirstCommitFile =
    { Path: string
      Origin: FirstCommitOrigin
      /// The person already staged it.
      Staged: bool
      /// A repository inside this one: Git commits a link, not its files.
      NestedRepository: bool }

type FirstCommitFiles =
    { /// Whether Conditor has a record of what it wrote in this repository.
      HasRecord: bool
      Files: FirstCommitFile list }

/// Works out what the first commit would hold and which of those files are not
/// Conditor's own, and makes that commit. Only `commitExactly` changes anything.
module FirstCommit =
    [<Literal>]
    let IncludeOption = "--include-other-files"

    /// How many of the other files a message names.
    [<Literal>]
    let NamedFiles = 20

    let empty = { HasRecord = false; Files = [] }

    /// The files that need the person's consent, likely secrets first.
    let others (commit: FirstCommitFiles) =
        commit.Files
        |> List.filter (fun file -> file.Origin <> WrittenByConditor)
        |> List.sortBy (fun file -> not (SecretNames.isLikely file.Path))

    /// An edited file counts as the person's: what they added was never
    /// Conditor's to publish. The one exception is a `.gitignore` Conditor
    /// wrote, because adding a line to it is how a file is left out.
    let private originOf (recorded: string option) (current: unit -> string option) (path: string) =
        match recorded with
        | None -> NotWrittenByConditor
        | Some value ->
            match current () with
            | Some found when found = value -> WrittenByConditor
            | Some found when path = ".gitignore" && found.StartsWith("sha256:", StringComparison.Ordinal) -> WrittenByConditor
            | _ -> ChangedSinceWritten

    /// Characters Unicode does not class as formatting but that print as nothing.
    let private blanks =
        [ 0x034F, 0x034F; 0x115F, 0x1160; 0x17B4, 0x17B5; 0x180B, 0x180F; 0x2800, 0x2800; 0x3164, 0x3164
          0xFE00, 0xFE0F; 0xFFA0, 0xFFA0; 0xE0000, 0xE0FFF ]

    let private invisible (rune: Rune) =
        match Rune.GetUnicodeCategory rune with
        | UnicodeCategory.Control
        | UnicodeCategory.Format
        | UnicodeCategory.LineSeparator
        | UnicodeCategory.ParagraphSeparator
        | UnicodeCategory.PrivateUse
        | UnicodeCategory.OtherNotAssigned -> true
        | UnicodeCategory.SpaceSeparator -> rune.Value <> int ' '
        | _ -> blanks |> List.exists (fun (first, last) -> rune.Value >= first && rune.Value <= last)

    let private escape (rune: Rune) =
        match rune.Value with
        | 0x0A -> "\\n"
        | 0x0D -> "\\r"
        | 0x09 -> "\\t"
        | 0x22 -> "\\\""
        | 0x5C -> "\\\\"
        | value when invisible rune -> if value > 0xFFFF then "\\U" + value.ToString "x8" else "\\u" + value.ToString "x4"
        | _ -> rune.ToString()

    /// A path on one line. A name with a quote, a backslash, a newline, another
    /// invisible character or an outer space is quoted, with those escaped.
    let display (path: string) =
        let text = path.EnumerateRunes() |> Seq.map escape |> String.concat ""
        if text <> path || path.Trim() <> path then $"\"{text}\"" else path

    let private plural count (one: string) (many: string) = if count = 1 then $"1 {one}" else $"{count} {many}"

    let private describeFile (file: FirstCommitFile) =
        let notes =
            [ if SecretNames.isLikely file.Path then
                  "the name suggests a secret"
              if file.Origin = ChangedSinceWritten then
                  "changed since Conditor wrote it"
              if file.NestedRepository then
                  "a separate Git repository; only a link to it would be committed" ]

        if notes.IsEmpty then
            display file.Path
        else
            let note = String.concat "; " notes
            $"{display file.Path}  ({note})"

    /// The other files, a bounded number of them by name, then the total.
    let private named (files: FirstCommitFile list) =
        [ yield! files |> List.truncate NamedFiles |> List.map (fun file -> $"  {describeFile file}")

          if files.Length > NamedFiles then
              yield
                  $"  ... and {files.Length - NamedFiles} more, {files.Length} in all. 'git status --short --untracked-files=all' lists every uncommitted file." ]

    let private noRecord (commit: FirstCommitFiles) =
        [ if not commit.HasRecord then
              "Conditor has no record of what it wrote here, so every file is named. Possible causes: an earlier release initialized this repository, 'git init' ran after 'conditor init', or 'conditor init' was killed before it finished." ]

    /// Why the first commit is refused without consent; empty when every file
    /// is Conditor's own.
    let refusal (commit: FirstCommitFiles) =
        match others commit with
        | [] -> []
        | files ->
            let count = plural files.Length "file" "files"
            let staged = if files |> List.exists _.Staged then " A file you staged also needs 'git rm --cached -- FILE'." else ""

            [ yield $"The first commit would publish {count} that Conditor and its components did not write, or that changed since:"
              yield! named files
              yield! noRecord commit
              yield $"To leave a file out, move it away or add it to .gitignore.{staged}"
              yield $"To commit and push all of them, run the command again with {IncludeOption}." ]
            |> String.concat "\n    "
            |> List.singleton

    /// What the person who gave the option is about to publish.
    let consented (commit: FirstCommitFiles) =
        match others commit with
        | [] -> []
        | files ->
            let secrets = files |> List.filter (fun file -> SecretNames.isLikely file.Path) |> List.length

            [ yield $"{IncludeOption}: the first commit publishes these too ({files.Length} of {commit.Files.Length} files):"
              yield! named files
              yield! noRecord commit

              if secrets > 0 then
                  let subject = plural secrets "name suggests" "names suggest"
                  yield $"WARNING: {subject} a secret. Anyone who can read the repository can read it, also after a later delete." ]

    let private isRepository (path: string) = Directory.Exists path && (FileInfo path).LinkTarget |> isNull

    /// Reads what the first commit would hold: every staged file still on disk
    /// and every untracked file Git does not ignore, in the whole repository.
    let observe (run: WrittenFiles.Runner) (target: string) : Result<FirstCommitFiles, string> =
        match WrittenFiles.topLevel run, WrittenFiles.staged run, WrittenFiles.untracked run with
        | Some top, Some staged, Some untracked ->
            let record = WrittenFiles.read run
            let full (path: string) = Path.Combine(top, path)

            let classify isStaged nested (path: string) =
                { Path = path
                  Origin =
                    if nested then
                        NotWrittenByConditor
                    else
                        originOf (record |> Option.bind (Map.tryFind path)) (fun () -> WrittenFiles.fingerprint (full path)) path
                  Staged = isStaged
                  NestedRepository = nested }

            let exists path = File.Exists(full path) || Directory.Exists(full path) || not (isNull (FileInfo(full path).LinkTarget))

            // Bytes that are not UTF-8 arrive as U+FFFD, so the real name is lost.
            // A staged file that is merely gone from disk is left out below.
            let unreadable (path: string) = path.Contains '\uFFFD'

            match (staged |> List.map fst |> List.filter unreadable) @ (untracked |> List.filter (fun path -> unreadable path || not (exists path))) with
            | [] ->
                let stagedFiles =
                    staged
                    |> List.filter (fun (path, isLink) -> exists path && (isLink || not (isRepository (full path))))
                    |> List.map (fun (path, isLink) -> classify true isLink path)

                let newFiles =
                    untracked |> List.map (fun path -> classify false (path.EndsWith '/') (path.TrimEnd '/'))

                Ok
                    { HasRecord = record.IsSome
                      Files = stagedFiles @ newFiles |> List.sortWith (fun left right -> String.CompareOrdinal(left.Path, right.Path)) }
            | missing ->
                let count = plural missing.Length "file" "files"
                let names = missing |> List.truncate NamedFiles |> List.map display |> String.concat ", "
                Error $"Cannot find {count} Git listed: {names}. A name that is not UTF-8 causes this; rename the file (and unstage the old name if you staged it), then run the command again."
        | _ -> Error "Cannot list the files the first commit would hold ('git ls-files' failed), so nothing was created."

    /// Git's mode and content id for each path of a tree or the index.
    type private Tree = Map<string, string>

    let private pendingFile (run: WrittenFiles.Runner) = WrittenFiles.stateFile run "unchecked-commit"

    let private treeEntries (oneEntry: string -> string) (text: string) : Tree =
        text.Split('\000', StringSplitOptions.RemoveEmptyEntries)
        |> Seq.choose (fun entry ->
            match entry.IndexOf '\t' with
            | -1 -> None
            | tab -> Some(entry.Substring(tab + 1), oneEntry (entry.Substring(0, tab))))
        |> Map.ofSeq

    let private gitText (run: WrittenFiles.Runner) arguments =
        let result = run "git" arguments
        if result.ExitCode = 0 then Some result.StandardOutput else None

    /// `100644 <id> 0` in the index, `100644 blob <id>` in a commit.
    let private indexTree (run: WrittenFiles.Runner) =
        gitText run [ "ls-files"; "--stage"; "--full-name"; "-z"; "--"; ":/" ]
        |> Option.map (treeEntries (fun entry -> let parts = entry.Split ' ' in $"{parts[0]} {parts[1]}"))

    let private headTree (run: WrittenFiles.Runner) =
        gitText run [ "ls-tree"; "-r"; "-z"; "--full-tree"; "HEAD" ]
        |> Option.map (treeEntries (fun entry -> let parts = entry.Split ' ' in $"{parts[0]} {parts[2]}"))

    let private treeText (tree: Tree) =
        tree |> Map.toSeq |> Seq.map (fun (path, entry) -> $"{entry}\t{path}\000") |> String.concat ""

    /// How the commit at HEAD differs from the checked files, one line each.
    let private differences (expected: Tree) (committed: Tree) =
        let paths (left: Tree) (right: Tree) = left |> Map.keys |> Seq.filter (right.ContainsKey >> not) |> List.ofSeq
        let changed = expected |> Map.filter (fun path entry -> committed |> Map.tryFind path |> Option.exists ((<>) entry)) |> Map.keys |> List.ofSeq

        [ for path in paths committed expected -> $"{display path}  (added)"
          for path in changed -> $"{display path}  (content or mode changed)"
          for path in paths expected committed -> $"{display path}  (missing)" ]

    let private describeDifferences (lines: string list) =
        [ yield! lines |> List.truncate NamedFiles |> List.map (fun line -> $"  {line}")
          if lines.Length > NamedFiles then
              yield $"  ... and {lines.Length - NamedFiles} more, {lines.Length} in all." ]

    /// The commit at HEAD, when it is the first and only one.
    let private onlyCommit (run: WrittenFiles.Runner) =
        gitText run [ "rev-list"; "--parents"; "--max-count=1"; "HEAD" ]
        |> Option.bind (fun text ->
            match text.Trim().Split ' ' with
            | [| commit |] -> Some commit
            | _ -> None)

    /// Ok when HEAD is a single commit that holds exactly `expected`.
    let private compare (run: WrittenFiles.Runner) (expected: Tree) =
        match onlyCommit run, headTree run with
        | Some _, Some committed ->
            match differences expected committed with
            | [] -> Ok()
            | lines -> Error lines
        | None, Some _ -> Error [ "another commit was made on top of the first one" ]
        | _ -> Error [ "Git could not read the commit back" ]

    /// Why the commits already here must not be published: an earlier run made
    /// the first commit but could not finish checking it. None when there is no
    /// such commit, or it holds exactly the checked files after all.
    let uncheckedCommit (run: WrittenFiles.Runner) =
        match pendingFile run with
        | Some path when File.Exists path ->
            let differences =
                try
                    File.ReadAllText path |> treeEntries id |> compare run
                with _ ->
                    Error [ "the list of checked files cannot be read" ]

            match differences with
            | Ok() -> None
            | Error lines ->
                [ yield "An earlier run made the first commit but did not finish checking it, and it does not hold exactly the checked files:"
                  yield! describeDifferences lines
                  yield "To make the first commit again, undo it with 'git update-ref -d HEAD' if it is the only commit; your files stay as they are."
                  yield $"To publish the commits as they are, review them, then delete {display path}." ]
                |> String.concat "\n    "
                |> Some
        | _ -> None

    let private failure (lines: string list) =
        { ExitCode = 1
          StandardOutput = String.Empty
          StandardError = String.concat "\n" lines }

    /// Takes back the commit just made, only while it is the first commit and
    /// still HEAD: Git compares the id again before it deletes the branch.
    /// Neither the files on disk nor the staged list change.
    let private undo (run: WrittenFiles.Runner) =
        onlyCommit run
        |> Option.exists (fun commit -> (run "git" [ "update-ref"; "-d"; "HEAD"; commit ]).ExitCode = 0)

    /// Makes the first commit from the staged `paths` with `commit`, then
    /// compares it with what was staged. A Git hook can add files or change
    /// content on the way: hooks run, because they may look for secrets, but
    /// what they change is not what was checked, so the commit is undone. The
    /// expected list is saved first, so an interrupted run cannot leave a
    /// commit that a later run publishes unchecked.
    let commitExactly (run: WrittenFiles.Runner) (paths: string list) (commit: unit -> ProcessResult) =
        let expected =
            indexTree run
            |> Option.map (fun index -> paths |> List.choose (fun path -> index |> Map.tryFind path |> Option.map (fun entry -> path, entry)) |> Map.ofList)

        match expected, pendingFile run with
        | Some expected, Some pending when expected.Count = paths.Length ->
            let saved =
                try
                    WrittenFiles.writeState pending (UTF8Encoding(false).GetBytes(treeText expected))
                    Ok()
                with error ->
                    Error error.Message

            match saved with
            | Error message -> failure [ $"Cannot save the list of checked files, so nothing was committed: {message}" ]
            | Ok() ->
                let forget () = try File.Delete pending with _ -> ()
                let result = commit ()

                if result.ExitCode <> 0 then
                    if (gitText run [ "rev-parse"; "--verify"; "--quiet"; "HEAD" ]).IsNone then forget ()
                    result
                else
                    match compare run expected with
                    | Ok() ->
                        forget ()
                        result
                    | Error lines ->
                        let ending =
                            if undo run then
                                forget ()

                                [ "The commit was undone: the branch has no commits again, and your files are as they are on disk."
                                  "Review the files, then run the command again: changed and new files are named first. If a hook does this every time, make the first commit yourself; the command then pushes it." ]
                            else
                                [ "The commit could not be undone, because it is no longer the only commit. The command refuses to publish it until you have reviewed it; run it again to see how." ]

                        failure (
                            [ "The first commit does not hold exactly the files that were checked. A Git hook, such as pre-commit, usually causes this:" ]
                            @ describeDifferences lines
                            @ ending
                        )
        | _ -> failure [ "Not every checked file could be staged, so nothing was committed. Run the command again." ]
