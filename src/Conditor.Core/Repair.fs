namespace Conditor.Core

module Repair =
    /// Reconciles the repository and answers the plan it carried out.
    let carryOut target manifestPath (manifest: ProjectManifest) =
        match LockFile.verifyManifest target manifestPath with
        | Error errors -> Error errors
        | Ok() ->
            match Planner.create target Init manifest with
            | Error errors -> Error errors
            | Ok plan ->
                match LockFile.verifyResolvedComponents target plan.Components with
                | Error errors -> Error errors
                | Ok() ->
                    Installer.execute target manifestPath plan
                    |> Result.map (fun _ -> plan)

    let reconcile target manifestPath manifest =
        carryOut target manifestPath manifest |> Result.map ignore<InstallationPlan>
