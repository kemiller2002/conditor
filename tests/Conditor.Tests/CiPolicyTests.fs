module CiPolicyTests

open System
open System.IO
open Conditor.Core

/// `conditor ci-policy` (WI-0063, Indy-init R7-REM-004). Each rule on a
/// minimal workflow, the shapes that pass, the reader failing closed, and
/// Rehearsal 6's actual workflows (tests/fixtures/ci-policy/rehearsal-006,
/// copied from indy-init-rehearsal-006 main 41fb6d6), whose per-commit group
/// on main starved CI for 124 minutes.

let private rules (text: string) =
    CiPolicy.evaluate [ ".github/workflows/w.yml", text ]
    |> _.Findings
    |> List.map _.Rule
    |> List.distinct
    |> List.sort

let private repositoryRoot () =
    let rec up (directory: DirectoryInfo | null) =
        match directory with
        | null -> failwith "Conditor.slnx not found above the test assembly"
        | d when File.Exists(Path.Combine(d.FullName, "Conditor.slnx")) -> d.FullName
        | d -> up d.Parent

    up (DirectoryInfo AppContext.BaseDirectory)

let private fixture name =
    let path = Path.Combine(repositoryRoot (), "tests", "fixtures", "ci-policy", "rehearsal-006", name)
    $".github/workflows/{name}", File.ReadAllText path

let private safe =
    """name: Build and test
on:
  pull_request:
  push:
    branches: [main]
permissions:
  contents: read
concurrency:
  group: ${{ github.workflow }}-${{ github.ref }}
  cancel-in-progress: true
jobs:
  build:
    runs-on: ubuntu-latest
    timeout-minutes: 20
    steps:
      - run: echo "if: always() inside a step is not a job condition"
      - name: Upload on failure
        if: always()
        run: echo ok
  aggregate:
    needs: build
    if: ${{ !cancelled() }}
    runs-on: ubuntu-latest
    timeout-minutes: 5
    steps:
      - run: echo done
  foundations:
    uses: owner/repo/.github/workflows/verify.yml@v1
"""

let private candidate =
    """name: Candidate acceptance
on:
  workflow_dispatch:
    inputs:
      candidate:
        required: true
        type: string
concurrency:
  group: candidate-acceptance-${{ inputs.candidate }}
  cancel-in-progress: false
jobs:
  verify:
    runs-on: ubuntu-latest
    timeout-minutes: 30
    steps:
      - run: echo verify
"""

