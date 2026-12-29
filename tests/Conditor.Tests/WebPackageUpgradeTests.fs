module WebPackageUpgradeTests

// The current-upgrade contract for package-distributed web bindings
// (Limen, Forma, Folio). These are `project-binding`/`web-package` Registry
// selections: Conditor must prove the exact source and target releases, change
// the repository's pins only through its package manager, prove the result
// against the Registry digests, and refuse every state it cannot prove.

open System
open System.IO
open System.Security.Cryptography
open System.Text
open Conditor.Core
open Conditor.Core.Workstation

let private joined (values: string list) = String.concat "; " values

let private temp label =
    let path = Path.Combine(Path.GetTempPath(), $"conditor-web-{label}-{Guid.NewGuid():N}")
    Directory.CreateDirectory path |> ignore
    path

let private sha256Bytes (bytes: byte array) =
    Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()

let private sha256File (path: string) = File.ReadAllBytes path |> sha256Bytes

let private integrity (bytes: byte array) =
    "sha512-" + Convert.ToBase64String(SHA512.HashData bytes)

let private formaTargetUrl = "https://github.com/kemiller2002/forma/releases/download/v0.4.1/echelon-foundry-design-system-0.4.1.tgz"

let private limenBytes = Encoding.UTF8.GetBytes "fixture limen 0.7.1 package tarball"
let private formaBytes = Encoding.UTF8.GetBytes "fixture forma 0.4.1 package tarball"

let private formaUrl version =
    $"https://github.com/kemiller2002/forma/releases/download/v{version}/echelon-foundry-design-system-{version}.tgz"

let private limenComponent (packageSha: string) =
    $$"""
    {
      "systemId": "limen",
      "role": "project-binding",
      "required": true,
      "version": "0.7.1",
      "repository": "kemiller2002/limen",
      "tag": "v0.7.1",
      "commit": "{{String.replicate 40 "1"}}",
      "releaseStage": "stable",
      "lifecycleState": "active",
      "distributionClass": "web-package",
      "executable": null,
      "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "c"}}" },
      "distribution": {
        "mechanism": "npm",
        "package": "@echelon-foundry/limen",
        "url": "https://registry.npmjs.org/@echelon-foundry/limen/-/limen-0.7.1.tgz"
      },
      "artifacts": [
        { "name": "echelon-foundry-limen-0.7.1.tgz", "purpose": "package", "platform": null, "sha256": "{{packageSha}}" }
      ]
    }"""

let private formaComponent (packageSha: string) =
    $$"""
    {
      "systemId": "forma",
      "role": "project-binding",
      "required": true,
      "version": "0.4.1",
      "repository": "kemiller2002/forma",
      "tag": "v0.4.1",
      "commit": "{{String.replicate 40 "2"}}",
      "releaseStage": "stable",
      "lifecycleState": "active",
      "distributionClass": "web-package",
      "executable": null,
      "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "c"}}" },
      "distribution": {
        "mechanism": "github-release",
        "package": "@echelon-foundry/design-system",
        "url": "https://github.com/kemiller2002/forma/releases/tag/v0.4.1"
      },
      "artifacts": [
        { "name": "echelon-foundry-design-system-0.4.1.tgz", "purpose": "package", "platform": null, "sha256": "{{packageSha}}" },
        { "name": "checksums.txt", "purpose": "checksums", "platform": null, "sha256": "{{String.replicate 64 "e"}}" }
      ]
    }"""

/// A resolved set always carries native host tools; one the manifest does not
/// declare keeps the fixture realistic without adding workstation effects.
let private hostTool (rid: string) =
    $$"""
    {
      "systemId": "gamma",
      "role": "host-tool",
      "required": false,
      "version": "2.0.0",
      "repository": "example/gamma",
      "tag": "v2.0.0",
      "commit": "{{String.replicate 40 "3"}}",
      "releaseStage": "stable",
      "lifecycleState": "active",
      "distributionClass": "self-contained-native-cli",
      "executable": "gamma",
      "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "c"}}" },
      "distribution": { "mechanism": "github-release", "url": "https://github.com/example/gamma/releases/tag/v2.0.0" },
      "artifacts": [
        { "name": "gamma-{{rid}}.tar.gz", "purpose": "executable", "platform": "{{rid}}", "sha256": "{{String.replicate 64 "d"}}" }
      ]
    }"""

let private resolvedSet (path: string) (components: string list) =
    let rid = Platform.runtimeIdentifier ()

    let json =
        $$"""{
  "schema": "echelon.resolved-release-set/v1",
  "profile": { "id": "web-current", "version": "1.0.0", "sha256": "{{String.replicate 64 "a"}}" },
  "platform": "{{rid}}",
  "resolver": { "name": "test", "version": "1.0.0" },
  "catalogSnapshot": { "sha256": "{{String.replicate 64 "b"}}" },
  "components": [{{String.concat "," (hostTool rid :: components)}}
  ]
}
"""

    File.WriteAllText(path, json)
    sha256File path

let private manifestText (required: bool) =
    let flag = if required then "true" else "false"

    $$"""{
  "schemaVersion": 1,
  "name": "web-binding",
  "components": [
    { "id": "limen", "version": "0.6.1", "required": {{flag}} },
    { "id": "forma", "version": "0.2.0", "required": {{flag}} }
  ],
  "requirements": [],
  "execution": { "enabled": false }
}
"""

let private establish (target: string) (required: bool) =
    let manifestPath = Path.Combine(target, "conditor.json")
    File.WriteAllText(manifestPath, manifestText required)

    let plan =
        { ProjectName = "web-binding"
          Operation = Init
          Components =
            [ { Id = "limen"
                Version = "0.6.1"
                Distribution = NpmPackage
                Package = "@echelon-foundry/typescript-wasm-kernel"
                SourceReference = Some "npm:@echelon-foundry/typescript-wasm-kernel@0.6.1" }
              { Id = "forma"
                Version = "0.2.0"
                Distribution = NpmPackage
                Package = "@echelon-foundry/design-system"
                SourceReference = Some "npm:@echelon-foundry/design-system@0.2.0" } ]
          Actions = [] }

    LockFile.write target manifestPath plan |> ignore
    manifestPath

let private sourcePackageJson limenSpec =
    $$"""{
  "name": "web-binding-app",
  "private": true,
  "dependencies": {
    "@echelon-foundry/typescript-wasm-kernel": "{{limenSpec}}"
  },
  "devDependencies": {
    "@echelon-foundry/design-system": "{{formaUrl "0.2.0"}}"
  }
}
"""

let private sourceLock limenVersion =
    $$"""{
  "name": "web-binding-app",
  "lockfileVersion": 3,
  "requires": true,
  "packages": {
    "": { "name": "web-binding-app" },
    "node_modules/@echelon-foundry/typescript-wasm-kernel": { "version": "{{limenVersion}}" },
    "node_modules/@echelon-foundry/design-system": { "version": "0.2.0", "resolved": "{{formaUrl "0.2.0"}}", "dev": true }
  }
}
"""

