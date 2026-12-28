namespace Conditor.Core

open System
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Text.Json

/// Which files Conditor and the components it ran wrote in a repository that
/// has no commits yet. `conditor repo create` needs this to tell them from the
/// person's own files before it makes the first commit.
///
/// Components do not report what they write, so each command that writes to the
/// target compares Git's file list before and after it runs. Only files that
/// did not exist before are recorded, each with a fingerprint of its content.
/// Someone else's file that appears during the command cannot be told apart.
/// The record is kept in the Git directory: it is never committed, and it stops
/// growing with the first commit.
module WrittenFiles =
    type Runner = string -> string list -> ProcessResult

    /// Repository-relative path to the fingerprint of the content written.
    type Record = Map<string, string>

    type private Before =
        { TopLevel: string
          RecordPath: string
          Unchanged: Set<string>
          Existing: Set<string>
          /// Content of the files that were there and are not Conditor's.
          PersonContent: Set<string> }

    let private answer (run: Runner) arguments =
        let result = run "git" arguments
        if result.ExitCode = 0 then Some result.StandardOutput else None

    let private line (text: string) = text.TrimEnd('\r', '\n')

    let topLevel (run: Runner) = answer run [ "rev-parse"; "--show-toplevel" ] |> Option.map line

    let private hasCommits (run: Runner) =
        (answer run [ "rev-parse"; "--verify"; "--quiet"; "HEAD" ]).IsSome

    let private entries (text: string) =
        text.Split('\000', StringSplitOptions.RemoveEmptyEntries) |> List.ofArray

    /// Untracked paths of the whole repository that Git does not ignore. A
    /// nested repository is one path that ends with '/'.
    let untracked (run: Runner) =
        answer run [ "ls-files"; "--others"; "--exclude-standard"; "--full-name"; "-z"; "--"; ":/" ]
        |> Option.map entries

    /// Staged paths of the whole repository, each with whether it is a link to
    /// another repository (a submodule).
    let staged (run: Runner) =
        answer run [ "ls-files"; "--stage"; "--full-name"; "-z"; "--"; ":/" ]
        |> Option.map (
            entries
            >> List.choose (fun entry ->
                match entry.IndexOf '\t' with
                | -1 -> None
                | tab -> Some(entry.Substring(tab + 1), entry.StartsWith("160000 ", StringComparison.Ordinal)))
            >> List.distinct
        )

    /// Every path, ignored ones included.
    let private everything (run: Runner) =
        match answer run [ "ls-files"; "--others"; "--full-name"; "-z"; "--"; ":/" ], staged run with
        | Some others, Some staged -> Some(Set.ofList (entries others @ List.map fst staged))
        | _ -> None

    /// Identifies a file by its content, or a symbolic link by its target; a
    /// link is never followed. None when there is no readable file, whatever
    /// the reason: such a file is never credited to Conditor.
    let fingerprint (path: string) =
        try
            match FileInfo(path).LinkTarget |> Option.ofObj with
            | Some target -> Some $"link:{target}"
            | None when File.Exists path ->
                use stream = File.OpenRead path
                Some $"sha256:{(Convert.ToHexString(SHA256.HashData stream)).ToLowerInvariant()}"
            | None -> None
        with _ ->
            None

    /// Content larger than this is compared by size alone.
    [<Literal>]
    let private HashedBytes = 1048576L

    /// Identifies content cheaply enough to do for every file that is there
    /// before a command runs. None for an empty file, which holds nothing.
    let private content (path: string) =
        try
            let file = FileInfo path

            if not (isNull file.LinkTarget) then fingerprint path
            elif not file.Exists || file.Length = 0L then None
            elif file.Length > HashedBytes then Some $"size:{file.Length}"
            else fingerprint path
        with _ ->
            None

    /// A file of Conditor's own in the Git directory, which Git never commits.
    let stateFile (run: Runner) (name: string) =
        answer run [ "rev-parse"; "--absolute-git-dir" ]
        |> Option.map (fun directory -> Path.Combine(line directory, "conditor", name))

    let private recordPath (run: Runner) = stateFile run "written-files.json"

    /// Writes the whole file or leaves the old one, also when interrupted.
    let internal writeState (path: string) (bytes: byte array) =
        Path.GetDirectoryName path |> Option.ofObj |> Option.iter (Directory.CreateDirectory >> ignore)
        let temporary = $"{path}.{Guid.NewGuid():N}.tmp"

        try
            File.WriteAllBytes(temporary, bytes)
            File.Move(temporary, path, true)
        finally
            File.Delete temporary

    /// None when there is no readable record.
    let private load (path: string) : Record option =
        try
            use document = JsonDocument.Parse(File.ReadAllBytes path)

            if document.RootElement.GetProperty("schemaVersion").GetInt32() <> 1 then
                None
            else
                document.RootElement.GetProperty("files").EnumerateObject()
                |> Seq.choose (fun file -> file.Value.GetString() |> Option.ofObj |> Option.map (fun value -> file.Name, value))
                |> Map.ofSeq
                |> Some
        with _ ->
            None

    let private save (path: string) (record: Record) =
        use stream = new MemoryStream()
        use writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteNumber("schemaVersion", 1)
        writer.WriteStartObject "files"
        record |> Map.iter (fun file value -> writer.WriteString(file, value))
        writer.WriteEndObject()
        writer.WriteEndObject()
        writer.Flush()
        writeState path (stream.ToArray())

    /// The record of the repository, if there is one.
    let read (run: Runner) = recordPath run |> Option.bind load

    let private observe (run: Runner) =
        match topLevel run, recordPath run, everything run with
        | Some top, Some path, Some existing when not (hasCommits run) ->
            let full (file: string) = Path.Combine(top, file)

            let unchanged =
                load path
                |> Option.defaultValue Map.empty
                |> Map.filter (fun file value -> fingerprint (full file) = Some value)

            let conditorContent = unchanged |> Map.values |> Set.ofSeq

            Some
                { TopLevel = top
                  RecordPath = path
                  Unchanged = unchanged |> Map.keys |> Set.ofSeq
                  Existing = existing
                  PersonContent =
                    Set.toArray existing
                    |> Array.filter (unchanged.ContainsKey >> not)
                    |> Array.Parallel.choose (full >> content)
                    |> Array.filter (conditorContent.Contains >> not)
                    |> Set.ofArray }
        | _ -> None

    /// The person may have written the manifest Conditor was given. The lock
    /// holds its whole content, so the version the lock names counts as written.
    let private lockedManifest (run: Runner) (target: string) (record: Record) =
        let prefix = answer run [ "rev-parse"; "--show-prefix" ] |> Option.map line |> Option.defaultValue ""
        let manifest = Path.Combine(target, "conditor.json")

        if record.ContainsKey(prefix + ".conditor/lock.json") && (LockFile.verifyManifest target manifest).IsOk then
            fingerprint manifest |> Option.map (fun value -> prefix + "conditor.json", value)
        else
            None

    let private update (run: Runner) (target: string) (before: Before) =
        let full (file: string) = Path.Combine(before.TopLevel, file)

        // Not credited to a component: a name that looks like a secret, because
        // the person could have saved it meanwhile, and content that was already
        // there, because a component may rename or back up the person's file.
        let isNew (file: string) =
            not (before.Existing.Contains file)
            && not (SecretNames.isLikely file)
            && not (content (full file) |> Option.exists before.PersonContent.Contains)

        let created =
            (untracked run |> Option.defaultValue [])
            @ (staged run |> Option.defaultValue [] |> List.filter (snd >> not) |> List.map fst)
            |> List.filter isNew

        let written =
            Seq.append created before.Unchanged
            |> Seq.choose (fun file -> fingerprint (full file) |> Option.map (fun value -> file, value))
            |> Map.ofSeq

        // Read again: another command may have recorded its files meanwhile.
        let previous = load before.RecordPath |> Option.defaultValue Map.empty
        let record = written |> Map.fold (fun record file value -> Map.add file value record) previous

        let complete =
            lockedManifest run target record
            |> Option.fold (fun record (file, value) -> Map.add file value record) record

        if complete <> previous then
            save before.RecordPath complete

    let rec private nearestExisting (path: string) =
        match Path.GetDirectoryName path |> Option.ofObj with
        | Some parent when not (Directory.Exists path) -> nearestExisting parent
        | _ -> path

    /// Runs `action`, a command that writes to `target`, and records the files
    /// it created, also when it fails part way or is interrupted (Ctrl-C,
    /// SIGTERM). Trouble with the record never fails the command: `repo create`
    /// then names the files instead. `runIn directory` runs a process there;
    /// `target` need not exist yet.
    let recording (runIn: string -> Runner) (target: string) (action: unit -> 'result) =
        let target = Path.GetFullPath target
        let before = try observe (runIn (nearestExisting target)) with _ -> None

        match before with
        | None -> action ()
        | Some before ->
            let gate = obj ()
            let record () = lock gate (fun () -> try update (runIn target) target before with _ -> ())

            let onSignal signal =
                try
                    Some(PosixSignalRegistration.Create(signal, fun _ -> record ()))
                with _ ->
                    None

            let registrations = [ PosixSignal.SIGINT; PosixSignal.SIGTERM; PosixSignal.SIGHUP ] |> List.choose onSignal

            try
                action ()
            finally
                record ()
                registrations |> List.iter _.Dispose()