let run (check: string -> bool -> unit) =
    // Shapes that pass.
    check "ci-policy: a per-ref, cancelling, filtered, time-limited workflow passes" (rules safe = [])
    check "ci-policy: a step-level always() is not a job condition" (rules safe = [])
    check "ci-policy: a dispatch-only candidate workflow keyed on its input passes" (rules candidate = [])

    check "ci-policy: a dispatch-only operational workflow needs no group"
        (rules "on: workflow_dispatch\njobs:\n  x:\n    runs-on: ubuntu-latest\n    timeout-minutes: 5\n    steps:\n      - run: echo\n" = [])

    // CIP-001: per-commit groups, at workflow and job level.
    check "ci-policy: CIP-001 a per-commit workflow group"
        (rules (safe.Replace("${{ github.workflow }}-${{ github.ref }}", "${{ github.workflow }}-${{ github.sha }}")) = [ "CIP-001" ])

    check "ci-policy: CIP-001 a per-run job group"
        (rules (safe.Replace("    timeout-minutes: 20\n", "    timeout-minutes: 20\n    concurrency:\n      group: build-${{ github.run_id }}\n")) = [ "CIP-001" ])

    // WI-0099, GV-CI-BATCH-001: per commit only on main, one cancelling group
    // per ref everywhere else.
    let batchGroup =
        "${{ github.workflow }}-${{ github.event_name }}-${{ github.ref == 'refs/heads/main' && format('main-{0}', github.sha) || github.ref }}"

    let batchCancel = "${{ github.ref != 'refs/heads/main' }}"

    let workflowGroup (group: string) (cancel: string) =
        safe.Replace(
            "concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n  cancel-in-progress: true\n",
            $"concurrency:\n  group: {group}\n  cancel-in-progress: {cancel}\n"
        )

    let jobGroup (group: string) (cancel: string) =
        safe.Replace(
            "    timeout-minutes: 20\n",
            $"    timeout-minutes: 20\n    concurrency:\n      group: {group}\n      cancel-in-progress: {cancel}\n"
        )

    check "ci-policy: WI-0099 the GV-CI-BATCH-001 workflow group passes" (rules (workflowGroup batchGroup batchCancel) = [])
    check "ci-policy: WI-0099 the GV-CI-BATCH-001 job group passes" (rules (jobGroup batchGroup batchCancel) = [])

    check "ci-policy: WI-0099 the GV-CI-BATCH-001 group passes with `cancel-in-progress: true`"
        (rules (workflowGroup batchGroup "true") = [])

    check "ci-policy: WI-0099 the GV-CI-BATCH-001 group on another default branch passes"
        (rules (workflowGroup (batchGroup.Replace("refs/heads/main", "refs/heads/trunk")) (batchCancel.Replace("main", "trunk"))) = [])

    check "ci-policy: WI-0099 the GV-CI-BATCH-001 shape is per commit, but only on main"
        (CiPolicy.isPerCommit batchGroup
         && CiPolicy.isPerCommitOnlyOnMain { Group = batchGroup; CancelInProgress = Some batchCancel; Line = 1 })

    // Negative controls: every other per-commit group is still CIP-001.
    let negative =
        [ "a plain `${{ github.sha }}` group", "${{ github.sha }}", batchCancel
          "`format('main-{0}', github.sha)` with no ref condition",
          "${{ github.workflow }}-${{ format('main-{0}', github.sha) }}",
          batchCancel
          "the inverted condition (per commit off main)",
          "${{ github.workflow }}-${{ github.ref != 'refs/heads/main' && format('main-{0}', github.sha) || github.ref }}",
          batchCancel
          "a main-conditioned sha with a sha fallback",
          "${{ github.workflow }}-${{ github.ref == 'refs/heads/main' && format('main-{0}', github.sha) || github.sha }}",
          batchCancel
          "a main-conditioned sha with no fallback",
          "${{ github.workflow }}-${{ github.ref == 'refs/heads/main' && format('main-{0}', github.sha) }}",
          batchCancel
          "a main-conditioned sha with a constant fallback (Rehearsal 6's line 39 shape)",
          "${{ github.workflow }}-${{ github.ref }}${{ github.ref == 'refs/heads/main' && format('-{0}', github.sha) || '' }}",
          batchCancel
          "the GV-CI-BATCH-001 group plus an unconditional run id",
          batchGroup + "-${{ github.run_id }}",
          batchCancel
          "the GV-CI-BATCH-001 group that cancels nothing off main",
          batchGroup,
          "false"
          "the GV-CI-BATCH-001 group with cancellation keyed on another branch",
          batchGroup,
          "${{ github.ref != 'refs/heads/release' }}"
          "the GV-CI-BATCH-001 group conditioned on a pull-request ref",
          batchGroup.Replace("refs/heads/main", "refs/pull/1/merge"),
          batchCancel ]

    for name, group, cancel in negative do
        check $"ci-policy: WI-0099 negative control, workflow level: {name} is CIP-001"
            (rules (workflowGroup group cancel) |> List.contains "CIP-001")

        check $"ci-policy: WI-0099 negative control, job level: {name} is CIP-001"
            (rules (jobGroup group cancel) |> List.contains "CIP-001")

    check "ci-policy: WI-0099 a GV-CI-BATCH-001 group with no cancel-in-progress is CIP-001 and CIP-003"
        (rules (safe.Replace("${{ github.workflow }}-${{ github.ref }}", batchGroup).Replace("  cancel-in-progress: true\n", "")) = [ "CIP-001"; "CIP-003" ])

    check "ci-policy: a per-commit marker is found whatever its spacing" (CiPolicy.isPerCommit "x-${{github.SHA}}")
    check "ci-policy: a per-ref group is not per commit" (not (CiPolicy.isPerCommit "${{ github.workflow }}-${{ github.ref }}"))

    // CIP-002 and CIP-003.
    check "ci-policy: CIP-002 a push workflow without a group"
        (rules (safe.Replace("concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n  cancel-in-progress: true\n", "")) = [ "CIP-002" ])

    check "ci-policy: CIP-003 a pull-request workflow that keeps superseded runs"
        (rules (safe.Replace("cancel-in-progress: true", "cancel-in-progress: false")) = [ "CIP-003" ])

    check "ci-policy: an expression for cancel-in-progress is accepted"
        (rules (safe.Replace("cancel-in-progress: true", "cancel-in-progress: ${{ github.ref != 'refs/heads/main' }}")) = [])

    // CIP-004: job-level always(), in any form.
    check "ci-policy: CIP-004 a job-level always()"
        (rules (safe.Replace("if: ${{ !cancelled() }}", "if: always()")) = [ "CIP-004" ])

    check "ci-policy: CIP-004 always() inside an expression and a folded block"
        (rules (safe.Replace("if: ${{ !cancelled() }}", "if: >-\n      ${{ always() &&\n      needs.build.result == 'success' }}")) = [ "CIP-004" ])

    // CIP-005: a timeout on every job that runs steps; not on reusable calls.
    check "ci-policy: CIP-005 a job without timeout-minutes"
        (rules (safe.Replace("    timeout-minutes: 5\n", "")) = [ "CIP-005" ])

    // CIP-006: unfiltered push with pull_request, in block and flow form.
    check "ci-policy: CIP-006 unfiltered push with pull_request"
        (rules (safe.Replace("  push:\n    branches: [main]\n", "  push:\n")) = [ "CIP-006" ])

    check "ci-policy: CIP-006 in flow form"
        (rules (safe.Replace("on:\n  pull_request:\n  push:\n    branches: [main]\n", "on: [push, pull_request]\n")) = [ "CIP-006" ])

    check "ci-policy: a tag-filtered push is filtered"
        (rules (safe.Replace("    branches: [main]\n", "    tags: ['v*']\n")) = [])

    // CIP-007: a candidate workflow nothing can cancel.
    check "ci-policy: CIP-007 a candidate workflow a push can start"
        (rules (candidate.Replace("on:\n  workflow_dispatch:", "on:\n  push:\n    branches: [main]\n  workflow_dispatch:")) |> List.contains "CIP-007")

    check "ci-policy: CIP-007 a candidate group not keyed on the candidate"
        (rules (candidate.Replace("candidate-acceptance-${{ inputs.candidate }}", "candidate-acceptance")) = [ "CIP-007" ])

    check "ci-policy: CIP-007 a candidate workflow that cancels in progress"
        (rules (candidate.Replace("cancel-in-progress: false", "cancel-in-progress: true")) = [ "CIP-007" ])

    // CIP-000: the reader fails closed.
    check "ci-policy: CIP-000 a workflow with no trigger" (rules "name: x\njobs: {}\n" |> List.contains "CIP-000")

    check "ci-policy: CIP-000 an alias in the concurrency section"
        (rules (safe.Replace("  cancel-in-progress: true", "  cancel-in-progress: *cancel")) = [ "CIP-000" ])

    check "ci-policy: comments and quoted keys are read"
        (rules (safe.Replace("on:\n", "\"on\": # triggers\n")) = [])

    // Independent review of WI-0063 (F1..F8): each case it reproduced.
    let jobOnly = "jobs:\n  b:\n    runs-on: ubuntu-latest\n    timeout-minutes: 5\n    steps:\n      - run: echo\n"

    check "ci-policy: review F1 an `on:` flow mapping is read, and a per-commit group in it is CIP-001"
        (rules ("on: {push: {branches: [main]}, pull_request: {}}\nconcurrency:\n  group: ci-${{ github.sha }}\n  cancel-in-progress: true\n" + jobOnly) |> List.contains "CIP-001")

    check "ci-policy: review F1 an unfiltered `on:` flow mapping without a group is CIP-002 and CIP-006"
        (rules ("on: {push: {}, pull_request: {}}\n" + jobOnly) = [ "CIP-002"; "CIP-006" ])

    check "ci-policy: review F1 a multi-line `on:` flow mapping fails closed"
        (rules ("on: {\n  push: {branches: [main]},\n  pull_request: {}\n}\n" + jobOnly) |> List.contains "CIP-000")

    check "ci-policy: review F2 a group shared by every ref is CIP-008"
        (rules (safe.Replace("${{ github.workflow }}-${{ github.ref }}", "ci")) = [ "CIP-008" ])

    check "ci-policy: review F3 `success() || cancelled()` is CIP-004"
        (rules (safe.Replace("if: ${{ !cancelled() }}", "if: success() || cancelled()")) = [ "CIP-004" ])

    check "ci-policy: review F3 `always() && !cancelled()` is not CIP-004"
        (rules (safe.Replace("if: ${{ !cancelled() }}", "if: always() && !cancelled()")) = [])

    check "ci-policy: review F3 `success() || failure()` is not CIP-004"
        (rules (safe.Replace("if: ${{ !cancelled() }}", "if: success() || failure()")) = [])

    check "ci-policy: review F4 a candidate named `sha` is a candidate"
        (rules (candidate.Replace("      candidate:", "      sha:").Replace("inputs.candidate", "inputs.sha")) = [])

    check "ci-policy: review F4 a `sha` dispatch workflow pushes can cancel is CIP-007"
        (rules (candidate.Replace("      candidate:", "      sha:").Replace("cancel-in-progress: false", "cancel-in-progress: true")) |> List.contains "CIP-007")

    check "ci-policy: review F5 `branches-ignore` does not filter push"
        (rules (safe.Replace("    branches: [main]\n", "    branches-ignore: [nothing]\n")) = [ "CIP-006" ])

    check "ci-policy: review F5 `branches: ['**']` does not filter push"
        (rules (safe.Replace("    branches: [main]\n", "    branches: ['**']\n")) = [ "CIP-006" ])

    check "ci-policy: review F5 a flow-form push filter is a filter"
        (rules (safe.Replace("  push:\n    branches: [main]\n", "  push: {branches: [main]}\n")) = [])

    check "ci-policy: review F6 a per-run group in a workflow_run workflow is CIP-001"
        (rules ("on:\n  workflow_run:\n    workflows: [CI]\n    types: [completed]\nconcurrency:\n  group: post-${{ github.run_id }}\n" + jobOnly) = [ "CIP-001" ])

    check "ci-policy: review F6 `github['sha']` is per commit" (CiPolicy.isPerCommit "x-${{ github['sha'] }}")

    check "ci-policy: review F7 a job written as a flow mapping fails closed"
        (rules (safe + "  c: {runs-on: x, if: always(), steps: [{run: echo}]}\n") |> List.contains "CIP-000")

    check "ci-policy: review F8 a flow-mapping concurrency is read"
        (rules (safe.Replace("concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n  cancel-in-progress: true\n", "concurrency: {group: \"${{ github.workflow }}-${{ github.ref }}\", cancel-in-progress: true}\n")) = [])

    check "ci-policy: review F8 `cancel-in-progress: ${{ false }}` does not cancel"
        (rules (safe.Replace("cancel-in-progress: true", "cancel-in-progress: ${{ false }}")) = [ "CIP-003" ])

    check "ci-policy: review F8 a candidate with `cancel-in-progress: ${{ false }}` passes"
        (rules (candidate.Replace("cancel-in-progress: false", "cancel-in-progress: ${{ false }}")) = [])

    check "ci-policy: review a candidate workflow a schedule can start is CIP-007"
        (rules (candidate.Replace("on:\n  workflow_dispatch:", "on:\n  schedule:\n    - cron: '0 * * * *'\n  workflow_dispatch:")) = [ "CIP-007" ])

    // Rehearsal 6's actual workflows.
    let r6 =
        [ "build-and-test.yml"
          "echelon-foundations.yml"
          "praxis-validation.yml"
          "acceptance-final.yml"
          "cancel-superseded.yml" ]
        |> List.map fixture
        |> CiPolicy.evaluate

    let ruleSet path =
        r6.Findings |> List.filter (fun f -> f.Path = $".github/workflows/{path}") |> List.map _.Rule |> Set.ofList

    let described = r6.Findings |> List.map (fun f -> $"{f.Rule} {f.Path}:{f.Line}") |> String.concat "; "
    check $"ci-policy: Rehearsal 6's workflows fail the policy [{described}]" (not r6.Passed)

    check "ci-policy: Rehearsal 6 build-and-test is caught by its per-commit main group (CIP-001 at line 39)"
        (r6.Findings |> List.exists (fun f -> f.Rule = "CIP-001" && f.Path = ".github/workflows/build-and-test.yml" && f.Line = 39))

    check "ci-policy: Rehearsal 6 foundations: no group, job-level always(), every push runs twice"
        (ruleSet "echelon-foundations.yml" = Set.ofList [ "CIP-002"; "CIP-004"; "CIP-006" ])

    check "ci-policy: Rehearsal 6 praxis-validation: no group, every push runs twice"
        (Set.isSubset (Set.ofList [ "CIP-002"; "CIP-006" ]) (ruleSet "praxis-validation.yml"))

    check "ci-policy: no Rehearsal 6 workflow is unreadable" (r6.Findings |> List.forall (fun f -> f.Rule <> "CIP-000"))

    // The JSON report.
    let json = CiPolicy.toJson r6
    check "ci-policy: the report is conditor.ci-policy/1 with a FAIL verdict" (json.Contains "\"conditor.ci-policy/1\"" && json.Contains "\"FAIL\"")