let private targetPackageJson =
    $$"""{
  "name": "web-binding-app",
  "private": true,
  "dependencies": {
    "@echelon-foundry/limen": "0.7.1"
  },
  "devDependencies": {
    "@echelon-foundry/design-system": "{{formaUrl "0.4.1"}}"
  }
}
"""

let private targetLock (limenIntegrity: string) =
    $$"""{
  "name": "web-binding-app",
  "lockfileVersion": 3,
  "requires": true,
  "packages": {
    "": { "name": "web-binding-app" },
    "node_modules/@echelon-foundry/limen": { "version": "0.7.1", "integrity": "{{limenIntegrity}}" },
    "node_modules/@echelon-foundry/design-system": { "version": "0.4.1", "resolved": "{{formaUrl "0.4.1"}}", "integrity": "{{integrity formaBytes}}", "dev": true }
  }
}
"""

/// A stand-in `npm` that records each invocation and, on `install`, leaves the
/// project in the package-manager-produced state given by the fixture files.
let private fakeNpm (bin: string) (fixture: string) (log: string) =
    let script =
        String.concat
            "\n"
            [ "#!/bin/sh"
              "set -eu"
              $"echo \"$(pwd)|$*\" >> \"{log}\""
              "case \"$1\" in"
              $"  install) cp \"{fixture}/package.json\" package.json; cp \"{fixture}/package-lock.json\" package-lock.json ;;"
              "  uninstall) ;;"
              "  *) exit 2 ;;"
              "esac"
              "" ]

    let path = Path.Combine(bin, "npm")
    File.WriteAllText(path, script)
    File.SetUnixFileMode(path, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)

let private context home mirror : WorkstationContext =
    { Home = home
      ArtifactMirror = Some mirror
      Offline = true
      Praxis = None
      TargetId = Some "web-binding-test" }

let private withPath (bin: string) action =
    let prior = Environment.GetEnvironmentVariable "PATH"
    Environment.SetEnvironmentVariable("PATH", bin + string Path.PathSeparator + prior)

    try
        action ()
    finally
        Environment.SetEnvironmentVariable("PATH", prior)

type private Fixture =
    { Target: string
      ManifestPath: string
      ResolvedPath: string
      ResolvedSha: string
      Context: WorkstationContext
      Bin: string
      Log: string
      AfterInstall: string }

let private fixture label required (components: string list) =
    let target = temp $"{label}-target"
    let home = temp $"{label}-home"
    let mirror = temp $"{label}-mirror"
    let bin = temp $"{label}-bin"
    let afterInstall = temp $"{label}-after"
    File.WriteAllBytes(Path.Combine(mirror, "echelon-foundry-limen-0.7.1.tgz"), limenBytes)
    File.WriteAllBytes(Path.Combine(mirror, "echelon-foundry-design-system-0.4.1.tgz"), formaBytes)
    let resolvedPath = Path.Combine(mirror, "current.resolved.json")
    let resolvedSha = resolvedSet resolvedPath components
    let log = Path.Combine(bin, "npm.log")
    fakeNpm bin afterInstall log

    { Target = target
      ManifestPath = establish target required
      ResolvedPath = resolvedPath
      ResolvedSha = resolvedSha
      Context = context home mirror
      Bin = bin
      Log = log
      AfterInstall = afterInstall }

let private defaultComponents =
    [ limenComponent (sha256Bytes limenBytes); formaComponent (sha256Bytes formaBytes) ]

let private preview (f: Fixture) =
    match Manifest.load f.ManifestPath with
    | Error errors -> Error errors
    | Ok manifest ->
        let probe executable arguments = ProcessRunner.runProcess f.Target executable arguments
        CurrentUpgrade.preview f.Target f.ManifestPath manifest f.ResolvedPath f.ResolvedSha f.Context probe

let private apply (f: Fixture) digest =
    match Manifest.load f.ManifestPath with
    | Error errors -> Error errors
    | Ok manifest ->
        let probe executable arguments = ProcessRunner.runProcess f.Target executable arguments
        CurrentUpgrade.apply f.Target f.ManifestPath manifest f.ResolvedPath f.ResolvedSha f.Context probe digest

let private refusalsOf (f: Fixture) =
    match preview f with
    | Error errors -> errors
    | Ok plan -> plan.Refusals

let private bindProject (f: Fixture) (packageJson: string) (lockName: string option) (lockText: string) =
    File.WriteAllText(Path.Combine(f.Target, "package.json"), packageJson)
    lockName |> Option.iter (fun name -> File.WriteAllText(Path.Combine(f.Target, name), lockText))

let private declaredVersions (manifestPath: string) =
    match Manifest.load manifestPath with
    | Ok manifest -> manifest.Components |> List.map (fun entry -> entry.Id, entry.Version) |> Map.ofList
    | Error _ -> Map.empty

let private unboundRepository check =
    let f = fixture "unbound" false defaultComponents

    match preview f with
    | Error errors -> check $"unbound web-package current plan is produced: {joined errors}" false
    | Ok plan ->
        check
            $"current upgrade accepts Registry-selected web packages the repository does not consume: {joined plan.Refusals}"
            plan.Refusals.IsEmpty

        check
            "an unconsumed web package is a declaration-only transition"
            (plan.Transitions
             |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode)
             |> List.sort = [ "forma", "0.2.0", "0.4.1", "web-package-declaration"
                              "limen", "0.6.1", "0.7.1", "web-package-declaration" ])

        match apply f plan.Digest with
        | Error errors -> check $"authorized declaration-only web upgrade succeeds: {joined errors}" false
        | Ok result ->
            check "declaration-only web upgrade leaves no version drift" result.NoRemainingVersionChanges
            check "declaration-only web upgrade runs no package manager" (not (File.Exists f.Log))

            check
                "declaration-only web upgrade records the Registry versions"
                (declaredVersions f.ManifestPath = Map.ofList [ "limen", Some "0.7.1"; "forma", Some "0.4.1" ])

