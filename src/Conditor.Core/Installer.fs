namespace Conditor.Core

open System
open System.IO

module Installer =
    let private normalize (value: string) =
        let carriageReturn = string (char 13)
        let lineFeed = string (char 10)
        value.Replace(carriageReturn + lineFeed, lineFeed)

    let private sourceEntrypointText source =
        match source.Entrypoint with
        | NodeScript path -> $"node {path}"
        | FileArtifact path -> $"file {path}"

    let private commandText (action: PlanAction) =
        match action.Execution with
        | ExternalProcess(executable, arguments) ->
            String.Join(" ", executable :: arguments)
        | GitHubSourceProcess(source, arguments) ->
            let suffix =
                if arguments.IsEmpty then
                    String.Empty
                else
                    " " + String.Join(" ", arguments)

            $"github:{source.Repository}#{source.Commit} -> {sourceEntrypointText source}{suffix}"
        | EnsureFile(relativePath, _) ->
            $"ensure {relativePath}"
        | EnsureManagedRegion(relativePath, regionId, _) ->
            $"ensure managed region {regionId} in {relativePath}"
        | MaterializeSourceFile(source, relativePath) ->
            $"materialize github:{source.Repository}#{source.Commit} -> {relativePath}"
        | EnsurePraxisMission mission ->
            $"praxis mission {mission.Id} -> ready"
        | EnsureNugetFeed(release, _, effects) ->
            [ yield $"nuget feed {release.Id}@{release.Version} -> {NugetFeed.FeedDirectory}"
              yield! NugetFeed.plannedText effects.Sources |> Option.toList
              for path in effects.Replaced do
                  yield $"will replace {path}, because its bytes did not match the Registry digest" ]
            |> String.concat "; "
        | VerifyNugetFeed release ->
            $"verify nuget feed {release.Id}@{release.Version} in {NugetFeed.FeedDirectory}"

    /// The lines that say what a finished plan's feeds changed.
    let feedOutcome (plan: InstallationPlan) : string list =
        let effects = plan.Actions |> List.choose (fun action -> match action.Execution with EnsureNugetFeed(_, _, effects) -> Some effects | _ -> None)

        (effects |> List.collect _.Sources |> NugetFeed.writtenText |> Option.toList)
        @ (effects
           |> List.collect _.Replaced
           |> List.map (fun path -> $"Replaced {path}: its bytes did not match the Registry digest."))

    /// Puts the feed's files back when a command that sets one up fails.
    let restoringFeed target (plan: InstallationPlan) (action: unit -> Result<'value, string list>) =
        if plan.Actions |> List.exists (fun step -> step.Kind = NugetFeedInstall) then
            NugetFeed.restoringOnFailure target action
        else
            action ()

    let private safePath target relativePath =
        let root = Path.GetFullPath target
        let full = Path.GetFullPath(Path.Combine(root, relativePath))
        let rootPrefix =
            root.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar

        let comparison =
            if OperatingSystem.IsWindows() then
                StringComparison.OrdinalIgnoreCase
            else
                StringComparison.Ordinal

        if full.StartsWith(rootPrefix, comparison) then Some full else None

    let private ensureParent (fullPath: string) =
        match Path.GetDirectoryName(fullPath) with
        | null -> ()
        | parent when String.IsNullOrWhiteSpace parent -> ()
        | parent -> Directory.CreateDirectory parent |> ignore

    let private ensureFile target relativePath content =
        match safePath target relativePath with
        | None ->
            Error $"Scaffold path escapes the target repository: {relativePath}"
        | Some fullPath when relativePath = ClaudeDefaults.EntryPointPath && File.Exists fullPath ->
            // The thin Claude entry point is written only where none exists at
            // execution time. An earlier action (for example `praxis init`) or the
            // repository itself may already own one; it is kept, never an error.
            Ok()
        | Some fullPath ->
            if File.Exists fullPath then
                let existing = File.ReadAllText fullPath

                if normalize existing = normalize content then
                    Ok()
                else
                    Error $"Scaffold file '{relativePath}' changed after planning; Conditor will not overwrite it."
            else
                ensureParent fullPath
                let temporary = $"{fullPath}.conditor-{Guid.NewGuid():N}.tmp"

                try
                    try
                        File.WriteAllText(temporary, content)
                        File.Move(temporary, fullPath)
                        Ok()
                    with ex ->
                        Error $"Unable to create scaffold file '{relativePath}': {ex.Message}"
                finally
                    if File.Exists temporary then
                        File.Delete temporary


    /// Region markers use the host file's own comment syntax: `#` lines in
    /// files whose syntax has no block comments (.gitignore and similar),
    /// HTML comments in Markdown.
    let private usesHashComments (relativePath: string) =
        match Path.GetFileName relativePath with
        | ".gitignore"
        | ".gitattributes"
        | ".dockerignore"
        | ".npmignore" -> true
        | _ -> false

    let private managedRegionStart relativePath regionId =
        if usesHashComments relativePath then
            $"# conditor:{regionId}:start"
        else
            $"<!-- conditor:{regionId}:start -->"

    let private managedRegionEnd relativePath regionId =
        if usesHashComments relativePath then
            $"# conditor:{regionId}:end"
        else
            $"<!-- conditor:{regionId}:end -->"

    let private renderManagedRegion (relativePath: string) (regionId: string) (content: string) =
        let body = normalize content |> fun value -> value.TrimEnd('\r', '\n')
        $"{managedRegionStart relativePath regionId}\n{body}\n{managedRegionEnd relativePath regionId}\n"

    let private writeAtomically (fullPath: string) (content: string) (errorLabel: string) =
        ensureParent fullPath
        let temporary = $"{fullPath}.conditor-{Guid.NewGuid():N}.tmp"

        try
            try
                File.WriteAllText(temporary, content)

                if File.Exists fullPath then
                    File.Move(temporary, fullPath, true)
                else
                    File.Move(temporary, fullPath)

                Ok()
            with ex ->
                Error $"{errorLabel}: {ex.Message}"
        finally
            if File.Exists temporary then
                File.Delete temporary

    /// A JSON file has no comment syntax for region markers: its managed
    /// region is the set of defaults Conditor merges in, additively, keeping
    /// every key and entry the repository already has (DF-CON-2026-A009).
    let private ensureManagedJson (fullPath: string) (relativePath: string) (content: string) =
        let existing = if File.Exists fullPath then Some(File.ReadAllText fullPath) else None

        match ManagedJson.ensure relativePath existing content with
        | Error error -> Error error
        | Ok None -> Ok()
        | Ok(Some merged) -> writeAtomically fullPath merged $"Unable to merge Conditor's defaults into '{relativePath}'"

    let private ensureManagedRegion (target: string) (relativePath: string) (regionId: string) (content: string) =
        match safePath target relativePath with
        | None ->
            Error $"Managed scaffold path escapes the target repository: {relativePath}"
        | Some fullPath when ManagedJson.manages relativePath -> ensureManagedJson fullPath relativePath content
        | Some fullPath ->
            let managed = renderManagedRegion relativePath regionId content

            if not (File.Exists fullPath) then
                writeAtomically fullPath managed $"Unable to create managed scaffold file '{relativePath}'"
            else
                let existing = File.ReadAllText fullPath
                let normalizedExisting = normalize existing
                let startMarker = managedRegionStart relativePath regionId
                let endMarker = managedRegionEnd relativePath regionId
                let startIndex = normalizedExisting.IndexOf(startMarker, StringComparison.Ordinal)
                let endIndex = normalizedExisting.IndexOf(endMarker, StringComparison.Ordinal)

                match startIndex >= 0, endIndex >= 0 with
                | false, false ->
                    let prefix = normalizedExisting.TrimEnd('\r', '\n')

                    let combined =
                        if String.IsNullOrWhiteSpace prefix then
                            managed
                        else
                            $"{prefix}\n\n{managed}"

                    writeAtomically fullPath combined $"Unable to append managed region '{regionId}' to '{relativePath}'"
                | true, true when endIndex > startIndex ->
                    let suffixStart = endIndex + endMarker.Length
                    let prefix = normalizedExisting.Substring(0, startIndex)
                    let suffix = normalizedExisting.Substring(suffixStart)
                    let combined = prefix + managed.TrimEnd('\r', '\n') + suffix

                    if normalize existing = normalize combined then
                        Ok()
                    else
                        writeAtomically fullPath combined $"Unable to update managed region '{regionId}' in '{relativePath}'"
                | _ ->
                    Error $"Managed region '{regionId}' in '{relativePath}' is malformed; Conditor will not overwrite content outside a valid bounded region."

    let private filesEqual left right =
        let leftInfo = FileInfo left
        let rightInfo = FileInfo right

        if leftInfo.Length <> rightInfo.Length then
            false
        else
            use leftStream = File.OpenRead left
            use rightStream = File.OpenRead right
            let leftBuffer = Array.zeroCreate<byte> 81920
            let rightBuffer = Array.zeroCreate<byte> 81920

            let rec compare () =
                let leftCount = leftStream.Read(leftBuffer, 0, leftBuffer.Length)
                let rightCount = rightStream.Read(rightBuffer, 0, rightBuffer.Length)

                if leftCount <> rightCount then
                    false
                elif leftCount = 0 then
                    true
                else
                    let mutable same = true
                    let mutable index = 0

                    while same && index < leftCount do
                        if leftBuffer[index] <> rightBuffer[index] then
                            same <- false

                        index <- index + 1

                    same && compare ()

            compare ()

    let private materializeSourceFile target componentId source relativePath =
        match safePath target relativePath with
        | None ->
            Error $"Requirement target path escapes the target repository: {relativePath}"
        | Some fullPath ->
            match SourceCache.ensure componentId source with
            | Error errors -> Error(String.Join(Environment.NewLine, errors))
            | Ok checkout ->
                match SourceCache.resolveEntrypoint checkout source with
                | Error errors -> Error(String.Join(Environment.NewLine, errors))
                | Ok sourcePath ->
                    if File.Exists fullPath then
                        if filesEqual sourcePath fullPath then
                            Ok()
                        else
                            Error $"Requirement file '{relativePath}' already exists with different content; Conditor will not overwrite it."
                    else
                        ensureParent fullPath
                        let temporary = $"{fullPath}.conditor-{Guid.NewGuid():N}.tmp"

                        try
                            try
                                File.Copy(sourcePath, temporary, false)
                                File.Move(temporary, fullPath)
                                Ok()
                            with ex ->
                                Error $"Unable to materialize requirement file '{relativePath}': {ex.Message}"
                        finally
                            if File.Exists temporary then
                                File.Delete temporary

    let describe (plan: InstallationPlan) =
        plan.Actions
        |> List.map (fun action -> $"{action.Sequence,2}. {action.ComponentId}@{action.ComponentVersion}: {commandText action}")

    /// Executes the plan. Returns the lock path (Init only) and the review
    /// signals every integrity gate reported; any gate failure stops the plan.
    /// Executes a plan, running its processes with `run`, and returns the lock
    /// path (for init) and the integrity gates' review signals.
    let executeWithSignalsUsing
        (run: string -> PlanAction -> ProcessResult)
        target
        manifestPath
        (plan: InstallationPlan)
        =
        Directory.CreateDirectory target |> ignore

        let stopped (action: PlanAction) details =
            Error(
                [ $"Conditor stopped at action {action.Sequence} ({action.ComponentId})."
                  $"Command: {commandText action}" ]
                @ details
            )

        let rec loop signals actions =
            match actions with
            | [] ->
                let collected = List.rev signals |> List.concat

                if plan.Operation = Init then
                    let lockPath = LockFile.writeWith target manifestPath plan collected
                    Ok(Some lockPath, collected)
                else
                    Ok(None, collected)
            | action :: remaining ->
                match action.Execution with
                | EnsureFile(relativePath, content) ->
                    match ensureFile target relativePath content with
                    | Ok() -> loop signals remaining
                    | Error error -> stopped action [ error ]
                | EnsureManagedRegion(relativePath, regionId, content) ->
                    match ensureManagedRegion target relativePath regionId content with
                    | Ok() -> loop signals remaining
                    | Error error -> stopped action [ error ]
                | MaterializeSourceFile(source, relativePath) ->
                    match materializeSourceFile target action.ComponentId source relativePath with
                    | Ok() -> loop signals remaining
                    | Error error -> stopped action [ error ]
                | EnsurePraxisMission mission ->
                    match Mission.ensure target mission with
                    | Ok() -> loop signals remaining
                    | Error errors -> stopped action errors
                | EnsureNugetFeed(release, previousVersion, _) ->
                    match NugetFeed.ensure (NugetFeed.fetchVendored target NugetFeed.defaultFetch) target previousVersion release with
                    | Ok() -> loop signals remaining
                    | Error errors -> stopped action errors
                | VerifyNugetFeed release ->
                    match NugetFeed.verify target release with
                    | [] -> loop signals remaining
                    | problems -> stopped action problems
                | ExternalProcess _
                | GitHubSourceProcess _ ->
                    let result = run target action

                    match action.Kind with
                    | IntegrityVerifyLifecycle ->
                        match VerificationGate.interpretReport action.ComponentId action.ComponentVersion result with
                        | Ok reported -> loop (reported :: signals) remaining
                        | Error reasons -> stopped action reasons
                    | _ when result.ExitCode = 0 -> loop signals remaining
                    | _ ->
                        stopped
                            action
                            ([ $"Exit code: {result.ExitCode}"
                               result.StandardOutput.Trim()
                               result.StandardError.Trim() ]
                             |> List.filter (String.IsNullOrWhiteSpace >> not))

        restoringFeed target plan (fun () -> loop [] plan.Actions)

    let executeWithSignals target manifestPath (plan: InstallationPlan) =
        executeWithSignalsUsing ProcessRunner.run target manifestPath plan

    let execute target manifestPath (plan: InstallationPlan) =
        executeWithSignals target manifestPath plan |> Result.map fst
