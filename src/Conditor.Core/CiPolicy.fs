namespace Conditor.Core

open System
open System.IO
open System.Text.Json.Nodes

/// A concurrency setting, at workflow or job level.
type WorkflowConcurrency =
    { Group: string
      CancelInProgress: string option
      Line: int }

/// One job, read only as far as the CI policy needs.
type WorkflowJob =
    { Id: string
      Line: int
      If: string option
      TimeoutMinutes: string option
      Uses: string option
      Concurrency: WorkflowConcurrency option }

/// A GitHub Actions workflow, read only as far as the CI policy needs.
type Workflow =
    { Path: string
      Triggers: string list
      /// The `push` trigger's branch filter: None when `push` runs for every branch.
      PushFiltered: bool
      DispatchInputs: string list
      Concurrency: WorkflowConcurrency option
      Jobs: WorkflowJob list }

/// One breach of the CI policy.
type CiFinding =
    { Rule: string
      Path: string
      Line: int
      Message: string }

/// The CI policy's verdict over a repository's workflows.
type CiPolicyReport =
    { Workflows: string list
      Findings: CiFinding list }

    member this.Passed = List.isEmpty this.Findings

/// The CI policy (Indy-init R7-REM-004): the workflow shapes that starved
/// Rehearsal 6's CI for 124 minutes are findings, before they can run.
///
/// - CIP-000 a workflow this check cannot read (fails closed, never passes);
/// - CIP-001 a per-commit concurrency group in a push or pull-request
///   workflow, at workflow or job level (superseded runs pile up), unless it
///   is per commit only on main (GV-CI-BATCH-001: the per-commit part is
///   selected only under `github.ref == 'refs/heads/<branch>'`, with
///   `github.ref` as the fallback, and every other ref cancels in progress);
/// - CIP-002 a push or pull-request workflow with no workflow-level group;
/// - CIP-003 a pull-request workflow that does not cancel superseded runs;
/// - CIP-004 a job-level `always()` or un-negated `cancelled()` (it runs
///   even when the run is cancelled; use `!cancelled()`);
/// - CIP-005 a job that runs steps with no `timeout-minutes`;
/// - CIP-006 an unfiltered `push` together with `pull_request` (every
///   pull-request push runs twice);
/// - CIP-008 a pull-request workflow whose group is shared by every ref;
/// - CIP-007 a candidate workflow that development pushes, or another
///   candidate, can cancel: it must be dispatch-only, keyed on its candidate
///   input, and never cancel in progress.
///
/// The reader understands the block and flow YAML that workflows use for
/// `on`, `concurrency` and job keys. Anchors, aliases, merge keys and lines
/// it cannot place in those sections are CIP-000.
[<RequireQualifiedAccess>]
module CiPolicy =

    type private Line = { Number: int; Indent: int; Text: string }

    type private Entry =
        | Pair of key: string * value: string option * line: int * children: Entry list
        | Item of text: string * line: int * children: Entry list
        | Unreadable of line: int * text: string

    /// The line without its comment: a `#` at the start or after whitespace,
    /// outside quotes.
    let private uncomment (text: string) =
        let rec scan index quote previous =
            if index >= text.Length then
                text
            else
                let c = text.[index]

                match quote with
                | Some q when c = q -> scan (index + 1) None c
                | Some _ -> scan (index + 1) quote c
                | None when c = '\'' || c = '"' -> scan (index + 1) (Some c) c
                | None when c = '#' && (index = 0 || Char.IsWhiteSpace previous) -> text.Substring(0, index)
                | None -> scan (index + 1) None c

        scan 0 None ' '

    let private lines (text: string) =
        text.Replace("\r\n", "\n").Split('\n')
        |> Array.mapi (fun index raw ->
            let content = (uncomment raw).TrimEnd()

            { Number = index + 1
              Indent = content.Length - content.TrimStart().Length
              Text = content.Trim() })
        |> Array.filter (fun line -> line.Text <> "" && line.Text <> "---")
        |> List.ofArray

    let private unquote (text: string) =
        let text = text.Trim()

        if text.Length >= 2 && ((text.StartsWith "'" && text.EndsWith "'") || (text.StartsWith "\"" && text.EndsWith "\"")) then
            text.Substring(1, text.Length - 2)
        else
            text

    /// `key: value` or `key:`, with an optionally quoted key.
    let private keyValue (text: string) =
        let key, rest =
            if text.StartsWith "\"" || text.StartsWith "'" then
                let close = text.IndexOf(text.[0], 1)
                if close < 0 then "", "" else text.Substring(1, close - 1), text.Substring(close + 1)
            else
                let colon = text.IndexOf ':'
                if colon <= 0 then "", "" else text.Substring(0, colon), text.Substring colon

        if key = "" || not (rest.StartsWith ":") || key.Contains ' ' && not (text.StartsWith "\"" || text.StartsWith "'") then
            None
        elif rest = ":" then
            Some(key, None)
        elif Char.IsWhiteSpace rest.[1] then
            let value = rest.Substring(1).Trim()
            Some(key, (if value = "" then None else Some value))
        else
            None

    let private isBlockScalar (value: string) =
        value.Length <= 3 && (value.StartsWith "|" || value.StartsWith ">")

    let private joined (deeper: Line list) =
        deeper |> List.map _.Text |> String.concat " "

    let rec private block (lines: Line list) : Entry list =
        match lines with
        | [] -> []
        | first :: _ ->
            let indent = first.Indent

            let rec go acc remaining =
                match remaining with
                | [] -> List.rev acc
                | (line: Line) :: rest when line.Indent = indent ->
                    let deeper = rest |> List.takeWhile (fun next -> next.Indent > indent)
                    go (entry line deeper :: acc) (List.skip deeper.Length rest)
                | line :: rest -> go (Unreadable(line.Number, line.Text) :: acc) rest

            go [] lines

    and private entry (line: Line) (deeper: Line list) =
        if line.Text = "-" || line.Text.StartsWith "- " then
            Item(line.Text.Substring(1).Trim(), line.Number, block deeper)
        else
            match keyValue line.Text with
            | Some(key, Some value) when isBlockScalar value -> Pair(key, Some(joined deeper), line.Number, [])
            // A plain or quoted scalar continued on deeper lines.
            | Some(key, Some value) when not deeper.IsEmpty -> Pair(key, Some(value + " " + joined deeper), line.Number, [])
            | Some(key, value) -> Pair(key, value, line.Number, block deeper)
            | None -> Unreadable(line.Number, line.Text)

    let private find (key: string) (entries: Entry list) =
        entries
        |> List.tryPick (function
            | Pair(k, value, line, children) when k = key -> Some(value, line, children)
            | _ -> None)

    let private value key entries =
        find key entries |> Option.bind (fun (value, _, _) -> value) |> Option.map unquote

    let private isFlowMapping (text: string) = text.StartsWith "{" && text.EndsWith "}"

    /// The top-level `key: value` pairs of a one-line flow mapping `{a: b, c: [x, y]}`,
    /// split at commas outside brackets and quotes; None when it is not one.
    let private flowMapping (text: string) =
        if not (isFlowMapping text) then
            None
        else
            let inner = text.Substring(1, text.Length - 2)

            let rec split index depth quote start acc =
                if index >= inner.Length then
                    List.rev (inner.Substring start :: acc)
                else
                    match inner.[index], quote with
                    | c, Some q when c = q -> split (index + 1) depth None start acc
                    | _, Some _ -> split (index + 1) depth quote start acc
                    | ('\'' | '"') as c, None -> split (index + 1) depth (Some c) start acc
                    | ('[' | '{'), None -> split (index + 1) (depth + 1) None start acc
                    | (']' | '}'), None -> split (index + 1) (depth - 1) None start acc
                    | ',', None when depth = 0 -> split (index + 1) depth None (index + 1) (inner.Substring(start, index - start) :: acc)
                    | _ -> split (index + 1) depth None start acc

            let parts = split 0 0 None 0 [] |> List.map _.Trim() |> List.filter ((<>) "")

            let pairs =
                parts
                |> List.map (fun part ->
                    match keyValue part with
                    | Some(key, value) -> Some(unquote key, value |> Option.defaultValue "")
                    | None -> None)

            if pairs |> List.forall Option.isSome then Some(pairs |> List.choose id) else None

    /// `[a, b]`, a single scalar, or a block of `- item` entries.
    let private sequence (value: string option) (children: Entry list) =
        match value with
        | Some text when text.StartsWith "[" && text.EndsWith "]" ->
            text.Substring(1, text.Length - 2).Split(',') |> Array.map unquote |> Array.filter ((<>) "") |> List.ofArray
        | Some text -> [ unquote text ]
        | None ->
            children
            |> List.choose (function
                | Item(text, _, _) -> Some(unquote text)
                | _ -> None)

    let private unreadable (entries: Entry list) =
        entries
        |> List.choose (function
            | Unreadable(line, text) -> Some(line, text)
            // A flow mapping the reader does not take apart (a job, or nested
            // trigger settings) is not read as a scalar: it fails closed.
            | Pair(key, Some value, line, _) when value.StartsWith "{" && flowMapping value |> Option.isNone -> Some(line, $"{key}: {value}")
            | Pair(key, value, line, _) when key.StartsWith "<<" || key.StartsWith "&" || key.StartsWith "*" -> Some(line, key)
            | Pair(key, Some value, line, _) when value.StartsWith "&" || value.StartsWith "*" -> Some(line, $"{key}: {value}")
            | _ -> None)

    let private concurrency (entries: Entry list) =
        find "concurrency" entries
        |> Option.map (fun (scalar, line, children) ->
            match scalar |> Option.bind flowMapping, scalar with
            | Some pairs, _ ->
                let get key = pairs |> List.tryFind (fst >> (=) key) |> Option.map (snd >> unquote)

                { Group = get "group" |> Option.defaultValue ""
                  CancelInProgress = get "cancel-in-progress"
                  Line = line }
            | None, Some group ->
                { Group = unquote group
                  CancelInProgress = None
                  Line = line }
            | None, None ->
                { Group = value "group" children |> Option.defaultValue ""
                  CancelInProgress = value "cancel-in-progress" children
                  Line = find "group" children |> Option.map (fun (_, groupLine, _) -> groupLine) |> Option.defaultValue line })

    let private job (id: string) (line: int) (children: Entry list) =
        { Id = id
          Line = line
          If = value "if" children
          TimeoutMinutes = value "timeout-minutes" children
          Uses = value "uses" children
          Concurrency = concurrency children }

    /// The workflow, or the lines this check could not read (CIP-000).
    let parse (path: string) (text: string) : Result<Workflow, (int * string) list> =
        let top = block (lines text)
        let on = find "on" top |> Option.orElse (find "true" top)
        let jobs = find "jobs" top |> Option.map (fun (_, _, children) -> children) |> Option.defaultValue []

        let onMapping = on |> Option.bind (fun (scalar, _, _) -> scalar) |> Option.bind flowMapping

        let triggers, onChildren =
            match on with
            | Some(Some value, _, _) when isFlowMapping value ->
                match onMapping with
                | Some pairs -> pairs |> List.map fst, []
                | None -> [], []
            | Some(Some value, _, _) -> sequence (Some value) [], []
            | Some(None, _, children) ->
                children
                |> List.choose (function
                    | Pair(key, _, _, _) -> Some key
                    | Item(text, _, _) -> Some(unquote text)
                    | Unreadable _ -> None),
                children
            | None -> [], []

        // `branches` (without a catch-all pattern) or `tags` filter `push`;
        // `branches-ignore` and `tags-ignore` still run on nearly every branch.
        let pushFilter (settings: (string * string list) list) =
            let patterns key = settings |> List.tryFind (fst >> (=) key) |> Option.map snd
            let catchAll = List.exists (fun pattern -> pattern = "*" || pattern = "**")

            match patterns "branches", patterns "tags" with
            | Some branches, _ when not branches.IsEmpty && not (catchAll branches) -> true
            | None, Some _ -> true
            | _ -> false

        let pushFiltered =
            match find "push" onChildren, onMapping |> Option.bind (List.tryFind (fst >> (=) "push")) with
            | Some(Some text, _, _), _
            | None, Some(_, text) ->
                flowMapping text
                |> Option.map (List.map (fun (key, v) -> key, sequence (Some v) []) >> pushFilter)
                |> Option.defaultValue false
            | Some(None, _, children), _ ->
                [ "branches"; "tags" ]
                |> List.choose (fun key -> find key children |> Option.map (fun (v, _, c) -> key, sequence v c))
                |> pushFilter
            | None, None -> false

        let inputs =
            find "workflow_dispatch" onChildren
            |> Option.bind (fun (_, _, children) -> find "inputs" children)
            |> Option.map (fun (_, _, children) ->
                children
                |> List.choose (function
                    | Pair(key, _, _, _) -> Some key
                    | _ -> None))
            |> Option.defaultValue []

        let jobKeys =
            jobs
            |> List.collect (function
                | Pair(_, _, _, children) -> children
                | _ -> [])

        let concurrencyChildren =
            find "concurrency" top |> Option.map (fun (_, _, children) -> children) |> Option.defaultValue []

        let problems =
            [ yield! unreadable top
              yield! unreadable onChildren
              yield! unreadable concurrencyChildren
              yield! unreadable jobs
              yield! unreadable jobKeys
              // A job written as a flow mapping hides its `if`, timeout and group.
              for entry in jobs do
                  match entry with
                  | Pair(id, Some value, line, _) when isFlowMapping value -> yield line, $"{id}: {value}"
                  | _ -> ()
              if on.IsNone then
                  yield 1, "no `on:` trigger section"
              match on with
              | Some(Some value, line, _) when isFlowMapping value && onMapping.IsNone -> yield line, $"on: {value}"
              | _ -> ()
              // Dispatch inputs written as a flow mapping cannot be read, so a
              // candidate input could go unseen.
              match find "workflow_dispatch" onChildren, onMapping |> Option.bind (List.tryFind (fst >> (=) "workflow_dispatch")) with
              | Some(Some text, line, _), _ when text.Contains "inputs" -> yield line, $"workflow_dispatch: {text}"
              | None, Some(_, text) when text.Contains "inputs" -> yield (on |> Option.map (fun (_, l, _) -> l) |> Option.defaultValue 1), $"workflow_dispatch: {text}"
              | _ -> ()
              if triggers.IsEmpty then
                  yield (on |> Option.map (fun (_, line, _) -> line) |> Option.defaultValue 1), "no trigger could be read" ]

        if not problems.IsEmpty then
            Error problems
        else
            Ok
                { Path = path
                  Triggers = triggers
                  PushFiltered = pushFiltered
                  DispatchInputs = inputs
                  Concurrency = concurrency top
                  Jobs =
                    jobs
                    |> List.choose (function
                        | Pair(id, _, line, children) -> Some(job id line children)
                        | _ -> None) }

    let private developmentTriggers = [ "push"; "pull_request"; "pull_request_target" ]

    /// Triggers whose runs repeat per commit or per upstream run, so a
    /// per-commit group piles them up too.
    let private repeatingTriggers = developmentTriggers @ [ "workflow_run"; "workflow_call"; "merge_group" ]

    let private perCommitMarkers =
        [ "github.sha"
          "github.run_id"
          "github.run_number"
          "github.run_attempt"
          "github.event.after"
          "github.event.pull_request.head.sha"
          "github.event.head_commit.id"
          "github['sha']"
          "github[\"sha\"]"
          "github['run_id']"
          "github[\"run_id\"]" ]

    /// What distinguishes one ref's runs from another's in a group.
    let private refMarkers =
        [ "github.ref"
          "github.head_ref"
          "github.ref_name"
          "github.event.number"
          "github.event.pull_request.number"
          "github['ref']"
          "github[\"ref\"]"
          "github['head_ref']" ]

    let private normalized (text: string) =
        text.ToLowerInvariant().Replace(" ", "")

    /// True when a group names one commit or one run: every push then gets a
    /// group of its own and nothing is ever superseded.
    let isPerCommit (group: string) =
        let group = normalized group
        perCommitMarkers |> List.exists group.Contains

    let private isExpression (text: string) = text.Contains "${{"

    /// `true`, or an expression that is not the literal `${{ false }}`.
    let private mayCancel (cancel: string) =
        let n = normalized cancel
        n = "true" || (isExpression cancel && n <> "${{false}}")

    /// The `${{ … }}` expressions in a normalized group, and the text outside them.
    let private expressions (n: string) =
        let matches = Text.RegularExpressions.Regex.Matches(n, @"\$\{\{(.*?)\}\}")

        (matches |> Seq.map _.Groups[1].Value |> List.ofSeq,
         Text.RegularExpressions.Regex.Replace(n, @"\$\{\{.*?\}\}", ""))

    let private hasPerCommitMarker (text: string) = perCommitMarkers |> List.exists text.Contains

    /// `github.ref == 'refs/heads/<branch>' && <per commit> || github.ref`,
    /// normalized: the branch when the expression has exactly this shape.
    let private mainOnlySelection (expression: string) =
        let pattern =
            @"^\(?(?:github\.ref=='refs/heads/(?<a>[^'&|]+)'|'refs/heads/(?<b>[^'&|]+)'==github\.ref)\)?&&(?<commit>[^&|]+)\|\|(?<fallback>[^&|]+)$"

        let m = Text.RegularExpressions.Regex.Match(expression, pattern)

        if m.Success
           && hasPerCommitMarker m.Groups["commit"].Value
           && m.Groups["fallback"].Value = "github.ref" then
            Some(if m.Groups["a"].Success then m.Groups["a"].Value else m.Groups["b"].Value)
        else
            None

    /// `true`, or `${{ github.ref != 'refs/heads/<branch>' }}`: superseded runs
    /// on every other ref are cancelled.
    let private cancelsOffBranch (branch: string) (cancel: string option) =
        match cancel |> Option.map normalized with
        | Some "true" -> true
        | Some n ->
            n = $"${{{{github.ref!='refs/heads/{branch}'}}}}"
            || n = $"${{{{'refs/heads/{branch}'!=github.ref}}}}"
        | None -> false

    /// True when a group is per commit only on one branch (GV-CI-BATCH-001):
    /// its only per-commit marker sits in
    /// `github.ref == 'refs/heads/<branch>' && … || github.ref`, and every
    /// other ref cancels its superseded runs. Main receives only merges, so
    /// each merge is validated and never cancelled, while pull-request and
    /// branch pushes share one cancelling group per ref.
    let isPerCommitOnlyOnMain (concurrency: WorkflowConcurrency) =
        let expressions, literal = expressions (normalized concurrency.Group)
        let perCommit = expressions |> List.filter hasPerCommitMarker

        match perCommit with
        | [ expression ] when not (hasPerCommitMarker literal) ->
            mainOnlySelection expression
            |> Option.exists (fun branch -> cancelsOffBranch branch concurrency.CancelInProgress)
        | _ -> false

    /// A CIP-001 group: per commit, and not per commit only on main.
    let private startsPerCommitRuns (concurrency: WorkflowConcurrency) =
        isPerCommit concurrency.Group && not (isPerCommitOnlyOnMain concurrency)

    /// A job condition that runs in a cancelled run: `always()` (unless
    /// `!cancelled()` also holds) or a `cancelled()` that is not negated.
    let runsWhenCancelled (condition: string) =
        let n = normalized condition
        (n.Contains "always()" && not (n.Contains "!cancelled()"))
        || Text.RegularExpressions.Regex.IsMatch(n, @"(?<!!)cancelled\(\)")

    let private finding (workflow: Workflow) rule line message =
        { Rule = rule
          Path = workflow.Path
          Line = line
          Message = message }

    let private candidateInputs (workflow: Workflow) =
        workflow.DispatchInputs
        |> List.filter (fun input ->
            let name = input.ToLowerInvariant()
            name.Contains "candidate" || name.Contains "sha")

    /// Every finding for one workflow.
    let check (workflow: Workflow) : CiFinding list =
        let development = workflow.Triggers |> List.exists (fun t -> List.contains t developmentTriggers)
        let repeating = workflow.Triggers |> List.exists (fun t -> List.contains t repeatingTriggers)
        let pullRequests = workflow.Triggers |> List.exists (fun t -> t = "pull_request" || t = "pull_request_target")
        let at = finding workflow
        let candidates = candidateInputs workflow

        [ // CIP-001 and CIP-002: one group per ref, never per commit.
          if development && workflow.Concurrency.IsNone then
              yield at "CIP-002" 1 "a push or pull-request workflow has no workflow-level concurrency group, so superseded runs accumulate"

          if repeating then
              match workflow.Concurrency with
              | Some c when startsPerCommitRuns c ->
                  yield at "CIP-001" c.Line $"concurrency group `{c.Group}` is per commit: every push runs in parallel and none is superseded (Rehearsal 6 starvation)"
              | _ -> ()

              for job in workflow.Jobs do
                  match job.Concurrency with
                  | Some c when startsPerCommitRuns c -> yield at "CIP-001" c.Line $"job `{job.Id}`: concurrency group `{c.Group}` is per commit"
                  | _ -> ()

          // CIP-003: superseded pull-request runs are cancelled.
          if pullRequests then
              match workflow.Concurrency with
              | Some { CancelInProgress = Some cancel } when mayCancel cancel -> ()
              | Some c -> yield at "CIP-003" c.Line "a pull-request workflow does not cancel superseded runs (`cancel-in-progress: true`)"
              | None -> ()

          // CIP-008: groups are repository-wide, so a pull-request workflow's
          // group must separate refs; a fixed group lets every pull-request
          // push cancel main's run.
          if pullRequests then
              match workflow.Concurrency with
              | Some c when not (startsPerCommitRuns c) && not (refMarkers |> List.exists (normalized c.Group).Contains) ->
                  yield at "CIP-008" c.Line $"concurrency group `{c.Group}` is shared by every ref: a pull-request push cancels or queues main's run; key it on `github.ref`"
              | _ -> ()

          // CIP-004: cancelled runs must not start jobs.
          for job in workflow.Jobs do
              match job.If with
              | Some condition when runsWhenCancelled condition ->
                  yield at "CIP-004" job.Line $"job `{job.Id}`: `if: {condition}` runs even when the run is cancelled; use `!cancelled()`"
              | _ -> ()

          // CIP-005: nothing holds a runner for the six-hour default.
          for job in workflow.Jobs do
              if job.Uses.IsNone && job.TimeoutMinutes.IsNone then
                  yield at "CIP-005" job.Line $"job `{job.Id}` has no `timeout-minutes`"

          // CIP-006: one run per pull-request push, not two.
          if List.contains "push" workflow.Triggers && pullRequests && not workflow.PushFiltered then
              yield at "CIP-006" 1 "`push` runs for every branch and `pull_request` too: every pull-request push runs twice; filter `push` to `branches: [main]`"

          // CIP-007: a candidate's verification is cancelled by nothing.
          if not candidates.IsEmpty then
              if workflow.Triggers |> List.exists (fun t -> t <> "workflow_dispatch" && t <> "workflow_call") then
                  yield at "CIP-007" 1 "a candidate workflow must be dispatch-only: no push, pull request or schedule may start or cancel it"

              match workflow.Concurrency with
              | None -> yield at "CIP-007" 1 "a candidate workflow needs a concurrency group keyed on its candidate input"
              | Some c ->
                  let group = normalized c.Group

                  if not (candidates |> List.exists (fun input -> group.Contains $"inputs.{input.ToLowerInvariant()}")) then
                      yield at "CIP-007" c.Line $"candidate concurrency group `{c.Group}` is not keyed on the candidate input, so another candidate can cancel or queue behind it"

                  if c.CancelInProgress |> Option.exists mayCancel then
                      yield at "CIP-007" c.Line "a candidate workflow must never cancel in progress" ]

    /// The verdict over `(path, text)` workflow files.
    let evaluate (files: (string * string) list) : CiPolicyReport =
        { Workflows = files |> List.map fst
          Findings =
            files
            |> List.collect (fun (path, text) ->
                match parse path text with
                | Ok workflow -> check workflow
                | Error problems ->
                    problems
                    |> List.map (fun (line, text) ->
                        { Rule = "CIP-000"
                          Path = path
                          Line = line
                          Message = $"cannot read `{text}`; the policy fails closed" })) }

    /// The repository's `.github/workflows/*.yml` and `*.yaml` files, as
    /// repository-relative paths and text, in name order.
    let workflowFiles (root: string) =
        let directory = Path.Combine(root, ".github", "workflows")

        if Directory.Exists directory then
            Directory.GetFiles directory
            |> Array.filter (fun file -> file.EndsWith ".yml" || file.EndsWith ".yaml")
            |> Array.sort
            |> Array.map (fun file -> Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllText file)
            |> List.ofArray
        else
            []

    /// The report as `conditor.ci-policy/1` JSON.
    let toJson (report: CiPolicyReport) =
        let findings = JsonArray()

        report.Findings
        |> List.iter (fun f ->
            let item = JsonObject()
            item["rule"] <- JsonValue.Create f.Rule
            item["path"] <- JsonValue.Create f.Path
            item["line"] <- JsonValue.Create f.Line
            item["message"] <- JsonValue.Create f.Message
            findings.Add item)

        let workflows = JsonArray()
        report.Workflows |> List.iter (fun path -> workflows.Add(JsonValue.Create path))
        let root = JsonObject()
        root["schema"] <- JsonValue.Create "conditor.ci-policy/1"
        root["verdict"] <- JsonValue.Create(if report.Passed then "PASS" else "FAIL")
        root["workflows"] <- workflows
        root["findings"] <- findings
        root.ToJsonString(System.Text.Json.JsonSerializerOptions(WriteIndented = true, IndentSize = 2)) + "\n"