let private boundRepository check =
    let f = fixture "bound" false defaultComponents
    bindProject f (sourcePackageJson "0.6.1") (Some "package-lock.json") (sourceLock "0.6.1")
    File.WriteAllText(Path.Combine(f.AfterInstall, "package.json"), targetPackageJson)
    File.WriteAllText(Path.Combine(f.AfterInstall, "package-lock.json"), targetLock (integrity limenBytes))

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"bound web-package current plan is produced: {joined errors}" false
        | Ok plan ->
            check
                $"current upgrade accepts exactly pinned, npm-locked web bindings: {joined plan.Refusals}"
                plan.Refusals.IsEmpty

            check
                "a consumed web package is a package-manager binding transition"
                (plan.Transitions
                 |> List.forall (fun transition -> transition.Mode = "web-package-binding")
                 && plan.Transitions.Length = 2)

            check "web binding planning is read-only" (not (File.Exists f.Log))

            let packageBefore = File.ReadAllText(Path.Combine(f.Target, "package.json"))
            File.WriteAllText(Path.Combine(f.Target, "package.json"), packageBefore.Replace("\"private\": true", "\"private\": false"))

            check
                "a binding edited after review invalidates the authorization"
                (apply f plan.Digest |> Result.isError && not (File.Exists f.Log))

            File.WriteAllText(Path.Combine(f.Target, "package.json"), packageBefore)

            match apply f plan.Digest with
            | Error errors -> check $"authorized web binding upgrade succeeds: {joined errors}" false
            | Ok result ->
                let invocations = File.ReadAllLines f.Log |> Array.toList
                let at (arguments: string) = $"{f.Target}|{arguments}"

                check
                    "a renamed package is removed through npm before the new identity is added"
                    (invocations
                     |> List.contains (at "uninstall --ignore-scripts --no-audit --no-fund @echelon-foundry/typescript-wasm-kernel"))

                check
                    "the npm-registry release is installed as an exact production pin"
                    (invocations
                     |> List.contains (at "install --save-exact --save-prod --ignore-scripts --no-audit --no-fund @echelon-foundry/limen@0.7.1"))

                check
                    "the GitHub-release asset is installed as an exact development pin"
                    (invocations
                     |> List.contains (at $"install --save-exact --save-dev --ignore-scripts --no-audit --no-fund @echelon-foundry/design-system@{formaTargetUrl}"))

                check "web binding upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "web binding upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "limen", Some "0.7.1"; "forma", Some "0.4.1" ]))

let private integrityMismatchRollsBack check =
    let f = fixture "integrity" false defaultComponents
    let packageJson = sourcePackageJson "0.6.1"
    let lockText = sourceLock "0.6.1"
    bindProject f packageJson (Some "package-lock.json") lockText
    File.WriteAllText(Path.Combine(f.AfterInstall, "package.json"), targetPackageJson)
    File.WriteAllText(Path.Combine(f.AfterInstall, "package-lock.json"), targetLock (integrity (Encoding.UTF8.GetBytes "tampered")))

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"integrity fixture plan is produced: {joined errors}" false
        | Ok plan ->
            match apply f plan.Digest with
            | Ok _ -> check "a lockfile that does not record the Registry artifact is refused" false
            | Error errors ->
                check
                    "a lockfile that does not record the Registry artifact is refused"
                    (errors |> List.exists (fun error -> error.Contains "integrity"))

                check
                    "a refused web binding restores package.json and the lockfile"
                    (File.ReadAllText(Path.Combine(f.Target, "package.json")) = packageJson
                     && File.ReadAllText(Path.Combine(f.Target, "package-lock.json")) = lockText)

                check
                    "a refused web binding leaves Conditor governance unchanged"
                    (declaredVersions f.ManifestPath = Map.ofList [ "limen", Some "0.6.1"; "forma", Some "0.2.0" ]))

let private refusal check label (needle: string) (prepare: Fixture -> unit) (required: bool) (components: string list) =
    let f = fixture label required components
    prepare f
    let refusals = refusalsOf f

    check
        $"current upgrade refuses {label}: {joined refusals}"
        (refusals |> List.exists (fun refusal -> refusal.Contains(needle, StringComparison.OrdinalIgnoreCase)))

    check $"refused {label} runs no package manager" (not (File.Exists f.Log))

let private refusals check =
    let bound spec lockVersion lockName =
        fun f -> bindProject f (sourcePackageJson spec) lockName (sourceLock lockVersion)

    refusal check "an unpinned range" "exact pin" (bound "^0.6.1" "0.6.1" (Some "package-lock.json")) false defaultComponents
    refusal check "a pin to an unexpected version" "exact pin" (bound "0.6.2" "0.6.2" (Some "package-lock.json")) false defaultComponents
    refusal check "a lockfile that disagrees with the declared source" "lockfile" (bound "0.6.1" "0.6.2" (Some "package-lock.json")) false defaultComponents
    refusal check "a binding with no lockfile" "no lockfile" (bound "0.6.1" "0.6.1" None) false defaultComponents
    refusal check "an unqualified package manager" "pnpm" (bound "0.6.1" "0.6.1" (Some "pnpm-lock.yaml")) false defaultComponents

    refusal
        check
        "a binding already moved outside Conditor"
        "already"
        (fun f ->
            bindProject f targetPackageJson (Some "package-lock.json") (targetLock (integrity limenBytes)))
        false
        defaultComponents

    refusal check "a required binding without a scaffold target" "scaffold" ignore true defaultComponents

    refusal
        check
        "a target release without a package digest"
        "digest"
        ignore
        false
        [ (limenComponent (sha256Bytes limenBytes)).Replace(sha256Bytes limenBytes, "not-a-digest")
          formaComponent (sha256Bytes formaBytes) ]

    refusal
        check
        "a target release whose package identity disagrees with Conditor"
        "@echelon-foundry/other"
        ignore
        false
        [ (limenComponent (sha256Bytes limenBytes)).Replace("\"package\": \"@echelon-foundry/limen\"", "\"package\": \"@echelon-foundry/other\"")
          formaComponent (sha256Bytes formaBytes) ]

// ---- echelon-current 1.20.0: Forma 0.6.1 and Folio 0.4.0 -------------------
// The Registry selected Forma 0.6.1 and Folio 0.4.0 in echelon-current 1.20.0
// (echelon-registry#65). Applications pinned Forma 0.4.1 and Folio 0.3.0 by
// GitHub release-asset tarball. Before these versions were qualified,
// `upgrade --current` refused both moves as "not qualified by this Conditor
// build". This fixture is that application, declared to Conditor.

let private githubRelease (system: string) (package: string) (artifactStem: string) (version: string) (packageSha: string) =
    $$"""
    {
      "systemId": "{{system}}",
      "role": "project-binding",
      "required": true,
      "version": "{{version}}",
      "repository": "kemiller2002/{{system}}",
      "tag": "v{{version}}",
      "commit": "{{String.replicate 40 "4"}}",
      "releaseStage": "stable",
      "lifecycleState": "active",
      "distributionClass": "web-package",
      "executable": null,
      "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "c"}}" },
      "distribution": {
        "mechanism": "github-release",
        "package": "{{package}}",
        "url": "https://github.com/kemiller2002/{{system}}/releases/tag/v{{version}}"
      },
      "artifacts": [
        { "name": "{{artifactStem}}-{{version}}.tgz", "purpose": "package", "platform": null, "sha256": "{{packageSha}}" }
      ]
    }"""

