namespace Conditor.Core

open System
open System.IO

module Doctor =
    type FindingSeverity =
        | Info
        | Warning
        | Error

    type Finding =
        { Code: string
          Severity: FindingSeverity
          Area: string
          Detail: string
          Remediation: string option }

    type Report =
        { Project: string
          Healthy: bool
          Findings: Finding list }

    let severityText =
        function
        | Info -> "info"
        | Warning -> "warning"
        | Error -> "error"

    let private addStatusFindings (findings: ResizeArray<Finding>) (report: Status.ProjectStatus) =
        for check in report.Checks do
            let code, remediation =
                match check.Name with
                | "lock" ->
                    "COND-DOC-LOCK",
                    Some "If the declaration is unchanged, run 'conditor repair'. For an intentional supported version change, run 'conditor upgrade --check'."
                | "requirements" ->
                    "COND-DOC-REQ",
                    Some "Restore or remove locally drifted governing artifacts, then run 'conditor repair'. Conditor will not overwrite changed requirement files."
                | "components" ->
                    "COND-DOC-COMP",
                    Some "Run the named component doctor or 'conditor repair'. Resolve local edits to tool-owned files explicitly."
                | "execution" ->
                    "COND-DOC-EXEC",
                    Some "Resolve the reported contract, mission, or verification problem before starting or resuming an agent."
                | other ->
                    $"COND-DOC-{other.ToUpperInvariant()}", None

            let severity =
                match check.State with
                | Status.Healthy -> Info
                | Status.Informational -> Info
                | Status.Failed -> Error

            findings.Add
                { Code = code
                  Severity = severity
                  Area = check.Name
                  Detail = check.Detail
                  Remediation = if severity = Error then remediation else None }

    let private addCompatibilityFindings (findings: ResizeArray<Finding>) target manifest =
        for error in Compatibility.validateIn target manifest do
            findings.Add
                { Code = "COND-DOC-COMPAT"
                  Severity = Error
                  Area = "compatibility"
                  Detail = error
                  Remediation =
                    Some "Run 'conditor compatibility' and edit conditor.json to a qualified component/version/dependency set." }

    /// One planned doctor action's result. A NuGet feed is proven read-only
    /// in process (the lock, every vendored package digest and NuGet.config),
    /// as `conditor verify` proves it; only external lifecycle commands go to
    /// the process runner, which refuses installer-owned actions (WI-0097).
    let private runDoctorAction target (action: PlanAction) =
        match action.Execution with
        | VerifyNugetFeed release ->
            match NugetFeed.verify target release with
            | [] ->
                { ExitCode = 0
                  StandardOutput = $"{release.Id} {release.Version} NuGet feed verified."
                  StandardError = String.Empty }
            | problems ->
                { ExitCode = 1
                  StandardOutput = String.Empty
                  StandardError = String.Join(Environment.NewLine, problems) }
        | _ -> ProcessRunner.run target action

    /// Package sources only this machine has, which the feed's mapping leaves
    /// out. Other machines may not have them, so `verify` passes.
    let private packageSourceFindings target =
        let lost = NugetFeed.lostSources target

        match lost.Inherited @ lost.Unwritable with
        | [] -> []
        | names ->
            let first = if lost.Unwritable.IsEmpty then "Run" else "Give each a plain name, without an address or outer white space. Then run"

            [ { Code = "COND-DOC-NUGET-SOURCES"
                Severity = Warning
                Area = "nuget"
                Detail = $".NET inherits package sources here that NuGet.config does not map, so it does not search them: {NugetConfiguration.shownNames names}."
                Remediation = Some $"{first} 'conditor upgrade' to map them by name in the file you commit. .NET then looks for every package there too, except the feed's own. To keep them unsearched, list them under disabledPackageSources." } ]

    let private lifecycleDoctorFindings target manifest =
        match Planner.create target Doctor manifest with
        | Result.Error errors ->
            errors
            |> List.map (fun error ->
                { Code = "COND-DOC-LIFECYCLE-PLAN"
                  Severity = Error
                  Area = "lifecycle"
                  Detail = error
                  Remediation = Some "Resolve manifest or compatibility errors before lifecycle diagnosis." })
        | Ok plan ->
            plan.Actions
            |> List.map (fun action ->
                let result = runDoctorAction target action
                let detail =
                    [ result.StandardOutput.Trim(); result.StandardError.Trim() ]
                    |> List.filter (String.IsNullOrWhiteSpace >> not)
                    |> function
                        | [] when result.ExitCode = 0 -> $"{action.ComponentId} doctor passed."
                        | [] -> $"{action.ComponentId} doctor exited {result.ExitCode}."
                        | lines -> String.Join(Environment.NewLine, lines)

                if result.ExitCode = 0 then
                    { Code = "COND-DOC-LIFECYCLE"
                      Severity = Info
                      Area = action.ComponentId
                      Detail = detail
                      Remediation = None }
                else
                    { Code = "COND-DOC-LIFECYCLE"
                      Severity = Error
                      Area = action.ComponentId
                      Detail = detail
                      Remediation =
                        Some $"Run the {action.ComponentId} lifecycle remediation named above, then run 'conditor repair' and 'conditor status'." })

    /// The test-environment preflight, only when the repository opted in with
    /// a `conditor.test-environment.json` contract (CON-374). Doctor stays
    /// read-only: no diagnostics files are written. A repository without a
    /// contract gets no finding at all.
    let testEnvironmentFindings (target: string) (environment: string -> string option) =
        let path = Path.Combine(target, TestEnvironment.DefaultContractPath)

        if not (File.Exists path) then
            []
        else
            match TestEnvironment.preflight path environment false with
            | Result.Error errors ->
                errors
                |> List.map (fun error ->
                    { Code = "COND-DOC-TENV-CONTRACT"
                      Severity = Error
                      Area = "test-environment"
                      Detail = error
                      Remediation =
                        Some "Make the contract conform to schemas/conditor-test-environment.schema.json, then run 'conditor test-env preflight'." })
            | Ok report ->
                report.Findings
                |> List.map (fun finding ->
                    { Code = "COND-DOC-" + finding.Code.Substring("COND-".Length)
                      Severity =
                        match finding.Severity with
                        | TestEnvironment.Info -> Info
                        | TestEnvironment.Warning -> Warning
                        | TestEnvironment.Error -> Error
                      Area = "test-environment"
                      Detail = $"{finding.What} ({finding.Where})"
                      Remediation = finding.Fix })

    /// The acceptance-trust preflight, only when the repository opted in with a
    /// `conditor.acceptance.json` contract (CON-ACC-PREFLIGHT).
    let acceptanceFindings (target: string) runVerifier =
        let path = Path.Combine(target, AcceptancePreflight.DefaultContractPath)

        if not (File.Exists path) then
            []
        else
            match AcceptancePreflight.preflight target path runVerifier with
            | Result.Error errors ->
                errors
                |> List.map (fun error ->
                    { Code = "COND-DOC-ACC-CONTRACT"
                      Severity = Error
                      Area = "acceptance"
                      Detail = error
                      Remediation = Some "Make conditor.acceptance.json conform to schemas/conditor-acceptance-preflight.schema.json." })
            | Ok report ->
                report.Findings
                |> List.map (fun finding ->
                    { Code = "COND-DOC-" + finding.Code.Substring("COND-".Length)
                      Severity =
                        match finding.Severity with
                        | AcceptancePreflight.Passing -> Info
                        | AcceptancePreflight.Blocking -> Error
                      Area = "acceptance"
                      Detail = $"{finding.Subject}: {finding.Detail}"
                      Remediation = finding.OwnerAction })

    let inspect target manifestPath manifest =
        let findings = ResizeArray<Finding>()

        addCompatibilityFindings findings target manifest

        let status = Status.inspect target manifestPath manifest
        addStatusFindings findings status

        lifecycleDoctorFindings target manifest
        |> List.iter findings.Add

        packageSourceFindings target
        |> List.iter findings.Add

        testEnvironmentFindings target TestEnvironment.processEnvironment
        |> List.iter findings.Add

        acceptanceFindings target AcceptancePreflight.processVerifier
        |> List.iter findings.Add

        let result = List.ofSeq findings

        { Project = manifest.Name
          Healthy = result |> List.forall (fun finding -> finding.Severity <> Error)
          Findings = result }