let private releaseAsset (system: string) (artifactStem: string) (version: string) =
    $"https://github.com/kemiller2002/{system}/releases/download/v{version}/{artifactStem}-{version}.tgz"

let private FormaPackage = "@echelon-foundry/design-system"
let private FolioPackage = "@echelon-foundry/print-components"
let private FormaStem = "echelon-foundry-design-system"
let private FolioStem = "echelon-foundry-print-components"

/// One Registry web-package binding of a stepwise-upgrade fixture: the
/// component, its package and release-asset stem, and the version the
/// repository pins (source) and the target set selects (target).
type private StepBinding =
    { Id: string
      Package: string
      Stem: string
      Source: string
      Target: string }

/// A repository that declares and pins `bindings` at their source versions
/// under a Conditor lock, and a resolved set selecting their targets; the fake
/// npm leaves the target pins behind.
let private registeredBindingRepository check (bindings: StepBinding list) =
    let label =
        bindings |> List.map (fun b -> $"{b.Id}-{b.Source}-{b.Target}") |> String.concat "-"

    let target = temp $"{label}-target"
    let home = temp $"{label}-home"
    let mirror = temp $"{label}-mirror"
    let bin = temp $"{label}-bin"
    let afterInstall = temp $"{label}-after"

    let targetBytes =
        bindings
        |> List.map (fun b -> b.Id, Encoding.UTF8.GetBytes $"fixture {b.Id} {b.Target} package tarball")
        |> Map.ofList

    for b in bindings do
        File.WriteAllBytes(Path.Combine(mirror, $"{b.Stem}-{b.Target}.tgz"), targetBytes[b.Id])

    let resolvedPath = Path.Combine(mirror, "current.resolved.json")

    let resolvedSha =
        resolvedSet
            resolvedPath
            (bindings |> List.map (fun b -> githubRelease b.Id b.Package b.Stem b.Target (sha256Bytes targetBytes[b.Id])))

    let manifestPath = Path.Combine(target, "conditor.json")

    let declared =
        bindings
        |> List.map (fun b -> $"""    {{ "id": "{b.Id}", "version": "{b.Source}", "required": false }}""")
        |> String.concat ",\n"

    File.WriteAllText(
        manifestPath,
        $$"""{
  "schemaVersion": 1,
  "name": "chrona-shaped",
  "components": [
{{declared}}
  ],
  "requirements": [],
  "execution": { "enabled": false }
}
"""
    )

    LockFile.write
        target
        manifestPath
        { ProjectName = "chrona-shaped"
          Operation = Init
          Components =
            bindings
            |> List.map (fun b ->
                ({ Id = b.Id
                   Version = b.Source
                   Distribution = NpmPackage
                   Package = b.Package
                   SourceReference = Some $"npm:{b.Package}@{b.Source}" }
                : ResolvedComponent))
          Actions = [] }
    |> ignore

    let packageJson (version: StepBinding -> string) =
        let dependencies =
            bindings
            |> List.map (fun b -> $"""    "{b.Package}": "{releaseAsset b.Id b.Stem (version b)}" """.TrimEnd())
            |> String.concat ",\n"

        $$"""{
  "name": "chrona-shaped",
  "private": true,
  "dependencies": {
{{dependencies}}
  }
}
"""

    let lockJson (version: StepBinding -> string) (integrityOf: StepBinding -> string) =
        let packages =
            bindings
            |> List.map (fun b ->
                $$"""    "node_modules/{{b.Package}}": { "version": "{{version b}}", "resolved": "{{releaseAsset b.Id b.Stem (version b)}}"{{integrityOf b}} }""")
            |> String.concat ",\n"

        $$"""{
  "name": "chrona-shaped",
  "lockfileVersion": 3,
  "requires": true,
  "packages": {
    "": { "name": "chrona-shaped" },
{{packages}}
  }
}
"""

    File.WriteAllText(Path.Combine(target, "package.json"), packageJson _.Source)
    File.WriteAllText(Path.Combine(target, "package-lock.json"), lockJson _.Source (fun _ -> ""))
    File.WriteAllText(Path.Combine(afterInstall, "package.json"), packageJson _.Target)

    File.WriteAllText(
        Path.Combine(afterInstall, "package-lock.json"),
        lockJson _.Target (fun b -> $", \"integrity\": \"{integrity targetBytes[b.Id]}\"")
    )

    let log = Path.Combine(bin, "npm.log")
    fakeNpm bin afterInstall log

    ({ Target = target
       ManifestPath = manifestPath
       ResolvedPath = resolvedPath
       ResolvedSha = resolvedSha
       Context = context home mirror
       Bin = bin
       Log = log
       AfterInstall = afterInstall }
    : Fixture)

let private registeredStepRepository check (formaSource: string, folioSource: string) (formaTarget: string) (folioTarget: string) =
    registeredBindingRepository
        check
        [ { Id = "forma"; Package = FormaPackage; Stem = FormaStem; Source = formaSource; Target = formaTarget }
          { Id = "folio"; Package = FolioPackage; Stem = FolioStem; Source = folioSource; Target = folioTarget } ]

let private echelonCurrent120 check =
    let f = registeredStepRepository check ("0.4.1", "0.3.0") "0.6.1" "0.4.0"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.20.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                $"current upgrade accepts Forma 0.4.1 -> 0.6.1 and Folio 0.3.0 -> 0.4.0 tarball pins: {joined plan.Refusals}"
                plan.Refusals.IsEmpty

            check
                "Forma and Folio move as package-manager binding transitions"
                (plan.Transitions
                 |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode)
                 |> List.sort = [ "folio", "0.3.0", "0.4.0", "web-package-binding"
                                  "forma", "0.4.1", "0.6.1", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma/Folio upgrade succeeds: {joined errors}" false
            | Ok result ->
                let invocations = File.ReadAllLines f.Log |> Array.toList

                check
                    "Forma 0.6.1 is installed as the exact GitHub release-asset pin"
                    (invocations
                     |> List.contains (
                         let asset = releaseAsset "forma" FormaStem "0.6.1"
                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}"
                     ))

                check
                    "Folio 0.4.0 is installed as the exact GitHub release-asset pin"
                    (invocations
                     |> List.contains (
                         let asset = releaseAsset "folio" FolioStem "0.4.0"
                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FolioPackage}@{asset}"
                     ))

                check "Forma/Folio upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma/Folio upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.6.1"; "folio", Some "0.4.0" ]))

    // Qualification is still exact: a release Conditor has not qualified is
    // refused before anything changes.
    let unqualified = registeredStepRepository check ("0.4.1", "0.3.0") "0.7.0" "0.4.0"

    withPath unqualified.Bin (fun () ->
        let refusals = refusalsOf unqualified

        check
            $"an unqualified Forma release is still refused: {joined refusals}"
            (refusals |> List.exists (fun refusal -> refusal.Contains "target version 0.7.0 is not qualified"))

        check "a refused Forma release runs no package manager" (not (File.Exists unqualified.Log)))

// ---- echelon-current 1.28.0: Folio 0.4.1 ------------------------------------
// echelon-current 1.28.0 (echelon-registry WI-0064, #98) moves Folio
// 0.4.0 -> 0.4.1 and keeps Forma 0.9.0. An application on the 1.27.0
// selections moves only Folio, by its exact GitHub release-asset pin.
let private echelonCurrent128 check =
    let f = registeredStepRepository check ("0.9.0", "0.4.0") "0.9.0" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.28.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Folio 0.4.0 -> 0.4.1, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "folio", "0.4.0", "0.4.1", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Folio 0.4.1 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Folio 0.4.1 is installed as the exact GitHub release-asset pin, and Forma is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "folio" FolioStem "0.4.1"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FolioPackage}@{asset}" ])

                check "Folio 0.4.1 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Folio 0.4.1 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.9.0"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.30.0: Forma 0.10.0 -----------------------------------
// echelon-current 1.30.0 (echelon-registry WI-0067, #101) moves Forma
// 0.9.0 -> 0.10.0 (LCE-001 layout constraint enforcement) and keeps Folio
// 0.4.1. An application on the 1.29.0 selections moves only Forma, by its
// exact GitHub release-asset pin.
let private echelonCurrent130 check =
    let f = registeredStepRepository check ("0.9.0", "0.4.1") "0.10.0" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.30.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.9.0 -> 0.10.0, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.9.0", "0.10.0", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 0.10.0 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 0.10.0 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "0.10.0"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 0.10.0 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 0.10.0 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.10.0"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.32.0: Forma 0.11.0 -----------------------------------
// echelon-current 1.32.0 moves Forma 0.10.0 -> 0.11.0 (opt-in typography roles
// for application, dense and accessible type scales) and keeps Folio 0.4.1. An
// application on the 1.31.0 selections moves only Forma, by its exact GitHub
// release-asset pin.
let private echelonCurrent132 check =
    let f = registeredStepRepository check ("0.10.0", "0.4.1") "0.11.0" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.32.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.10.0 -> 0.11.0, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.10.0", "0.11.0", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 0.11.0 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 0.11.0 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "0.11.0"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 0.11.0 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 0.11.0 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.11.0"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.33.0: Forma 0.12.0 -----------------------------------
// echelon-current 1.33.0 moves Forma 0.11.0 -> 0.12.0 (workflow diagrams are
// validated for non-text contrast, A11Y-NONTEXT-CONTRAST, and gain the
// token:status-* colours) and keeps Folio 0.4.1. An application on the 1.32.0
// selections moves only Forma, by its exact GitHub release-asset pin.
let private echelonCurrent133 check =
    let f = registeredStepRepository check ("0.11.0", "0.4.1") "0.12.0" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.33.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.11.0 -> 0.12.0, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.11.0", "0.12.0", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 0.12.0 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 0.12.0 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "0.12.0"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 0.12.0 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 0.12.0 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.12.0"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.34.0: Forma 0.13.0 -----------------------------------
// echelon-current 1.34.0 moves Forma 0.12.0 -> 0.13.0 (layout reliability,
// LRP-001: an unbreakable token wraps inside Forma containers; the package
// ships the F# design-token validator source) and keeps Folio 0.4.1. An
// application on the 1.33.0 selections moves only Forma, by its exact GitHub
// release-asset pin.
let private echelonCurrent134 check =
    let f = registeredStepRepository check ("0.12.0", "0.4.1") "0.13.0" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.34.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.12.0 -> 0.13.0, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.12.0", "0.13.0", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 0.13.0 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 0.13.0 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "0.13.0"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 0.13.0 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 0.13.0 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.13.0"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.37.1: Forma 0.13.1 -----------------------------------
// echelon-current 1.37.1 moves Forma 0.13.0 -> 0.13.1 (a patch release: below
// 24em the record header's type label no longer collapses onto the title,
// forma#179; marketing components contain long tokens) and keeps Folio 0.4.1.
// An application on the 1.37.0 selections moves only Forma, by its exact
// GitHub release-asset pin.
let private echelonCurrent1371 check =
    let f = registeredStepRepository check ("0.13.0", "0.4.1") "0.13.1" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.37.1 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.13.0 -> 0.13.1, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.13.0", "0.13.1", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 0.13.1 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 0.13.1 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "0.13.1"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 0.13.1 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 0.13.1 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.13.1"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.37.2: Forma 0.14.0 -----------------------------------
// echelon-current 1.37.2 moves Forma 0.13.1 -> 0.14.0 (a minor release,
// AIS-001, forma#181: application identity, a pre-runtime start-up screen and
// pending actions, all additive) and keeps Folio 0.4.1. An application on the
// 1.37.1 selections moves only Forma, by its exact GitHub release-asset pin.
let private echelonCurrent1372 check =
    let f = registeredStepRepository check ("0.13.1", "0.4.1") "0.14.0" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.37.2 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.13.1 -> 0.14.0, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.13.1", "0.14.0", "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 0.14.0 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 0.14.0 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "0.14.0"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 0.14.0 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 0.14.0 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "0.14.0"; "folio", Some "0.4.1" ]))

// ---- echelon-current 1.38.0: Forma 1.0.1 -----------------------------------
// echelon-current 1.38.0 moves Forma 0.14.0 -> 1.0.1, the major release that
// makes Forma brand-neutral (BNR-001, EDS-ADR-002) and renames its ef-
// namespace to forma- (FORMA-NS-001), with 1.0.1's codemod fixes, and keeps
// Folio 0.4.1. npm moves the pin, but only the application can migrate its
// own markup, so the transition names the boundary and its codemod in the
// plan and binds it into the authorization digest.
let private echelonCurrent1380 check =
    let f = registeredStepRepository check ("0.14.0", "0.4.1") "1.0.1" "0.4.1"

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.38.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only Forma 0.14.0 -> 1.0.1, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "0.14.0", "1.0.1", "web-package-binding" ])

            let forma = plan.WebPackageTransitions |> List.tryFind (fun transition -> transition.Id = "forma")

            check
                "Forma 0.14.0 -> 1.0.1 crosses exactly the Forma 1.0.0 namespace and brand boundary, naming its codemod"
                (forma
                 |> Option.exists (fun transition ->
                     match transition.Boundaries with
                     | [ boundary ] ->
                         boundary.Id = "forma"
                         && boundary.Release = "1.0.0"
                         && boundary.Migration.Contains "FORMA-NS-001"
                         && boundary.Migration.Contains "EDS-ADR-002"
                         && boundary.Migration.Contains "tools/NamespaceMigrator/NamespaceMigrator.fsproj"
                         && boundary.Migration.Contains "echelon-theme"
                     | _ -> false))

            check
                "the Forma 1.0.0 boundary is bound into the authorization digest material"
                (forma
                 |> Option.exists (fun transition ->
                     (WebPackageTransition.digestMaterial transition).Contains "\n  crosses|forma|1.0.0|Forma 1.0.0 renames its ef- namespace"))

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 1.0.1 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Forma 1.0.1 is installed as the exact GitHub release-asset pin, and Folio is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "forma" FormaStem "1.0.1"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check "Forma 1.0.1 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Forma 1.0.1 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "1.0.1"; "folio", Some "0.4.1" ]))

/// Indy/Causa projects migrate to Forma 1.x gradually (owner, 2026-11-09).
/// What this proves is narrow: a project that declares forma-workflow (as the
/// indy-init preset's Indy projects do, ODR-COMP-P14) is refused by --current
/// before any change when offered the 1.38.0 set, because no Registry set
/// selects forma-workflow; that refusal holds under every set, not only
/// 1.38.0. A project without forma-workflow can move to Forma 1.x, but only
/// to a set passed explicitly with its digest, and the plan then discloses
/// the Forma 1.0.0 boundary (echelonCurrent1380). The pair such a project
/// keeps, Forma 0.14.0 with forma-workflow 1.2.0, stays valid.
let private formaWorkflowProjectIsRefusedByCurrent check =
    let f = registeredStepRepository check ("0.14.0", "0.4.1") "1.0.1" "0.4.1"

    let declared =
        """{
  "schemaVersion": 1,
  "name": "chrona-shaped",
  "components": [
    { "id": "forma", "version": "0.14.0", "required": false },
    { "id": "folio", "version": "0.4.1", "required": false },
    { "id": "forma-workflow", "version": "1.2.0", "required": false }
  ],
  "requirements": [],
  "execution": { "enabled": false }
}
"""

    File.WriteAllText(f.ManifestPath, declared)

    LockFile.write
        f.Target
        f.ManifestPath
        { ProjectName = "chrona-shaped"
          Operation = Init
          Components =
            [ for id, version, package in
                  [ "forma", "0.14.0", FormaPackage
                    "folio", "0.4.1", FolioPackage
                    "forma-workflow", "1.2.0", "@echelon-foundry/forma-workflow" ] ->
                  { Id = id
                    Version = version
                    Distribution = NpmPackage
                    Package = package
                    SourceReference = Some $"npm:{package}@{version}" } ]
          Actions = [] }
    |> ignore

    let before = [ f.ManifestPath; Path.Combine(f.Target, "package.json"); Path.Combine(f.Target, "package-lock.json") ] |> List.map File.ReadAllBytes

    withPath f.Bin (fun () ->
        let refusals = refusalsOf f

        check
            "an Indy-shaped project (Forma 0.14.0, forma-workflow 1.2.0) offered echelon-current 1.38.0 is refused, never moved to Forma 1.x"
            (refusals |> List.exists (fun refusal -> refusal.Contains "'forma-workflow'"))

        check "refusing the Indy-shaped project runs no package manager" (not (File.Exists f.Log) || File.ReadAllLines f.Log |> Array.isEmpty))

    check
        "the refused Indy-shaped project's conditor.json, package.json and lockfile are unchanged"
        ([ f.ManifestPath; Path.Combine(f.Target, "package.json"); Path.Combine(f.Target, "package-lock.json") ]
         |> List.map File.ReadAllBytes = before)

    match Manifest.load f.ManifestPath with
    | Error errors -> check $"the Indy-shaped manifest parses: {joined errors}" false
    | Ok manifest ->
        check "Forma 0.14.0 with forma-workflow 1.2.0 stays a valid pair for projects that remain on 1.37.2"
            (Compatibility.validate manifest |> List.isEmpty)

// ---- echelon-current 1.39.0: Echelon theme 1.1.0 ---------------------------
// echelon-current 1.39.0 moves only the optional Echelon theme 1.0.0 -> 1.1.0
// (additive: the application layer and self-hosted fonts) and keeps Forma
// 1.0.1. An application on the 1.38.0 selections that declares the theme
// moves only the theme, by its exact GitHub release-asset pin, and crosses no
// breaking boundary.
let private echelonCurrent1390 check =
    let themePackage = "@echelon-foundry/echelon-theme"
    let themeStem = "echelon-foundry-echelon-theme"

    let f =
        registeredBindingRepository
            check
            [ { Id = "forma"; Package = FormaPackage; Stem = FormaStem; Source = "1.0.1"; Target = "1.0.1" }
              { Id = "echelon-theme"; Package = themePackage; Stem = themeStem; Source = "1.0.0"; Target = "1.1.0" } ]

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.39.0 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves only the Echelon theme 1.0.0 -> 1.1.0, as a package-manager binding transition"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "echelon-theme", "1.0.0", "1.1.0", "web-package-binding" ])

            check
                "the Echelon theme 1.0.0 -> 1.1.0 crosses no breaking boundary, so its digest material carries no crosses line"
                (plan.WebPackageTransitions
                 |> List.exists (fun transition ->
                     transition.Id = "echelon-theme"
                     && transition.Boundaries.IsEmpty
                     && not ((WebPackageTransition.digestMaterial transition).Contains "crosses|")))

            match apply f plan.Digest with
            | Error errors -> check $"authorized Echelon theme 1.1.0 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "the Echelon theme 1.1.0 is installed as the exact GitHub release-asset pin, and Forma is not reinstalled"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ let asset = releaseAsset "echelon-theme" themeStem "1.1.0"
                                         $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {themePackage}@{asset}" ])

                check "the Echelon theme 1.1.0 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "the Echelon theme 1.1.0 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "1.0.1"; "echelon-theme", Some "1.1.0" ]))

// ---- echelon-registry#130: Forma 1.3.1, Folio 0.4.3, Echelon theme 1.1.3 ----
// The Registry registers Forma 1.3.1 (QD-004 additive minors and patches since
// 1.0.1), Folio 0.4.3 (the Forma 1.x icon adapter and runtime version
// metadata) and the Echelon theme 1.1.3 (WCAG AA colour corrections), all
// GitHub release assets. Before Conditor qualified them, REG-RU-007 forbade
// echelon-current from selecting them. An application on the echelon-current
// 1.43.0 web bindings moves all three in one plan, as exact release-asset pins,
// crossing no breaking boundary.
let private registryRelease130 check =
    let themePackage = "@echelon-foundry/echelon-theme"
    let themeStem = "echelon-foundry-echelon-theme"

    let f =
        registeredBindingRepository
            check
            [ { Id = "forma"; Package = FormaPackage; Stem = FormaStem; Source = "1.0.1"; Target = "1.3.1" }
              { Id = "folio"; Package = FolioPackage; Stem = FolioStem; Source = "0.4.1"; Target = "0.4.3" }
              { Id = "echelon-theme"; Package = themePackage; Stem = themeStem; Source = "1.1.0"; Target = "1.1.3" } ]

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-registry#130 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                "current upgrade moves Forma 1.0.1 -> 1.3.1, Folio 0.4.1 -> 0.4.3 and the Echelon theme 1.1.0 -> 1.1.3 as package-manager binding transitions"
                (plan.Refusals.IsEmpty
                 && (plan.Transitions
                     |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode)
                     |> List.sort) = [ "echelon-theme", "1.1.0", "1.1.3", "web-package-binding"
                                       "folio", "0.4.1", "0.4.3", "web-package-binding"
                                       "forma", "1.0.1", "1.3.1", "web-package-binding" ])

            check
                "Forma 1.0.1 -> 1.3.1, Folio 0.4.1 -> 0.4.3 and the theme 1.1.0 -> 1.1.3 are exactly qualified and cross no breaking boundary"
                (plan.WebPackageTransitions.Length = 3
                 && plan.WebPackageTransitions
                    |> List.forall (fun transition ->
                        transition.Boundaries.IsEmpty
                        && not ((WebPackageTransition.digestMaterial transition).Contains "crosses|")))

            match apply f plan.Digest with
            | Error errors -> check $"authorized echelon-registry#130 web upgrade succeeds: {joined errors}" false
            | Ok result ->
                let installs =
                    File.ReadAllLines f.Log |> Array.toList |> List.sort

                let expected =
                    [ FormaPackage, releaseAsset "forma" FormaStem "1.3.1"
                      FolioPackage, releaseAsset "folio" FolioStem "0.4.3"
                      themePackage, releaseAsset "echelon-theme" themeStem "1.1.3" ]
                    |> List.map (fun (package, asset) ->
                        $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {package}@{asset}")
                    |> List.sort

                check "each package is installed once, as its exact GitHub release-asset pin" (installs = expected)

                check "the echelon-registry#130 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "the echelon-registry#130 upgrade records the Registry versions"
                    (declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "1.3.1"; "folio", Some "0.4.3"; "echelon-theme", Some "1.1.3" ]))

// ---- echelon-registry#142: Forma 2.2.1 ---------------------------------------
// echelon-current 1.47.0 (proposed) moves only Forma 1.3.1 -> 2.2.1. Forma
// 2.0.0 renames nothing but changes the layout of existing markup, so the plan
// names that boundary, and authorizing the digest authorizes it.
let private registryRelease142 check =
    let f =
        registeredBindingRepository
            check
            [ { Id = "forma"; Package = FormaPackage; Stem = FormaStem; Source = "1.3.1"; Target = "2.2.1" } ]

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-registry#142 web plan is produced: {joined errors}" false
        | Ok plan ->
            check
                $"current upgrade moves Forma 1.3.1 -> 2.2.1 as a package-manager binding transition: {joined plan.Refusals}"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "forma", "1.3.1", "2.2.1", "web-package-binding" ])

            check
                "Forma 1.3.1 -> 2.2.1 names the 2.0.0 boundary alone and binds it into the digest"
                (match plan.WebPackageTransitions with
                 | [ transition ] ->
                     let material = WebPackageTransition.digestMaterial transition

                     transition.Qualification = "exact"
                     && transition.Boundaries |> List.map _.Release = [ "2.0.0" ]
                     && material.Contains "\n  crosses|forma|2.0.0|Forma 2.0.0 removes and renames no class"
                     && not (material.Contains "crosses|forma|1.0.0")
                 | _ -> false)

            match apply f plan.Digest with
            | Error errors -> check $"authorized Forma 2.2.1 upgrade succeeds: {joined errors}" false
            | Ok result ->
                let asset = releaseAsset "forma" FormaStem "2.2.1"

                check
                    "Forma 2.2.1 is installed once, as its exact GitHub release-asset pin"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {FormaPackage}@{asset}" ])

                check
                    "the Forma 2.2.1 upgrade leaves no version drift and records the Registry version"
                    (result.NoRemainingVersionChanges && declaredVersions f.ManifestPath = Map.ofList [ "forma", Some "2.2.1" ]))

/// The breaking release boundaries, as a pure function of the move.
let private breakingBoundaries check =
    let crosses id fromVersion toVersion =
        WebPackageBoundary.crossed id fromVersion toVersion |> List.map (fun boundary -> boundary.Id, boundary.Release)

    check "Forma 0.14.0 -> 1.0.1 and 0.5.0 -> 1.0.0 cross the Forma 1.0.0 boundary"
        (crosses "forma" "0.14.0" "1.0.1" = [ "forma", "1.0.0" ] && crosses "forma" "0.5.0" "1.0.0" = [ "forma", "1.0.0" ])

    check "moves inside one Forma namespace cross nothing"
        (crosses "forma" "0.13.1" "0.14.0" = [] && crosses "forma" "1.0.0" "1.0.1" = [] && crosses "forma" "1.0.1" "1.0.1" = []
         && crosses "forma" "1.0.1" "1.3.1" = []
         && crosses "forma" "2.0.0" "2.2.1" = [])

    check "Forma 1.3.1 -> 2.2.1 crosses the Forma 2.0.0 boundary, and 0.14.0 -> 2.2.1 crosses both"
        (crosses "forma" "1.3.1" "2.2.1" = [ "forma", "2.0.0" ]
         && crosses "forma" "0.14.0" "2.2.1" = [ "forma", "1.0.0"; "forma", "2.0.0" ])

    check "the Forma boundary belongs to Forma alone"
        (crosses "folio" "0.4.1" "1.0.1" = [] && crosses "limen" "0.9.1" "1.0.0" = [])

    check "unparseable versions cross nothing (their qualification refuses them)"
        (crosses "forma" "next" "1.0.1" = [] && crosses "forma" "0.14.0" "latest" = [])

// ---- echelon-current 1.31.0: Limen 0.9.1 ------------------------------------
// echelon-current 1.31.0 moves Limen 0.9.0 -> 0.9.1 (limen wasm-check; the
// browser-kernel build carries its package version), which the Registry
// distributes through npm. An application that declares Limen 0.9.0 moves it
// as an exact npm production pin, and nothing else.
let private LimenPackage = "@echelon-foundry/limen"

let private npmLimen (version: string) (packageSha: string) =
    $$"""
    {
      "systemId": "limen",
      "role": "project-binding",
      "required": true,
      "version": "{{version}}",
      "repository": "kemiller2002/limen",
      "tag": "v{{version}}",
      "commit": "{{String.replicate 40 "5"}}",
      "releaseStage": "stable",
      "lifecycleState": "active",
      "distributionClass": "web-package",
      "executable": null,
      "releaseManifest": { "schema": "echelon.release/v2", "sha256": "{{String.replicate 64 "c"}}" },
      "distribution": {
        "mechanism": "npm",
        "package": "{{LimenPackage}}",
        "url": "https://registry.npmjs.org/@echelon-foundry/limen/-/limen-{{version}}.tgz"
      },
      "artifacts": [
        { "name": "echelon-foundry-limen-{{version}}.tgz", "purpose": "package", "platform": null, "sha256": "{{packageSha}}" }
      ]
    }"""

let private echelonCurrent131 check =
    let source, targetVersion = "0.9.0", "0.9.1"
    let target = temp "limen-0.9.1-target"
    let home = temp "limen-0.9.1-home"
    let mirror = temp "limen-0.9.1-mirror"
    let bin = temp "limen-0.9.1-bin"
    let afterInstall = temp "limen-0.9.1-after"
    let targetBytes = Encoding.UTF8.GetBytes $"fixture limen {targetVersion} package tarball"
    File.WriteAllBytes(Path.Combine(mirror, $"echelon-foundry-limen-{targetVersion}.tgz"), targetBytes)
    let resolvedPath = Path.Combine(mirror, "current.resolved.json")
    let resolvedSha = resolvedSet resolvedPath [ npmLimen targetVersion (sha256Bytes targetBytes) ]
    let manifestPath = Path.Combine(target, "conditor.json")

    File.WriteAllText(
        manifestPath,
        $$"""{
  "schemaVersion": 1,
  "name": "limen-app",
  "components": [
    { "id": "limen", "version": "{{source}}", "required": true }
  ],
  "requirements": [],
  "execution": { "enabled": false }
}
"""
    )

    LockFile.write
        target
        manifestPath
        { ProjectName = "limen-app"
          Operation = Init
          Components =
            [ { Id = "limen"
                Version = source
                Distribution = NpmPackage
                Package = LimenPackage
                SourceReference = Some $"npm:{LimenPackage}@{source}" } ]
          Actions = [] }
    |> ignore

    let packageJson (version: string) =
        $$"""{
  "name": "limen-app",
  "private": true,
  "dependencies": {
    "{{LimenPackage}}": "{{version}}"
  }
}
"""

    let lockJson (version: string) (integrityField: string) =
        $$"""{
  "name": "limen-app",
  "lockfileVersion": 3,
  "requires": true,
  "packages": {
    "": { "name": "limen-app" },
    "node_modules/{{LimenPackage}}": { "version": "{{version}}", "resolved": "https://registry.npmjs.org/@echelon-foundry/limen/-/limen-{{version}}.tgz"{{integrityField}} }
  }
}
"""

    File.WriteAllText(Path.Combine(target, "package.json"), packageJson source)
    File.WriteAllText(Path.Combine(target, "package-lock.json"), lockJson source "")
    File.WriteAllText(Path.Combine(afterInstall, "package.json"), packageJson targetVersion)
    File.WriteAllText(Path.Combine(afterInstall, "package-lock.json"), lockJson targetVersion $", \"integrity\": \"{integrity targetBytes}\"")
    let log = Path.Combine(bin, "npm.log")
    fakeNpm bin afterInstall log

    let f =
        { Target = target
          ManifestPath = manifestPath
          ResolvedPath = resolvedPath
          ResolvedSha = resolvedSha
          Context = context home mirror
          Bin = bin
          Log = log
          AfterInstall = afterInstall }

    withPath f.Bin (fun () ->
        match preview f with
        | Error errors -> check $"echelon-current 1.31.0 Limen plan is produced: {joined errors}" false
        | Ok plan ->
            check
                $"current upgrade moves only Limen 0.9.0 -> 0.9.1, as a package-manager binding transition: {joined plan.Refusals}"
                (plan.Refusals.IsEmpty
                 && plan.Transitions
                    |> List.map (fun transition -> transition.Id, transition.FromVersion, transition.ToVersion, transition.Mode) = [ "limen", source, targetVersion, "web-package-binding" ])

            match apply f plan.Digest with
            | Error errors -> check $"authorized Limen 0.9.1 upgrade succeeds: {joined errors}" false
            | Ok result ->
                check
                    "Limen 0.9.1 is installed through npm as an exact production pin, and nothing else runs"
                    (File.ReadAllLines f.Log
                     |> Array.toList = [ $"{f.Target}|install --save-exact --save-prod --ignore-scripts --no-audit --no-fund {LimenPackage}@{targetVersion}" ])

                check "Limen 0.9.1 upgrade leaves no version drift" result.NoRemainingVersionChanges

                check
                    "Limen 0.9.1 upgrade records the Registry version"
                    (declaredVersions f.ManifestPath = Map.ofList [ "limen", Some targetVersion ]))

let run (check: string -> bool -> unit) =
    check
        "Conditor qualifies released Forma web-package upgrade boundaries"
        (Registry.qualifiedVersions "forma"
         |> Option.exists (fun versions -> [ "0.6.1"; "0.9.0"; "0.10.0"; "0.11.0"; "0.12.0"; "0.13.0"; "0.13.1"; "0.14.0"; "1.0.1"; "1.3.1"; "2.2.1" ] |> List.forall (fun version -> Set.contains version versions))
         && Registry.qualifiedVersions "folio" |> Option.exists (fun versions -> [ "0.4.0"; "0.4.1"; "0.4.3" ] |> List.forall (fun version -> Set.contains version versions)))

    check
        "Conditor does not qualify the unreviewed Forma 1.0.2 to 1.3.0 and 1.4.0 to 2.2.0 or Folio 0.4.2 (only the versions it verified)"
        (Registry.qualifiedVersions "forma" |> Option.exists (fun versions -> [ "1.0.2"; "1.1.0"; "1.2.0"; "1.3.0"; "1.6.0"; "2.0.0"; "2.1.0"; "2.1.1"; "2.2.0"; "2.2.2" ] |> List.forall (fun version -> not (Set.contains version versions)))
         && Registry.qualifiedVersions "folio" |> Option.exists (Set.contains "0.4.2" >> not))

    breakingBoundaries check

    if OperatingSystem.IsWindows() then
        check "web-package current upgrade fixture is skipped on Windows" true
    else
        unboundRepository check
        boundRepository check
        integrityMismatchRollsBack check
        refusals check
        echelonCurrent120 check
        echelonCurrent128 check
        echelonCurrent130 check
        echelonCurrent131 check
        echelonCurrent132 check
        echelonCurrent133 check
        echelonCurrent134 check
        echelonCurrent1371 check
        echelonCurrent1372 check
        echelonCurrent1380 check
        formaWorkflowProjectIsRefusedByCurrent check
        echelonCurrent1390 check
        registryRelease130 check
        registryRelease142 check

    check
        "Conditor qualifies the Registry-current Praxis 3.7.1 and Ordo 1.4.1 lifecycle releases"
        (Registry.qualifiedVersions "praxis" |> Option.exists (Set.contains "3.7.1")
         && Registry.qualifiedVersions "ordo" |> Option.exists (Set.contains "1.4.1"))
