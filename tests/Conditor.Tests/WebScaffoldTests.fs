module WebScaffoldTests

open System
open System.IO
open System.Text.Json
open Conditor.Core

// The fsharp-limen-web scaffold establishes what a new browser application
// repository needs before an agent can work against CI: a buildable engine
// and its tests, a real-browser smoke suite, the build-and-test and
// foundations workflows, an inert Pages deployment, and the branch protection
// those checks back.

let private withTarget action =
    let target = Path.Combine(Path.GetTempPath(), $"conditor-web-{Guid.NewGuid():N}")
    Directory.CreateDirectory target |> ignore

    try
        action target
    finally
        if Directory.Exists target then
            Directory.Delete(target, true)

let private planFor target (json: string) =
    let path = Path.Combine(Path.GetTempPath(), $"conditor-web-{Guid.NewGuid():N}.json")

    try
        File.WriteAllText(path, json)

        Manifest.load path
        |> Result.bind (Planner.create target Init)
    finally
        if File.Exists path then
            File.Delete path

let private scaffoldFiles (plan: InstallationPlan) =
    plan.Actions
    |> List.choose (fun action ->
        match action.Kind, action.Execution with
        | ScaffoldFile, EnsureFile(path, content) -> Some(path, content)
        | ScaffoldFile, EnsureManagedRegion(path, _, content) -> Some(path, content)
        | _ -> None)
    |> Map.ofList

let private webManifest =
    """{"schemaVersion":1,"name":"Indy Web","components":[{"id":"praxis","version":"3.7.2"},{"id":"ordo","version":"1.5.0"},{"id":"percepta","version":"0.1.0"},{"id":"aegis","version":"1.0.0"},{"id":"limen","version":"0.7.1"},{"id":"forma","version":"0.5.0"},{"id":"folio","version":"0.3.0"}],"requirements":[],"execution":{"enabled":false},"scaffold":{"kind":"fsharp-limen-web","name":"Indy Web"}}"""

let private joined (errors: string list) = String.concat "; " errors

let private expectedPaths =
    [ "Directory.Build.props"
      "App.slnx"
      "src/engine/App.Engine.fsproj"
      "src/engine/Operational.fs"
      "src/engine/Routes.fs"
      "src/engine/Domain.fs"
      "tests/App.Engine.Tests/App.Engine.Tests.fsproj"
      "tests/App.Engine.Tests/EngineTests.fs"
      "tests/App.Engine.Tests/RouteTests.fs"
      ".echelon/foundations.json"
      "aegis-boundaries.json"
      ".echelon/routes.json"
      "requirements/URL-ADDRESSABLE-STATE.md"
      "package.json"
      "tsconfig.json"
      "limen.config.json"
      "src/kernel/bootstrap.ts"
      "src/kernel/index.html"
      "src/kernel/print.html"
      "playwright.config.js"
      "tests/browser/smoke.spec.js"
      ".github/workflows/build-and-test.yml"
      ".github/workflows/candidate-acceptance.yml"
      ".github/workflows/echelon-foundations.yml"
      ".github/workflows/deploy-pages.yml"
      ".github/branch-protection.json"
      "DEPLOYMENT.md"
      ".claude/settings.json"
      "CLAUDE.md"
      "SDE-MAP.md"
      "context/CURRENT-STATE.md"
      ".gitignore" ]

let private contains (needle: string) (files: Map<string, string>) path =
    files |> Map.tryFind path |> Option.exists (fun text -> text.Contains(needle, StringComparison.Ordinal))

let run (check: string -> bool -> unit) =
    withTarget (fun target ->
        match planFor target webManifest with
        | Error errors -> check $"web scaffold plans: {joined errors}" false
        | Ok plan ->
            let files = scaffoldFiles plan

            // Indy-init R7-REM-004: no scaffolded workflow can starve CI.
            let ciPolicy =
                files
                |> Map.toList
                |> List.filter (fun (path, _) -> path.StartsWith(".github/workflows/", StringComparison.Ordinal))
                |> CiPolicy.evaluate

            let ciFindings = ciPolicy.Findings |> List.map (fun f -> $"{f.Rule} {f.Path}:{f.Line}") |> String.concat "; "
            check $"every scaffolded web workflow passes the CI policy [{ciFindings}]" ciPolicy.Passed
            let has needle path = contains needle files path
            let build = ".github/workflows/build-and-test.yml"
            let deploy = ".github/workflows/deploy-pages.yml"

            check "every action a scaffolded workflow uses is pinned to a full commit"
                (files
                 |> Map.filter (fun path _ -> path.StartsWith(".github/workflows/", StringComparison.Ordinal))
                 |> Map.forall (fun _ text ->
                     System.Text.RegularExpressions.Regex.Matches(text, @"uses:\s*([^\s#]+)")
                     |> Seq.forall (fun m ->
                         let reference = m.Groups[1].Value
                         reference.StartsWith("./", StringComparison.Ordinal)
                         || System.Text.RegularExpressions.Regex.IsMatch(reference, "@[0-9a-f]{40}$"))))

            check "web scaffold emits exactly the application repository surface"
                (Set.ofList expectedPaths = (files |> Map.keys |> Set.ofSeq))

            check "no unrendered template tokens remain"
                (files |> Map.forall (fun _ text -> not (text.Contains("@@", StringComparison.Ordinal))))

            // Engine and its tests.
            check "the solution builds the engine and its tests"
                (has "src/engine/App.Engine.fsproj" "App.slnx"
                 && has "tests/App.Engine.Tests/App.Engine.Tests.fsproj" "App.slnx")

            check "the engine test project is a dotnet test (xUnit) project"
                (has "<IsTestProject>true</IsTestProject>" "tests/App.Engine.Tests/App.Engine.Tests.fsproj"
                 && has "Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.11.1\"" "tests/App.Engine.Tests/App.Engine.Tests.fsproj"
                 && has "Include=\"xunit\" Version=\"2.9.2\"" "tests/App.Engine.Tests/App.Engine.Tests.fsproj"
                 && has "../../src/engine/App.Engine.fsproj" "tests/App.Engine.Tests/App.Engine.Tests.fsproj")

            check "the engine tests exercise the scaffold engine and its Aegis configuration"
                (has "open IndyWeb.Engine" "tests/App.Engine.Tests/EngineTests.fs"
                 && has "State.initial" "tests/App.Engine.Tests/EngineTests.fs"
                 && has "Operational.validateConfiguration ()" "tests/App.Engine.Tests/EngineTests.fs")

            // The npm project sits at the root, where the foundations verifier reads it.
            match files |> Map.tryFind "package.json" with
            | None -> check "package.json is generated at the repository root" false
            | Some text ->
                use document = JsonDocument.Parse text
                let root = document.RootElement
                let dependencies = root.GetProperty "dependencies"
                let devDependencies = root.GetProperty "devDependencies"

                check "the root package binds Limen, Forma and Folio"
                    (dependencies.GetProperty("@echelon-foundry/limen").GetString() = "0.7.1"
                     && dependencies.GetProperty("@echelon-foundry/design-system").GetString() = "0.5.0"
                     && (dependencies.GetProperty("@echelon-foundry/print-components").GetString()
                         |> Option.ofObj
                         |> Option.exists (fun spec -> spec.Contains("/v0.3.0/", StringComparison.Ordinal))))

                check "the browser runner is pinned exactly"
                    (devDependencies.GetProperty("@playwright/test").GetString() = Scaffolding.PlaywrightVersion
                     && devDependencies.GetProperty("typescript").GetString() = "5.9.3")

                check "the package scripts type-check and run the browser suite"
                    (root.GetProperty("scripts").GetProperty("check").GetString() = "tsc --noEmit"
                     && root.GetProperty("scripts").GetProperty("test:browser").GetString() = "playwright test")

            check "the pages reach node_modules at the repository root"
                (has "../../node_modules/@echelon-foundry/design-system/dist/all.css" "src/kernel/index.html"
                 && has "../../node_modules/@echelon-foundry/print-components/src/styles/print.css" "src/kernel/print.html"
                 && has "../../node_modules/@echelon-foundry/print-components/src/components/register.js" "src/kernel/print.html")

            check "the kernel imports the Limen protocol under its 0.7 package identity"
                (has "\"@echelon-foundry/limen/protocol\"" "src/kernel/bootstrap.ts")

            check "tsconfig type-checks the kernel sources" (has "\"include\": [\"src/kernel/**/*.ts\"]" "tsconfig.json")

            match files |> Map.tryFind "limen.config.json" with
            | None -> check "the Limen boundary is configured" false
            | Some text ->
                use document = JsonDocument.Parse text
                let boundary = document.RootElement.GetProperty "boundary"
                let paths name = boundary.GetProperty(name: string).EnumerateArray() |> Seq.map _.GetString() |> List.ofSeq

                check "the Limen boundary separates the engine from the kernel"
                    (document.RootElement.GetProperty("configurationVersion").GetInt32() = 1
                     && paths "engine" = [ "src/engine" ]
                     && paths "kernel" = [ "src/kernel" ])

            // Browser suite.
            check "the browser suite serves the repository root and loads both pages"
                (has "python3 -m http.server" "playwright.config.js"
                 && has "testDir: \"./tests/browser\"" "playwright.config.js"
                 && has "src/kernel/index.html" "tests/browser/smoke.spec.js"
                 && has "src/kernel/print.html" "tests/browser/smoke.spec.js"
                 && has "response.status() >= 400" "tests/browser/smoke.spec.js"
                 && has "pageerror" "tests/browser/smoke.spec.js")

            // Build-and-test workflow.
            check "build-and-test builds the engine and runs its tests"
                (has "dotnet build App.slnx -c Release" build && has "dotnet test App.slnx -c Release --no-build" build)

            check "the test step fails an empty or skipped run"
                (has "Passed:[[:space:]]*[1-9]" build && has "Skipped:[[:space:]]*[1-9]" build)

            check "build-and-test type-checks the kernel and drives the pages in a browser"
                (has "run: npm run check" build && has "run: npx playwright test" build)

            check "npm installs from the committed lockfile when there is one"
                (has "if [ -f package-lock.json ]; then\n            npm ci" build)

            check "Chromium is never installed with --with-deps (the apt hang)"
                (not (has "install --with-deps" build))

            check "Chromium is cached under the installed Playwright version"
                (has "node_modules/playwright-core/package.json" build
                 && has "uses: actions/cache@" build
                 && has "path: ~/.cache/ms-playwright" build
                 && has "key: playwright-chromium-${{ runner.os }}-${{ runner.arch }}-${{ steps.playwright.outputs.version }}" build
                 && has "SEGMENT_DOWNLOAD_TIMEOUT_MINS: \"2\"" build)

            check "Chromium downloads only on a cache miss, within a deadline"
                (has "if: steps.chromium-cache.outputs.cache-hit != 'true'" build
                 && has "timeout-minutes: 5\n        run: npx playwright install chromium" build)

            check "OS libraries are proved offline and apt runs only with a deadline"
                (has "xargs -0 --no-run-if-empty ldd" build
                 && has "timeout 300 npx playwright install-deps chromium" build
                 && has "Acquire::http::Timeout" build)

            check "the build job has a ceiling far below the six-hour default" (has "timeout-minutes: 20" build)

            check "foundations CI pins the Praxis verifier commit"
                (has $"foundations-verify.yml@{Scaffolding.PraxisFoundationsRef}" ".github/workflows/echelon-foundations.yml"
                 && has $"praxis_ref: {Scaffolding.PraxisFoundationsRef}" ".github/workflows/echelon-foundations.yml")

            // Deployment placeholder.
            check "the Pages deployment is inert until a target is chosen"
                (has "if: vars.DEPLOY_TARGET == 'github-pages'" deploy
                 && has "npm run build" deploy
                 && has "dist/index.html" deploy
                 && has "uses: actions/upload-pages-artifact@" deploy
                 && has "uses: actions/deploy-pages@" deploy)

            // Indy-init ODR-COMP-P13: the test deploy connection and the artifact credential scan.
            check "only the deploy build receives the test connection secrets, opted in explicitly"
                (has "CAUSA_DEPLOY_CONNECTION: \"1\"" deploy
                 && has "DATA_ACCESS_KEY_CAUSA: ${{ secrets.DATA_ACCESS_KEY_CAUSA }}" deploy
                 && has "REPO_OWNER: ${{ secrets.REPO_OWNER }}" deploy
                 && has "DATA_SOURCE: ${{ secrets.DATA_SOURCE }}" deploy
                 && has "CAUSA_BRANCH: ${{ secrets.CAUSA_BRANCH }}" deploy
                 && not (has "secrets." build)
                 && not (has "secrets." ".github/workflows/candidate-acceptance.yml"))

            check "the published site is scanned for credentials before upload, allowing only the deploy key file"
                (has "- name: Scan the site for credentials" deploy
                 && has "config=dist/deploy-connection.json" deploy
                 && deploy |> fun p -> (files[p]).IndexOf("Scan the site for credentials", StringComparison.Ordinal) < (files[p]).IndexOf("upload-pages-artifact", StringComparison.Ordinal))

            check "the deployment guide states the test key exception and that the key is public"
                (has "ODR-COMP-P13" "DEPLOYMENT.md" && has "anyone can read the key" "DEPLOYMENT.md")

            check "only the deploy job may write Pages"
                (has "permissions:\n  contents: read" deploy && has "    permissions:\n      pages: write\n      id-token: write" deploy)

            check "the deployment guide states the open decision and how to enable it"
                (has "RQR-005" "DEPLOYMENT.md" && has "gh variable set DEPLOY_TARGET --body github-pages" "DEPLOYMENT.md")

            // Branch protection.
            match files |> Map.tryFind ".github/branch-protection.json" with
            | None -> check "branch protection is declared" false
            | Some text ->
                match BranchProtection.parse text with
                | Error errors -> check $"branch protection declaration parses: {joined errors}" false
                | Ok protection ->
                    check "branch protection requires exactly the scaffold's checks"
                        (protection.Branch = "main" && protection.RequiredChecks = Scaffolding.webRequiredChecks)

                    check "branch protection binds administrators and requires pull requests"
                        (protection.EnforceAdmins && protection.RequirePullRequest
                         && protection.RequiredApprovingReviewCount = 0
                         && not protection.AllowForcePushes && not protection.AllowDeletions)

            // `validate` is the job of praxis-validation.yml, which praxis init owns.
            check "each scaffold-owned required check is a job the scaffold's workflows define"
                (has "jobs:\n  build-and-test:" build
                 && has "jobs:\n  foundations:\n    uses: kemiller2002/praxis/.github/workflows/foundations-verify.yml@" ".github/workflows/echelon-foundations.yml")

            // Foundations declaration.
            match files |> Map.tryFind ".echelon/foundations.json" with
            | None -> check "foundations are declared" false
            | Some text ->
                use document = JsonDocument.Parse text
                let keys =
                    document.RootElement.GetProperty("capabilities").EnumerateObject()
                    |> Seq.map _.Name
                    |> Set.ofSeq

                check "foundations declare only the capabilities the Praxis schema allows, routing included for a web application"
                    (keys = set [ "aegis"; "forma"; "folio"; "limen"; "ordo"; "praxis"; "routing" ])

                let routing = document.RootElement.GetProperty("capabilities").GetProperty("routing")

                check "a web application requires the routing foundation on static hosting, against the scaffolded inventory (SAF-URL-6, SAF-URL-8)"
                    (routing.GetProperty("required").GetBoolean()
                     && routing.GetProperty("hosting").GetString() = "static"
                     && routing.GetProperty("inventory").GetString() = Scaffolding.RouteInventoryPath)

            // URL-addressable state (SAF-URL-1..10).
            match files |> Map.tryFind Scaffolding.RouteInventoryPath with
            | None -> check "the route inventory is scaffolded" false
            | Some text ->
                use document = JsonDocument.Parse text
                let root = document.RootElement
                let names = root.GetProperty("routes").EnumerateArray() |> Seq.map (fun route -> route.GetProperty("name").GetString()) |> List.ofSeq

                check "the route inventory is echelon.routes/v1 in hash mode with home and not-found routes (DF-LIMEN-2026-0006)"
                    (root.GetProperty("schema").GetString() = "echelon.routes/v1"
                     && root.GetProperty("mode").GetString() = "hash"
                     && root.GetProperty("home").GetString() = "home"
                     && root.GetProperty("notFound").GetString() = "notFound"
                     && names = [ "home"; "notFound" ])

                let hasKeys (element: JsonElement) (required: string list) =
                    let present = element.EnumerateObject() |> Seq.map _.Name |> Set.ofSeq
                    required |> List.forall present.Contains

                let routes = root.GetProperty("routes").EnumerateArray() |> List.ofSeq
                let parameters = routes |> List.collect (fun route -> route.GetProperty("params").EnumerateArray() |> List.ofSeq)

                check "the route inventory carries every key Limen 0.9.0's contract/routes.schema.json requires"
                    (hasKeys root [ "schema"; "mode"; "home"; "signIn"; "notFound"; "routes"; "legacy" ]
                     && routes |> List.forall (fun route -> hasKeys route [ "name"; "pattern"; "params"; "guards"; "requires"; "returnTarget" ])
                     && parameters |> List.forall (fun parameter -> hasKeys parameter [ "name"; "in"; "type"; "required"; "default"; "values" ]))

                let keys = root.EnumerateObject() |> Seq.map _.Name |> List.ofSeq
                check "the route inventory is written as Limen renders it: sorted keys, final newline"
                    (keys = List.sort keys && text.EndsWith("}\n", StringComparison.Ordinal))

            check "the engine owns a pure route codec, placeholder for Limen.Routing, compiled and round-trip tested (SAF-URL-9)"
                (has "let parse (location: string) : Route" "src/engine/Routes.fs"
                 && has "let format (route: Route) : string" "src/engine/Routes.fs"
                 && has "PLACEHOLDER until the project declares limen-fsharp 0.9.0 or later" "src/engine/Routes.fs"
                 && has "<Compile Include=\"Routes.fs\" />" "src/engine/App.Engine.fsproj"
                 && has "<Compile Include=\"RouteTests.fs\" />" "tests/App.Engine.Tests/App.Engine.Tests.fsproj"
                 && has "format (parse url) is the canonical url" "tests/App.Engine.Tests/RouteTests.fs")

            check "the web application's requirements include every deep-linking requirement"
                ([ 1..10 ] |> List.forall (fun number -> has $"**SAF-URL-{number}**" "requirements/URL-ADDRESSABLE-STATE.md"))

            match files |> Map.tryFind ".claude/settings.json" with
            | None -> check "Claude Code settings are scaffolded" false
            | Some text ->
                use document = JsonDocument.Parse text
                let root = document.RootElement
                let list (element: JsonElement) = element.EnumerateArray() |> Seq.choose (fun item -> item.GetString() |> Option.ofObj) |> List.ofSeq
                let allow = list (root.GetProperty("permissions").GetProperty("allow"))
                let deny = list (root.GetProperty("permissions").GetProperty("deny"))
                let autoMode = list (root.GetProperty("autoMode").GetProperty("allow"))

                check "the agent may run the repository toolchain and pull-request flow unattended"
                    ([ "Bash(git *)"; "Bash(gh pr *)"; "Bash(dotnet *)"; "Bash(npm *)"; "Bash(npx *)"; "Bash(./praxis *)" ] |> List.forall (fun rule -> List.contains rule allow))

                check "the web settings already carry every versioned Claude default (DF-CON-2026-A009)"
                    (ManagedJson.ensure ClaudeDefaults.SettingsPath (Some text) ClaudeDefaults.settings = Ok None)

                check "force pushes and repository deletion stay denied"
                    ([ "Bash(git push --force *)"; "Bash(git push -f *)"; "Bash(gh repo delete *)" ] |> List.forall (fun rule -> List.contains rule deny))

                check "auto mode may merge the agent's own pull requests only once the required checks are green"
                    (autoMode.Head = "$defaults"
                     && autoMode |> List.exists (fun rule -> rule.Contains("every required check is green", StringComparison.Ordinal)))

            check "the scaffold ignores build, test, package and browser outputs"
                ([ "bin/"; "obj/"; "dist/"; "TestResults/"; "node_modules/"; "test-results/"; "playwright-report/" ]
                 |> List.forall (fun entry -> has (entry + "\n") ".gitignore")))

/// A project on the current channel declares limen-fsharp (the F# Limen
/// packages through the NuGet release-asset feed). From 0.9.0 the engine then
/// routes through EchelonFoundry.Limen.Routing (CON-293), not the placeholder.
let runLimenRouting (check: string -> bool -> unit) =
    withTarget (fun target ->
        let json = webManifest.Replace("{\"id\":\"limen\",\"version\":\"0.7.1\"}", "{\"id\":\"limen\",\"version\":\"0.9.0\"}")
        let path = Path.Combine(Path.GetTempPath(), $"conditor-web-{Guid.NewGuid():N}.json")
        File.WriteAllText(path, json)

        try
            match Manifest.load path with
            | Error errors -> check $"limen-routing manifest loads: {joined errors}" false
            | Ok manifest ->
                let declared: ComponentRequest = { Id = Scaffolding.LimenFsharpSystem; Version = Some "0.9.0"; Required = false }

                let withFeed version =
                    { manifest with Components = manifest.Components @ [ { declared with Version = Some version } ] }

                check "limen-fsharp 0.9.0 or later selects Limen.Routing; earlier, absent or unparsable does not"
                    (Scaffolding.limenRoutingVersion (withFeed "0.9.0") = Some "0.9.0"
                     && Scaffolding.limenRoutingVersion (withFeed "0.10.2") = Some "0.10.2"
                     && Scaffolding.limenRoutingVersion (withFeed "0.8.0") = None
                     && Scaffolding.limenRoutingVersion (withFeed "latest") = None
                     && Scaffolding.limenRoutingVersion manifest = None)

                match Scaffolding.plan target Scaffolding.EmbeddedCatalog (withFeed "0.9.0") with
                | Error errors -> check $"limen-routing scaffold plans: {joined errors}" false
                | Ok planned ->
                    let files = Map.ofList planned
                    let has needle path = contains needle files path

                    check "the engine references EchelonFoundry.Limen.Routing at the declared limen-fsharp version"
                        (has "<PackageReference Include=\"EchelonFoundry.Limen.Routing\" Version=\"0.9.0\" />" "src/engine/App.Engine.fsproj"
                         && has "<Compile Include=\"Routes.fs\" />" "src/engine/App.Engine.fsproj")

                    check "the engine routes through Limen.Routing: table, codec, adopt/navigate/refine, ReturnTo, Link.share and Inventory.render"
                        ([ "open Limen.Routing"
                           "RouteTable.define"
                           "RouteCodec.create"
                           "RouteCodec.parse"
                           "RouteCodec.format"
                           "RouteCodec.adopt"
                           "RouteCodec.navigate"
                           "RouteCodec.refine"
                           "ReturnTo.capture"
                           "ReturnTo.resume"
                           "Link.share"
                           "Inventory.render"
                           "LocationMode.Hash" ]
                         |> List.forall (fun needle -> has needle "src/engine/Routes.fs")
                         && not (has "PLACEHOLDER" "src/engine/Routes.fs"))

                    check "the generated tests round-trip every view and hold the inventory byte-equal to Inventory.render"
                        ([ "parse (format view) is the view, for every view"
                           "format (parse url) is the canonical url"
                           "navigation pushes, refinement replaces"
                           "sign-in keeps the target"
                           "copy link is the absolute hash url"
                           "the committed route inventory is the table's Inventory.render output, byte for byte" ]
                         |> List.forall (fun needle -> has needle "tests/App.Engine.Tests/RouteTests.fs"))

                    check "the route inventory is the Limen.Routing table's rendered echelon.routes/v1 document"
                        (files |> Map.tryFind Scaffolding.RouteInventoryPath = Some Scaffolding.webLimenRouteInventory
                         && has "\"signIn\": \"signIn\"" Scaffolding.RouteInventoryPath
                         && has "\"mode\": \"hash\"" Scaffolding.RouteInventoryPath)

                    check "no unrendered template tokens remain in the Limen.Routing scaffold"
                        (files |> Map.forall (fun _ text -> not (text.Contains("@@", StringComparison.Ordinal))))
        finally
            if File.Exists path then File.Delete path)

// SD-1: the scaffold pins each npm-bound component through the distribution
// its authority declares: an npm registry release by exact version, a GitHub
// release asset by its exact tarball URL. Conditor 0.10.8 rendered Folio
// 0.4.0 as the npm reference "0.4.0", which npm cannot install: Folio is
// distributed only as a release asset (Registry echelon-current 1.25.0).

let private repositoryRoot =
    let rec up (directory: DirectoryInfo option) =
        match directory with
        | Some d when File.Exists(Path.Combine(d.FullName, "Conditor.slnx")) -> d.FullName
        | Some d -> up (d.Parent |> Option.ofObj)
        | None -> invalidOp "Conditor repository root (Conditor.slnx) was not found."

    up (Some(DirectoryInfo AppContext.BaseDirectory))

/// echelon-current 1.25.0 linux-x64, byte-identical to the authority Indy
/// init rehearsals 2 and 3 bootstrapped from (sha256 06026da5...).
let private echelonCurrent125 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.25.0-linux-x64.json")

let private rehearsalComponents =
    """{"id":"praxis","version":"3.16.0"},{"id":"ordo","version":"1.17.0"},{"id":"percepta","version":"0.1.0"},{"id":"aegis","version":"1.0.0"},{"id":"limen","version":"0.9.0"},{"id":"forma","version":"0.9.0"},{"id":"folio","version":"0.4.0"},{"id":"limen-fsharp","version":"0.9.0"}"""

let private sha256Hex (bytes: byte array) =
    Convert.ToHexString(Security.Cryptography.SHA256.HashData bytes).ToLowerInvariant()

/// Plans the web scaffold in `target` under the resolved release set `set`.
let private planUnderAuthority target (set: byte array) (components: string) =
    let authority = Path.Combine(target, ".conditor", "authority", "resolved-release-set.json")
    Directory.CreateDirectory(Path.GetDirectoryName authority |> Option.ofObj |> Option.defaultValue target) |> ignore
    File.WriteAllBytes(authority, set)

    let authorityJson =
        $"\"registryAuthority\":{{\"kind\":\"resolved-release-set\",\"path\":\".conditor/authority/resolved-release-set.json\",\"sha256\":\"{sha256Hex set}\"}}"

    planFor
        target
        ("""{"schemaVersion":1,"name":"Indy Web","components":["""
         + components
         + """],"requirements":[],"execution":{"enabled":false},"scaffold":{"kind":"fsharp-limen-web","name":"Indy Web"},"""
         + authorityJson
         + "}")

let private dependenciesOf (plan: InstallationPlan) =
    scaffoldFiles plan
    |> Map.tryFind "package.json"
    |> Option.map (fun text ->
        use document = JsonDocument.Parse text

        document.RootElement.GetProperty("dependencies").EnumerateObject()
        |> Seq.map (fun property -> property.Name, property.Value.GetString() |> Option.ofObj |> Option.defaultValue "")
        |> Map.ofSeq)
    |> Option.defaultValue Map.empty

/// The specifier a set's declared distribution calls for, computed here from
/// the set itself rather than from Conditor: npm -> the exact version;
/// github-release -> the release asset of the one package artifact.
let private declaredSpecifiers (set: byte array) =
    use document = JsonDocument.Parse set

    document.RootElement.GetProperty("components").EnumerateArray()
    |> Seq.filter (fun entry -> entry.GetProperty("distributionClass").GetString() = "web-package")
    |> Seq.map (fun entry ->
        let text (name: string) (element: JsonElement) = element.GetProperty(name).GetString() |> Option.ofObj |> Option.defaultValue ""
        let distribution = entry.GetProperty "distribution"

        let artifact =
            entry.GetProperty("artifacts").EnumerateArray()
            |> Seq.find (fun item -> text "purpose" item = "package")
            |> text "name"

        let specifier =
            match text "mechanism" distribution with
            | "npm" -> text "version" entry
            | "github-release" -> $"""https://github.com/{text "repository" entry}/releases/download/{text "tag" entry}/{artifact}"""
            | other -> $"<unexpected mechanism {other}>"

        text "package" distribution, specifier)
    |> Map.ofSeq

/// The set with one component's `distribution` replaced.
let private redistribute (systemId: string) (distribution: string) (set: byte array) =
    match Nodes.JsonNode.Parse(set) with
    | :? Nodes.JsonObject as root ->
        match root["components"] with
        | :? Nodes.JsonArray as components ->
            components
            |> Seq.iter (function
                | :? Nodes.JsonObject as entry when (entry["systemId"] |> Option.ofObj |> Option.map _.GetValue<string>()) = Some systemId ->
                    entry["distribution"] <- Nodes.JsonNode.Parse distribution
                | _ -> ())
        | _ -> ()

        Text.Encoding.UTF8.GetBytes(root.ToJsonString())
    | _ -> invalidOp "the resolved release set is not a JSON object"

[<Literal>]
let private FolioAsset040 =
    "https://github.com/kemiller2002/folio/releases/download/v0.4.0/echelon-foundry-print-components-0.4.0.tgz"

[<Literal>]
let private FormaAsset090 =
    "https://github.com/kemiller2002/forma/releases/download/v0.9.0/echelon-foundry-design-system-0.9.0.tgz"

[<Literal>]
let private LimenAsset090 =
    "https://github.com/kemiller2002/limen/releases/download/v0.9.0/echelon-foundry-limen-0.9.0.tgz"

/// echelon-current 1.27.0 linux-x64, byte-identical to the Registry's
/// prepared cut (echelon-registry WI-0062, sha256 7cfb3e2b...): 1.26.0 with
/// Dokimos 0.6.0 -> 0.7.0 and the `capabilities` record of the REG-PAIR-001
/// pairing verified-completion-attested (Praxis >=3.17.0 requires Dokimos
/// >=0.7.0). Indy-init OD-INDY-8 approves the kickoff set only after this
/// Conditor qualification (DF-CON-2026-A007).
let private echelonCurrent127 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.27.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.27.0 selections: only
/// Praxis 3.16.0 -> 3.20.0 differs, because Dokimos is not declared.
let private kickoffComponents =
    rehearsalComponents.Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.20.0"}""")

let runKickoffSet127 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.27.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent127

        check "the vendored echelon-current 1.27.0 set is the Registry's prepared cut"
            (sha256Hex set = "7cfb3e2beab0777e849e090bc85c0755f2b841e3430b9c125addfe332d091734")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        check "1.27.0 selects Praxis 3.20.0 with Dokimos 0.7.0" (selected "praxis" = Some "3.20.0" && selected "dokimos" = Some "0.7.0")

        check "1.27.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        // The workstation reads the set, its new `capabilities` property
        // included, and installs Dokimos 0.7.0 under its lifecycle identity.
        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent127 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.27.0: {error}" false
        | Ok profile ->
            let dokimos = profile.Components |> List.tryFind (fun c -> c.Id = "dokimos")

            check "the workstation installs Dokimos 0.7.0 from 1.27.0 with its release commit as identity"
                (dokimos
                 |> Option.exists (fun c ->
                     c.Version = "0.7.0"
                     && c.Lifecycle |> Option.exists (fun l -> l.SourceCommit = "04b5f856367b47a087285109c1fc5923ec351389")))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.27.0: {joined errors}" false
            | Ok plan ->
                check "under 1.27.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     let dependencies = dependenciesOf plan
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

        withTarget (fun target ->
            // A repository that wants attested verified completion declares
            // Dokimos; Conditor takes it on Registry authority through the
            // generic repository-lifecycle contract, with no descriptor.
            match planUnderAuthority target set (kickoffComponents + """,{"id":"dokimos","version":"0.7.0"}""") with
            | Error errors -> check $"a kickoff manifest that declares Dokimos 0.7.0 plans under 1.27.0: {joined errors}" false
            | Ok plan ->
                let dokimos =
                    plan.Actions
                    |> List.filter (fun action -> action.ComponentId = "dokimos")
                    |> List.choose (fun action ->
                        match action.Execution with
                        | ExternalProcess(command, arguments) -> Some(action.ComponentVersion, command, List.tryHead arguments)
                        | _ -> None)

                check "Dokimos 0.7.0 is initialized and verified through its repository lifecycle"
                    (dokimos = [ "0.7.0", "dokimos", Some "init"; "0.7.0", "dokimos", Some "verify" ]))

[<Literal>]
let private FolioAsset041 =
    "https://github.com/kemiller2002/folio/releases/download/v0.4.1/echelon-foundry-print-components-0.4.1.tgz"

/// echelon-current 1.28.0 linux-x64, byte-identical to the Registry's
/// prepared cut (echelon-registry WI-0064, #98, sha256 5aee6c3c...): 1.27.0
/// with Praxis 3.20.0 -> 3.21.0 (the requirements-preservation gate), Folio
/// 0.4.0 -> 0.4.1 and the Percepta semantic CLI percepta-semantic 0.2.1 that
/// Indy-init OD-INDY-2 requires the kickoff set to pin. OD-INDY-8 approves it
/// only after this Conditor qualification (DF-CON-2026-A007).
let private echelonCurrent128 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.28.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.28.0 selections.
let private kickoffComponents128 =
    rehearsalComponents
        .Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.21.0"}""")
        .Replace("""{"id":"folio","version":"0.4.0"}""", """{"id":"folio","version":"0.4.1"}""")

let runKickoffSet128 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.28.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent128

        check "the vendored echelon-current 1.28.0 set is the Registry's prepared cut"
            (sha256Hex set = "5aee6c3c355dbb1b556d7a1dba9db80ece9c88862f31239c3558c441bb7abc67")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections = [ "praxis"; "folio"; "percepta-semantic"; "dokimos" ] |> List.map selected

        check "1.28.0 selects Praxis 3.21.0, Folio 0.4.1, percepta-semantic 0.2.1 and Dokimos 0.7.0"
            (selections = [ Some "3.21.0"; Some "0.4.1"; Some "0.2.1"; Some "0.7.0" ])

        check "1.28.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        // The workstation installs the semantic CLI as a plain host tool: it
        // has no repository lifecycle, so it is no conditor.json component
        // (DF-CON-2026-A007).
        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent128 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.28.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs percepta-semantic 0.2.1 as the host tool percepta, with no repository lifecycle"
                (installed "percepta-semantic"
                 |> Option.exists (fun c ->
                     c.Version = "0.2.1"
                     && c.Executable = "percepta"
                     && c.Tag = "percepta-semantic-v0.2.1"
                     && c.Lifecycle.IsNone
                     && not c.Assets.IsEmpty))

            check "the workstation installs Praxis 3.21.0 from 1.28.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.21.0" && c.Tag = "v3.21.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents128 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.28.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.28.0, Folio 0.4.1 is pinned to its Registry release asset"
                    (dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.28.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

/// echelon-current 1.29.0 linux-x64, byte-identical to the Registry's
/// proposed cut (echelon-registry WI-0066, sha256 d3774e7a...): 1.28.0 with
/// Praxis 3.21.0 -> 3.22.0 (praxis inbox admit-plan), Ordo 1.17.0 -> 1.18.0
/// (sde verification schedule), Dokimos 0.7.0 -> 0.8.0 (evidence reuse) and
/// percepta-semantic 0.2.1 -> 0.3.0 (percepta verify-app), the releases Indy
/// rehearsal 5 needs. OD-INDY-8 approves it only after this Conditor
/// qualification (DF-CON-2026-A007).
let private echelonCurrent129 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.29.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.29.0 selections.
let private kickoffComponents129 =
    rehearsalComponents
        .Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.22.0"}""")
        .Replace("""{"id":"ordo","version":"1.17.0"}""", """{"id":"ordo","version":"1.18.0"}""")
        .Replace("""{"id":"folio","version":"0.4.0"}""", """{"id":"folio","version":"0.4.1"}""")

let runKickoffSet129 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.29.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent129

        check "the vendored echelon-current 1.29.0 set is the Registry's proposed cut"
            (sha256Hex set = "d3774e7a24c0df9728ec2fcec197aa2582cfc612c642342c800d64aa4583a290")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections = [ "praxis"; "ordo"; "dokimos"; "percepta-semantic"; "folio" ] |> List.map selected

        check "1.29.0 selects Praxis 3.22.0, Ordo 1.18.0, Dokimos 0.8.0, percepta-semantic 0.3.0 and Folio 0.4.1"
            (selections = [ Some "3.22.0"; Some "1.18.0"; Some "0.8.0"; Some "0.3.0"; Some "0.4.1" ])

        check "1.29.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent129 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.29.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs percepta-semantic 0.3.0 as the host tool percepta, with no repository lifecycle"
                (installed "percepta-semantic"
                 |> Option.exists (fun c ->
                     c.Version = "0.3.0"
                     && c.Executable = "percepta"
                     && c.Tag = "percepta-semantic-v0.3.0"
                     && c.Lifecycle.IsNone
                     && not c.Assets.IsEmpty))

            check "the workstation installs Dokimos 0.8.0 from 1.29.0 with its release commit as identity"
                (installed "dokimos"
                 |> Option.exists (fun c ->
                     c.Version = "0.8.0"
                     && c.Lifecycle |> Option.exists (fun l -> l.SourceCommit = "49a92b89639b647c7ad3ea206b6f71611156f9f0")))

            check "the workstation installs Praxis 3.22.0 and Ordo 1.18.0 from 1.29.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.22.0" && c.Tag = "v3.22.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.18.0" && c.Tag = "v1.18.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents129 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.29.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.29.0, Folio 0.4.1 is pinned to its Registry release asset"
                    (dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.29.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

        withTarget (fun target ->
            // A repository that declares Dokimos takes 0.8.0 on Registry
            // authority through the generic repository-lifecycle contract.
            match planUnderAuthority target set (kickoffComponents129 + """,{"id":"dokimos","version":"0.8.0"}""") with
            | Error errors -> check $"a kickoff manifest that declares Dokimos 0.8.0 plans under 1.29.0: {joined errors}" false
            | Ok plan ->
                let dokimos =
                    plan.Actions
                    |> List.filter (fun action -> action.ComponentId = "dokimos")
                    |> List.choose (fun action ->
                        match action.Execution with
                        | ExternalProcess(command, arguments) -> Some(action.ComponentVersion, command, List.tryHead arguments)
                        | _ -> None)

                check "Dokimos 0.8.0 is initialized and verified through its repository lifecycle"
                    (dokimos = [ "0.8.0", "dokimos", Some "init"; "0.8.0", "dokimos", Some "verify" ]))

[<Literal>]
let private FormaAsset0100 =
    "https://github.com/kemiller2002/forma/releases/download/v0.10.0/echelon-foundry-design-system-0.10.0.tgz"

/// echelon-current 1.31.0 linux-x64, byte-identical to the set the Registry's
/// own tools resolve for the proposed cut (sha256 4d30d15f...): the approved
/// 1.30.0 with Praxis 3.22.0 -> 3.23.0 (praxis work evidence, praxis streams
/// check), Ordo 1.18.0 -> 1.19.0 (per-policy and per-obligation evidence
/// freshness in sde verification schedule), Dokimos 0.8.0 -> 0.9.0 (the
/// release checkpoint, mandatory final verification) and Limen 0.9.0 -> 0.9.1
/// (limen wasm-check). OD-INDY-8 approves it only after this Conditor
/// qualification (DF-CON-2026-A007).
let private echelonCurrent131 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.31.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.31.0 selections.
let private kickoffComponents131 =
    rehearsalComponents
        .Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.23.0"}""")
        .Replace("""{"id":"ordo","version":"1.17.0"}""", """{"id":"ordo","version":"1.19.0"}""")
        .Replace("""{"id":"limen","version":"0.9.0"}""", """{"id":"limen","version":"0.9.1"}""")
        .Replace("""{"id":"forma","version":"0.9.0"}""", """{"id":"forma","version":"0.10.0"}""")
        .Replace("""{"id":"folio","version":"0.4.0"}""", """{"id":"folio","version":"0.4.1"}""")

let runKickoffSet131 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.31.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent131

        check "the vendored echelon-current 1.31.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "4d30d15f3b268a0b2673d511d092d592c086eadc985283606b536e6c027287d8")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "ordo"; "dokimos"; "limen"; "percepta-semantic"; "forma"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.31.0 selects Praxis 3.23.0, Ordo 1.19.0, Dokimos 0.9.0 and Limen 0.9.1, and keeps percepta-semantic 0.3.0, Forma 0.10.0, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.23.0"; Some "1.19.0"; Some "0.9.0"; Some "0.9.1"; Some "0.3.0"; Some "0.10.0"; Some "0.4.1"; Some "0.9.0" ])

        check "1.31.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent131 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.31.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs Dokimos 0.9.0 from 1.31.0 with its release commit as identity"
                (installed "dokimos"
                 |> Option.exists (fun c ->
                     c.Version = "0.9.0"
                     && c.Tag = "dokimos-v0.9.0"
                     && c.Lifecycle |> Option.exists (fun l -> l.SourceCommit = "2dab315ba10c8eef652562ffa4543eee10942a51")))

            check "the workstation installs Praxis 3.23.0 and Ordo 1.19.0 from 1.31.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.23.0" && c.Tag = "v3.23.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.19.0" && c.Tag = "v1.19.0"))

            check "the workstation keeps percepta-semantic 0.3.0 as the host tool percepta, with no repository lifecycle"
                (installed "percepta-semantic"
                 |> Option.exists (fun c -> c.Version = "0.3.0" && c.Executable = "percepta" && c.Lifecycle.IsNone))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents131 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.31.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "under 1.31.0, Limen 0.9.1, which the Registry distributes through npm, keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "SD-1: under 1.31.0, Forma 0.10.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0100
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.31.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

        withTarget (fun target ->
            // A repository that declares Dokimos takes 0.9.0 on Registry
            // authority through the generic repository-lifecycle contract.
            match planUnderAuthority target set (kickoffComponents131 + """,{"id":"dokimos","version":"0.9.0"}""") with
            | Error errors -> check $"a kickoff manifest that declares Dokimos 0.9.0 plans under 1.31.0: {joined errors}" false
            | Ok plan ->
                let dokimos =
                    plan.Actions
                    |> List.filter (fun action -> action.ComponentId = "dokimos")
                    |> List.choose (fun action ->
                        match action.Execution with
                        | ExternalProcess(command, arguments) -> Some(action.ComponentVersion, command, List.tryHead arguments)
                        | _ -> None)

                check "Dokimos 0.9.0 is initialized and verified through its repository lifecycle"
                    (dokimos = [ "0.9.0", "dokimos", Some "init"; "0.9.0", "dokimos", Some "verify" ]))

[<Literal>]
let private FormaAsset0110 =
    "https://github.com/kemiller2002/forma/releases/download/v0.11.0/echelon-foundry-design-system-0.11.0.tgz"

/// echelon-current 1.32.0 linux-x64, byte-identical to the set the Registry's
/// own tools resolve for the proposed cut (sha256 bf52d105...): the approved
/// 1.31.0 with Forma 0.10.0 -> 0.11.0 (typography roles) and the optional Arca
/// 0.5.0 -> 0.6.0 (only a provider can confirm a write). Its native host tools
/// are 1.31.0's. OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent132 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.32.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.32.0 selections.
let private kickoffComponents132 =
    rehearsalComponents
        .Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.23.0"}""")
        .Replace("""{"id":"ordo","version":"1.17.0"}""", """{"id":"ordo","version":"1.19.0"}""")
        .Replace("""{"id":"limen","version":"0.9.0"}""", """{"id":"limen","version":"0.9.1"}""")
        .Replace("""{"id":"forma","version":"0.9.0"}""", """{"id":"forma","version":"0.11.0"}""")
        .Replace("""{"id":"folio","version":"0.4.0"}""", """{"id":"folio","version":"0.4.1"}""")

let runKickoffSet132 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.32.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent132

        check "the vendored echelon-current 1.32.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "bf52d105279f5239697239cd7d57485f632f022f7bb89e2ca89cc852314527d1")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "forma"; "arca"; "praxis"; "ordo"; "dokimos"; "limen"; "percepta-semantic"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.32.0 selects Forma 0.11.0 and Arca 0.6.0, and keeps Praxis 3.23.0, Ordo 1.19.0, Dokimos 0.9.0, Limen 0.9.1, percepta-semantic 0.3.0, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "0.11.0"; Some "0.6.0"; Some "3.23.0"; Some "1.19.0"; Some "0.9.0"; Some "0.9.1"; Some "0.3.0"; Some "0.4.1"; Some "0.9.0" ])

        check "1.32.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent132 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.32.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs 1.31.0's native host tools from 1.32.0: Praxis 3.23.0, Ordo 1.19.0, Dokimos 0.9.0 and percepta-semantic 0.3.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.23.0" && c.Tag = "v3.23.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.19.0" && c.Tag = "v1.19.0")
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.9.0" && c.Tag = "dokimos-v0.9.0")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.3.0" && c.Lifecycle.IsNone))

        // Arca has no Conditor descriptor. A repository that declares it takes
        // the selected release through the release-asset NuGet feed, proved
        // against the Registry digests (docs/nuget-feed-contract.md).
        match NugetFeed.loadAll echelonCurrent132 with
        | Error errors -> check $"""1.32.0's NuGet feed releases load: {String.concat "; " errors}""" false
        | Ok feeds ->
            check "1.32.0 serves Arca 0.6.0 through the release-asset feed with the published package digests"
                (feeds
                 |> Map.tryFind "arca"
                 |> Option.exists (fun arca ->
                     arca.Version = "0.6.0"
                     && arca.Tag = "v0.6.0"
                     && arca.ReleaseManifestSha256 = "8f2cd0dab3dd8a3e5c67639538b086b97adc93833a3129b4d695632c664c3612"
                     && (arca.Packages |> List.map (fun p -> p.PackageId, p.Sha256)) =
                         [ "EchelonFoundry.Arca.Core", "e93c434553819704f57bfc6c9e70ed0333ca2dad37247ce9d4068a7abffc9646"
                           "EchelonFoundry.Arca.GitHub", "34f160c4825952f0b2f8c48cb06943bdb2f6c25ed357ced31e9a8d2240c57fe9"
                           "EchelonFoundry.Arca.Limen", "c4ef571f1fd1171cbe1a441ad5cd6d574c5faea148a45effd0b94f4131535a11" ]))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents132 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.32.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.32.0, Forma 0.11.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0110
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.32.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.32.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

[<Literal>]
let private FormaAsset0120 =
    "https://github.com/kemiller2002/forma/releases/download/v0.12.0/echelon-foundry-design-system-0.12.0.tgz"

/// echelon-current 1.33.0 linux-x64, byte-identical to the set the Registry's
/// own tools resolve for the proposed cut (sha256 de658f5a...): the approved
/// 1.32.0 with Praxis 3.23.0 -> 3.24.0 (owner-authorized autonomous
/// execution; the starter praxis-validation workflow runs once per ref),
/// Forma 0.11.0 -> 0.12.0 (A11Y-NONTEXT-CONTRAST and token:status-*) and the
/// optional Arca 0.6.0 -> 0.7.0 (bounded synchronization scheduling).
/// OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent133 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.33.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.33.0 selections.
let private kickoffComponents133 =
    rehearsalComponents
        .Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.24.0"}""")
        .Replace("""{"id":"ordo","version":"1.17.0"}""", """{"id":"ordo","version":"1.19.0"}""")
        .Replace("""{"id":"limen","version":"0.9.0"}""", """{"id":"limen","version":"0.9.1"}""")
        .Replace("""{"id":"forma","version":"0.9.0"}""", """{"id":"forma","version":"0.12.0"}""")
        .Replace("""{"id":"folio","version":"0.4.0"}""", """{"id":"folio","version":"0.4.1"}""")

let runKickoffSet133 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.33.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent133

        check "the vendored echelon-current 1.33.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "de658f5aba301b7c588787d1ff3ca9fd64aad01852af53d8915eb43804401ac7")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "forma"; "arca"; "ordo"; "dokimos"; "limen"; "percepta-semantic"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.33.0 selects Praxis 3.24.0, Forma 0.12.0 and Arca 0.7.0, and keeps Ordo 1.19.0, Dokimos 0.9.0, Limen 0.9.1, percepta-semantic 0.3.0, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.24.0"; Some "0.12.0"; Some "0.7.0"; Some "1.19.0"; Some "0.9.0"; Some "0.9.1"; Some "0.3.0"; Some "0.4.1"; Some "0.9.0" ])

        check "1.33.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent133 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.33.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs Praxis 3.24.0 from 1.33.0 and keeps Ordo 1.19.0, Dokimos 0.9.0 and percepta-semantic 0.3.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.24.0" && c.Tag = "v3.24.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.19.0" && c.Tag = "v1.19.0")
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.9.0" && c.Tag = "dokimos-v0.9.0")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.3.0" && c.Lifecycle.IsNone))

        // Arca has no Conditor descriptor. A repository that declares it takes
        // the selected release through the release-asset NuGet feed, proved
        // against the Registry digests (docs/nuget-feed-contract.md).
        match NugetFeed.loadAll echelonCurrent133 with
        | Error errors -> check $"""1.33.0's NuGet feed releases load: {String.concat "; " errors}""" false
        | Ok feeds ->
            check "1.33.0 serves Arca 0.7.0 through the release-asset feed with the published package digests"
                (feeds
                 |> Map.tryFind "arca"
                 |> Option.exists (fun arca ->
                     arca.Version = "0.7.0"
                     && arca.Tag = "v0.7.0"
                     && arca.ReleaseManifestSha256 = "dca9f0ebd2ab0edc1c2a7a5e902359df45d3a8b664d25b779a6f48cd4189b600"
                     && (arca.Packages |> List.map (fun p -> p.PackageId, p.Sha256)) =
                         [ "EchelonFoundry.Arca.Core", "931a1f29c1df1f815104a58daa85cca59d38f68fff6598bd20c0327edafd7622"
                           "EchelonFoundry.Arca.GitHub", "9f8ef324119e25cba1c3d9dfcfac9c457db31b78ac7f30ddc2eef1499b20bc94"
                           "EchelonFoundry.Arca.Limen", "966966a23dc85e02bbb69f8dd82525af23336e38daaf542305980f8d853c15e7" ]))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents133 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.33.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.33.0, Forma 0.12.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0120
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.33.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.33.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

[<Literal>]
let private FormaAsset0130 =
    "https://github.com/kemiller2002/forma/releases/download/v0.13.0/echelon-foundry-design-system-0.13.0.tgz"

/// echelon-current 1.34.0 linux-x64, byte-identical to the set the Registry's
/// own tools resolve for the proposed cut (sha256 7765bdb3...): the approved
/// 1.33.0 with only Ordo 1.19.0 -> 1.20.0 (opt-in ordo.decision-event/1
/// decision events; no change to the lifecycle commands or the installed .sde
/// payload) and Forma 0.12.0 -> 0.13.0 (layout reliability, LRP-001).
/// OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent134 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.34.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.34.0 selections.
let private kickoffComponents134 =
    rehearsalComponents
        .Replace("""{"id":"praxis","version":"3.16.0"}""", """{"id":"praxis","version":"3.24.0"}""")
        .Replace("""{"id":"ordo","version":"1.17.0"}""", """{"id":"ordo","version":"1.20.0"}""")
        .Replace("""{"id":"limen","version":"0.9.0"}""", """{"id":"limen","version":"0.9.1"}""")
        .Replace("""{"id":"forma","version":"0.9.0"}""", """{"id":"forma","version":"0.13.0"}""")
        .Replace("""{"id":"folio","version":"0.4.0"}""", """{"id":"folio","version":"0.4.1"}""")

let runKickoffSet134 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.34.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent134

        check "the vendored echelon-current 1.34.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "7765bdb328792c8b77dc198d531dcd0e19fee50d6b4ddc5a850518f40063aceb")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "ordo"; "forma"; "praxis"; "arca"; "dokimos"; "limen"; "percepta-semantic"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.34.0 selects Ordo 1.20.0 and Forma 0.13.0, and keeps Praxis 3.24.0, Arca 0.7.0, Dokimos 0.9.0, Limen 0.9.1, percepta-semantic 0.3.0, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "1.20.0"; Some "0.13.0"; Some "3.24.0"; Some "0.7.0"; Some "0.9.0"; Some "0.9.1"; Some "0.3.0"; Some "0.4.1"; Some "0.9.0" ])

        check "1.34.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent134 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.34.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs Ordo 1.20.0 from 1.34.0 with the published linux-x64 asset digest"
                (installed "ordo"
                 |> Option.exists (fun c ->
                     c.Version = "1.20.0"
                     && c.Tag = "v1.20.0"
                     && c.Assets
                        |> Map.tryFind "linux-x64"
                        |> Option.exists (fun asset ->
                            asset.Name = "ordo-linux-x64.tar.gz"
                            && asset.Sha256 = "c5851a5bead4145d6bb5bb56bfab67927c9db06c84960136f677bc94fc84e3cf")))

            check "the workstation keeps Praxis 3.24.0, Dokimos 0.9.0 and percepta-semantic 0.3.0 from 1.34.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.24.0" && c.Tag = "v3.24.0")
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.9.0" && c.Tag = "dokimos-v0.9.0")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.3.0" && c.Lifecycle.IsNone))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents134 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.34.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.34.0, Forma 0.13.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0130
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.34.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.34.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

/// echelon-current 1.35.0 linux-x64, byte-identical to the set the Registry's
/// own tools resolve for the proposed cut (sha256 bc0f9515...): the approved
/// 1.34.0 with only Dokimos 0.9.0 -> 0.10.0 (`dokimos verification compile |
/// scaffold | coverage | probe`) and percepta-semantic 0.3.0 -> 0.4.0
/// (`percepta spec-preflight`). Neither has a Conditor component descriptor,
/// so the web-package selections are 1.34.0's. OD-INDY-8 approves it only
/// after this Conditor qualification (DF-CON-2026-A007).
let private echelonCurrent135 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.35.0-linux-x64.json")

let runKickoffSet135 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.35.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent135

        check "the vendored echelon-current 1.35.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "bc0f95150a2abc1850340bfddc3b94814820aa1ed0ed10687ecd029ec9398aab")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "dokimos"; "percepta-semantic"; "ordo"; "forma"; "praxis"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.35.0 selects Dokimos 0.10.0 and percepta-semantic 0.4.0, and keeps Ordo 1.20.0, Forma 0.13.0, Praxis 3.24.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "0.10.0"; Some "0.4.0"; Some "1.20.0"; Some "0.13.0"; Some "3.24.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.35.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent135 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.35.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            let publishes version tag assetName sha256 (c: Workstation.ProfileComponent) =
                c.Version = version
                && c.Tag = tag
                && c.Assets
                   |> Map.tryFind "linux-x64"
                   |> Option.exists (fun asset -> asset.Name = assetName && asset.Sha256 = sha256)

            check "the workstation installs Dokimos 0.10.0 from 1.35.0 with the published linux-x64 asset digest"
                (installed "dokimos"
                 |> Option.exists (
                     publishes "0.10.0" "dokimos-v0.10.0" "dokimos-linux-x64.tar.gz"
                         "b08c2235ce6bc2f8c62be916773f0a0ef869aec853332452e7ef022259761cc1"
                 ))

            check "the workstation installs percepta-semantic 0.4.0 from 1.35.0 with the published linux-x64 asset digest"
                (installed "percepta-semantic"
                 |> Option.exists (fun c ->
                     c.Lifecycle.IsNone
                     && publishes "0.4.0" "percepta-semantic-v0.4.0" "percepta-semantic-0.4.0-linux-x64.tar.gz"
                         "6c498b170818bbeeb0eae22da236007440d806c645e9e7a0acc1c0e0bcb67a34" c))

            check "the workstation keeps Praxis 3.24.0 and Ordo 1.20.0 from 1.35.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.24.0" && c.Tag = "v3.24.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents134 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.35.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.35.0, Forma 0.13.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0130
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.35.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.35.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

/// echelon-current 1.36.0 linux-x64, byte-identical to the set the Registry's
/// own tools resolve for the proposed cut (echelon-registry#108, sha256
/// 1189bc9b...): the approved 1.35.0 with only Praxis 3.24.0 -> 3.25.0 (the
/// requirement catalog compiler, `praxis requirements manifest compile |
/// check`) and Dokimos 0.10.0 -> 0.11.0 (manifest-driven requirement
/// verification, `dokimos verification requirements`). Dokimos has no Conditor
/// component descriptor, so the web-package selections are 1.35.0's. OD-INDY-8
/// approves it only after this Conditor qualification (DF-CON-2026-A007).
let private echelonCurrent136 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.36.0-linux-x64.json")

/// The Rehearsal 3 bootstrap manifest moved to the 1.36.0 selections.
let private kickoffComponents136 =
    kickoffComponents134.Replace("""{"id":"praxis","version":"3.24.0"}""", """{"id":"praxis","version":"3.25.0"}""")

let runKickoffSet136 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.36.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent136

        check "the vendored echelon-current 1.36.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "1189bc9bcb90dbc375d3af829569455349f17e2be3941da46230e57d83161797")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.36.0 selects Praxis 3.25.0 and Dokimos 0.11.0, and keeps percepta-semantic 0.4.0, Ordo 1.20.0, Forma 0.13.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.25.0"; Some "0.11.0"; Some "0.4.0"; Some "1.20.0"; Some "0.13.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.36.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent136 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.36.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            let publishes version tag assetName sha256 (c: Workstation.ProfileComponent) =
                c.Version = version
                && c.Tag = tag
                && c.Assets
                   |> Map.tryFind "linux-x64"
                   |> Option.exists (fun asset -> asset.Name = assetName && asset.Sha256 = sha256)

            check "the workstation installs Praxis 3.25.0 from 1.36.0 with the published linux-x64 asset digest"
                (installed "praxis"
                 |> Option.exists (
                     publishes "3.25.0" "v3.25.0" "praxis-linux-x64.tar.gz"
                         "98e2ecaccac3f0502d755569bf2dddef852947b43a7989c570fcfff25f82d0c8"
                 ))

            check "the workstation installs Dokimos 0.11.0 from 1.36.0 with the published linux-x64 asset digest"
                (installed "dokimos"
                 |> Option.exists (
                     publishes "0.11.0" "dokimos-v0.11.0" "dokimos-linux-x64.tar.gz"
                         "a2e9927f774e71f937bcdf6c61965399689923594996f1030bfc7442d0add9c3"
                 ))

            check "the workstation keeps percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.36.0"
                (installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents136 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.36.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.36.0, Forma 0.13.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0130
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.36.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.36.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

/// echelon-current 1.37.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#109, sha256
/// bba3594a...): the approved 1.36.0 with only Dokimos 0.11.0 -> 0.11.1 (a
/// patch release: `dokimos verification requirements` accepts the url-input
/// requirement component; dokimos#67). Dokimos has no Conditor component
/// descriptor and is not a REG-RU-007 declared component, so the web-package
/// selections and the kickoff manifest are 1.36.0's, and no Conditor release
/// is needed. OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent137 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.37.0-linux-x64.json")

let runKickoffSet137 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.37.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent137

        check "the vendored echelon-current 1.37.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "bba3594ad1db8a4cee3550620c4a86dd5cbb5ce2f4bc183ea50951476b29ca91")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.37.0 selects Dokimos 0.11.1, and keeps Praxis 3.25.0, percepta-semantic 0.4.0, Ordo 1.20.0, Forma 0.13.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "0.13.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.37.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent137 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.37.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            let publishes version tag assetName sha256 (c: Workstation.ProfileComponent) =
                c.Version = version
                && c.Tag = tag
                && c.Assets
                   |> Map.tryFind "linux-x64"
                   |> Option.exists (fun asset -> asset.Name = assetName && asset.Sha256 = sha256)

            check "the workstation installs Dokimos 0.11.1 from 1.37.0 with the published linux-x64 asset digest"
                (installed "dokimos"
                 |> Option.exists (
                     publishes "0.11.1" "dokimos-v0.11.1" "dokimos-linux-x64.tar.gz"
                         "31578ce40622823c323cd2d9699aebd08c98503c59122d61b4bc98e6f06dc337"
                 ))

            check "the workstation keeps Praxis 3.25.0 from 1.37.0 with the published linux-x64 asset digest"
                (installed "praxis"
                 |> Option.exists (
                     publishes "3.25.0" "v3.25.0" "praxis-linux-x64.tar.gz"
                         "98e2ecaccac3f0502d755569bf2dddef852947b43a7989c570fcfff25f82d0c8"
                 ))

            check "the workstation keeps percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.37.0"
                (installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents136 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.37.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.37.0, Forma 0.13.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0130
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.37.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.37.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))


/// The Rehearsal 3 bootstrap manifest moved to the 1.37.1 selections.
let private kickoffComponents1371 =
    kickoffComponents136.Replace("""{"id":"forma","version":"0.13.0"}""", """{"id":"forma","version":"0.13.1"}""")

let private FormaAsset0131 =
    "https://github.com/kemiller2002/forma/releases/download/v0.13.1/echelon-foundry-design-system-0.13.1.tgz"

/// echelon-current 1.37.1 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#110, sha256
/// 98220b45...): the approved 1.37.1 with only Forma 0.13.0 -> 0.13.1 (a
/// patch release: below 24em the record header's type label no longer
/// collapses onto the title, forma#179). Forma is a REG-RU-007 declared
/// component, so the set needs the Conditor release that qualifies 0.13.1.
/// OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent1371 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.37.1-linux-x64.json")

let runKickoffSet1371 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.37.1 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1371

        check "the vendored echelon-current 1.37.1 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "98220b45709ad15edc5be2b820598eb8fc9e498a2cfa9af696f2a83fa5f944fd")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.37.1 selects Forma 0.13.1, and keeps Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0, Ordo 1.20.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "0.13.1"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.37.1 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1371 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.37.1: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            let publishes version tag assetName sha256 (c: Workstation.ProfileComponent) =
                c.Version = version
                && c.Tag = tag
                && c.Assets
                   |> Map.tryFind "linux-x64"
                   |> Option.exists (fun asset -> asset.Name = assetName && asset.Sha256 = sha256)

            check "the workstation keeps Dokimos 0.11.1 from 1.37.1 with the published linux-x64 asset digest"
                (installed "dokimos"
                 |> Option.exists (
                     publishes "0.11.1" "dokimos-v0.11.1" "dokimos-linux-x64.tar.gz"
                         "31578ce40622823c323cd2d9699aebd08c98503c59122d61b4bc98e6f06dc337"
                 ))

            check "the workstation keeps Praxis 3.25.0 from 1.37.1 with the published linux-x64 asset digest"
                (installed "praxis"
                 |> Option.exists (
                     publishes "3.25.0" "v3.25.0" "praxis-linux-x64.tar.gz"
                         "98e2ecaccac3f0502d755569bf2dddef852947b43a7989c570fcfff25f82d0c8"
                 ))

            check "the workstation keeps percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.37.1"
                (installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1371 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.37.1: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.37.1, Forma 0.13.1 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0131
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.37.1, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.37.1 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))


/// The Rehearsal 3 bootstrap manifest moved to the 1.37.2 selections.
let private kickoffComponents1372 =
    kickoffComponents136.Replace("""{"id":"forma","version":"0.13.0"}""", """{"id":"forma","version":"0.14.0"}""")

let private FormaAsset0140 =
    "https://github.com/kemiller2002/forma/releases/download/v0.14.0/echelon-foundry-design-system-0.14.0.tgz"

/// echelon-current 1.37.2 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#111, sha256
/// 3902cb89...): the approved 1.37.1 with only Forma 0.13.1 -> 0.14.0 (a
/// minor release, AIS-001, forma#181: application identity, a pre-runtime
/// start-up screen and pending actions, all additive). Forma is a REG-RU-007
/// declared component, so the set needs the Conditor release that qualifies
/// 0.14.0.
/// OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent1372 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.37.2-linux-x64.json")

let runKickoffSet1372 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.37.2 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1372

        check "the vendored echelon-current 1.37.2 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "3902cb89380f0a63e6987607bb5a69a7309b69e4dfaf2792ef1614d371937d86")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let selected systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)
            |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.37.2 selects Forma 0.14.0, and keeps Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0, Ordo 1.20.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "0.14.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.37.2 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1372 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.37.2: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            let publishes version tag assetName sha256 (c: Workstation.ProfileComponent) =
                c.Version = version
                && c.Tag = tag
                && c.Assets
                   |> Map.tryFind "linux-x64"
                   |> Option.exists (fun asset -> asset.Name = assetName && asset.Sha256 = sha256)

            check "the workstation keeps Dokimos 0.11.1 from 1.37.2 with the published linux-x64 asset digest"
                (installed "dokimos"
                 |> Option.exists (
                     publishes "0.11.1" "dokimos-v0.11.1" "dokimos-linux-x64.tar.gz"
                         "31578ce40622823c323cd2d9699aebd08c98503c59122d61b4bc98e6f06dc337"
                 ))

            check "the workstation keeps Praxis 3.25.0 from 1.37.2 with the published linux-x64 asset digest"
                (installed "praxis"
                 |> Option.exists (
                     publishes "3.25.0" "v3.25.0" "praxis-linux-x64.tar.gz"
                         "98e2ecaccac3f0502d755569bf2dddef852947b43a7989c570fcfff25f82d0c8"
                 ))

            check "the workstation keeps percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.37.2"
                (installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1372 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.37.2: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.37.2, Forma 0.14.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset0140
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.37.2, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.37.2 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

/// The Rehearsal 3 bootstrap manifest moved to the 1.38.0 selections: Forma
/// 1.0.1 and, as an Echelon application, the Echelon theme 1.0.0.
let private kickoffComponents1380 =
    kickoffComponents136.Replace(
        """{"id":"forma","version":"0.13.0"}""",
        """{"id":"forma","version":"1.0.1"},{"id":"echelon-theme","version":"1.0.0"}"""
    )

let private FormaAsset101 =
    "https://github.com/kemiller2002/forma/releases/download/v1.0.1/echelon-foundry-design-system-1.0.1.tgz"

let private EchelonThemeAsset100 =
    "https://github.com/kemiller2002/echelon-design-system/releases/download/v1.0.0/echelon-foundry-echelon-theme-1.0.0.tgz"

/// echelon-current 1.38.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#112, sha256
/// b92b3be8...): the approved 1.37.2 with Forma 0.14.0 -> 1.0.1 (the 1.0
/// major break: brand-neutral, ef- -> forma-, EDS-ADR-002, FORMA-NS-001) and
/// the new optional Echelon theme 1.0.0. Forma and the theme are REG-RU-007
/// declared components, so the set needs the Conditor release that qualifies
/// them. OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent1380 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.38.0-linux-x64.json")

let runKickoffSet1380 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.38.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1380

        check "the vendored echelon-current 1.38.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "b92b3be81d45ffb75d04b468e7402ec16c0c5e7da03ca659c3dddf9056750fa2")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.38.0 selects Forma 1.0.1 and the Echelon theme 1.0.0, and keeps Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0, Ordo 1.20.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.0.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.38.0 selects the Echelon theme as an optional web-package project binding"
            (entry "echelon-theme"
             |> Option.exists (fun c ->
                 c.GetProperty("role").GetString() = "project-binding"
                 && c.GetProperty("distributionClass").GetString() = "web-package"
                 && not (c.GetProperty("required").GetBoolean())))

        check "1.38.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1380 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.38.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation keeps Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.38.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.25.0" && c.Tag = "v3.25.0")
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.11.1" && c.Tag = "dokimos-v0.11.1")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1380 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.38.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.38.0, Forma 1.0.1, the Echelon theme 1.0.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset101
                     && dependencies |> Map.tryFind "@echelon-foundry/echelon-theme" = Some EchelonThemeAsset100
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.38.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.38.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 4
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier))

                check "under 1.38.0 the kickoff page uses Forma 1.x markup branded by the Echelon theme"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/kernel/index.html"
                     |> Option.exists (fun text ->
                         text.Contains "<html lang=\"en\" data-forma-brand=\"echelon\">"
                         && text.Contains "<forma-button>"
                         && text.Contains "@echelon-foundry/echelon-theme/dist/echelon.css"
                         && not (text.Contains "<ef-button>"))))

/// The Rehearsal 3 bootstrap manifest moved to the 1.39.0 selections: the
/// Echelon theme 1.1.0.
let private kickoffComponents1390 =
    kickoffComponents1380.Replace("""{"id":"echelon-theme","version":"1.0.0"}""", """{"id":"echelon-theme","version":"1.1.0"}""")

let private EchelonThemeAsset110 =
    "https://github.com/kemiller2002/echelon-design-system/releases/download/v1.1.0/echelon-foundry-echelon-theme-1.1.0.tgz"

/// echelon-current 1.39.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#113, sha256
/// b6510138...): the approved 1.38.0 with only the optional Echelon theme
/// 1.0.0 -> 1.1.0 (the application layer and self-hosted fonts, additive).
/// The theme is a REG-RU-007 declared component, so the set needs the
/// Conditor release that qualifies 1.1.0. OD-INDY-8 approves it only after this Conditor qualification
/// (DF-CON-2026-A007).
let private echelonCurrent1390 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.39.0-linux-x64.json")

let runKickoffSet1390 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.39.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1390

        check "the vendored echelon-current 1.39.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "b6510138864cb3c42ee79542b8bd3995150ce4b4ef7a19cb6d831fcdcdaf1cfe")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.39.0 selects the Echelon theme 1.1.0, and keeps Forma 1.0.1, Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0, Ordo 1.20.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.1.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.39.0 selects the Echelon theme as an optional web-package project binding"
            (entry "echelon-theme"
             |> Option.exists (fun c ->
                 c.GetProperty("role").GetString() = "project-binding"
                 && c.GetProperty("distributionClass").GetString() = "web-package"
                 && not (c.GetProperty("required").GetBoolean())))

        check "1.39.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1390 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.39.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation keeps Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.39.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.25.0" && c.Tag = "v3.25.0")
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.11.1" && c.Tag = "dokimos-v0.11.1")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1390 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.39.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.39.0, Forma 1.0.1, the Echelon theme 1.1.0 and Folio 0.4.1 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset101
                     && dependencies |> Map.tryFind "@echelon-foundry/echelon-theme" = Some EchelonThemeAsset110
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset041)

                check "under 1.39.0, Limen 0.9.1 keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.1")

                check "under 1.39.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 4
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier))

                check "under 1.39.0 the kickoff page uses Forma 1.x markup branded by the Echelon theme"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/kernel/index.html"
                     |> Option.exists (fun text ->
                         text.Contains "<html lang=\"en\" data-forma-brand=\"echelon\">"
                         && text.Contains "<forma-button>"
                         && text.Contains "@echelon-foundry/echelon-theme/dist/echelon.css"
                         && text.Contains "@echelon-foundry/echelon-theme/dist/echelon-fonts.css"
                         && text.Contains "@echelon-foundry/echelon-theme/dist/echelon-app.css"
                         && not (text.Contains "<ef-button>"))))

/// The Rehearsal 3 bootstrap manifest moved to the 1.40.0 selections: Aegis
/// 2.0.0.
let private kickoffComponents1400 =
    kickoffComponents1390.Replace("""{"id":"aegis","version":"1.0.0"}""", """{"id":"aegis","version":"2.0.0"}""")

/// echelon-current 1.40.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#115, sha256
/// 2469c310...): the approved 1.39.0 with only Aegis 1.0.0 -> 2.0.0 (a major
/// NuGet release from nuget.org; license MIT -> PolyForm Noncommercial 1.0.0).
/// Aegis is a REG-RU-007 declared component, so the set needs the Conditor
/// release that qualifies 2.0.0 before it can be approved.
let private echelonCurrent1400 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.40.0-linux-x64.json")

let runKickoffSet1400 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.40.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1400

        check "the vendored echelon-current 1.40.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "2469c310c72b9e0bdade0eb4a7b491c4a987382109d58725e7c5631c98524253")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "aegis"; "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.40.0 selects Aegis 2.0.0, and keeps the Echelon theme 1.1.0, Forma 1.0.1, Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0, Ordo 1.20.0, Arca 0.7.0, Limen 0.9.1, Folio 0.4.1 and limen-fsharp 0.9.0"
            (selections = [ Some "2.0.0"; Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.1.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.40.0 selects Aegis 2.0.0 as a required nuget.org project binding"
            (entry "aegis"
             |> Option.exists (fun c ->
                 c.GetProperty("role").GetString() = "project-binding"
                 && c.GetProperty("distributionClass").GetString() = "nuget-library"
                 && c.GetProperty("required").GetBoolean()
                 && c.GetProperty("distribution").GetProperty("package").GetString() = "EchelonFoundry.Aegis.Core"))

        check "Conditor qualifies Aegis 2.0.0 and keeps 1.0.0 qualified as its upgrade source"
            (Registry.qualifiedVersions "aegis"
             |> Option.exists (fun versions -> Set.isSubset (Set.ofList [ "1.0.0"; "2.0.0" ]) versions))

        check "1.40.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1400 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.40.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation keeps Praxis 3.25.0, Dokimos 0.11.1, percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.40.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.25.0" && c.Tag = "v3.25.0")
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.11.1" && c.Tag = "dokimos-v0.11.1")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

            check "the workstation installs no native tool for Aegis, a NuGet library"
                (installed "aegis" |> Option.isNone)

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1400 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.40.0: {joined errors}" false
            | Ok plan ->
                check "under 1.40.0 the kickoff engine project references Aegis 2.0.0"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/engine/App.Engine.fsproj"
                     |> Option.exists (fun text ->
                         text.Contains "<PackageReference Include=\"EchelonFoundry.Aegis.Core\" Version=\"2.0.0\" />"
                         && not (text.Contains "Version=\"1.0.0\""))))

/// The kickoff manifest moved to the 1.41.0 selections: Aegis 2.0.1.
let private kickoffComponents1410 =
    kickoffComponents1400.Replace("""{"id":"aegis","version":"2.0.0"}""", """{"id":"aegis","version":"2.0.1"}""")

/// echelon-current 1.41.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (sha256 daa69508...): the approved
/// 1.40.0 with only Aegis 2.0.0 -> 2.0.1, a patch with no source change that
/// lowers the declared FSharp.Core floor from 11.0.101 to 10.1.400, so a
/// project on the .NET 10 SDK restores it.
let private echelonCurrent1410 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.41.0-linux-x64.json")

let runKickoffSet1410 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.41.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1410

        check "the vendored echelon-current 1.41.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "daa69508d7509ee422023e12f213eebbd4842f5f6968f2f27890c5244b53050b")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "aegis"; "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.41.0 selects Aegis 2.0.1 and keeps every other selection of 1.40.0"
            (selections = [ Some "2.0.1"; Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.1.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.41.0 selects Aegis 2.0.1 from nuget.org at its re-hashed package digest"
            (entry "aegis"
             |> Option.exists (fun c ->
                 c.GetProperty("role").GetString() = "project-binding"
                 && c.GetProperty("distributionClass").GetString() = "nuget-library"
                 && c.GetProperty("required").GetBoolean()
                 && c.GetProperty("artifacts").EnumerateArray()
                    |> Seq.exists (fun a -> a.GetProperty("sha256").GetString() = "f578f3426d2b9863edadb139ab0430dc51ca4e8c3d2b980fbbe88d5f3613fb56")))

        check "Conditor qualifies Aegis 2.0.1 and keeps 1.0.0 and 2.0.0 qualified as its upgrade sources"
            (Registry.qualifiedVersions "aegis"
             |> Option.exists (Set.isSubset (Set.ofList [ "1.0.0"; "2.0.0"; "2.0.1" ])))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1410 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.41.0: {joined errors}" false
            | Ok plan ->
                check "under 1.41.0 the kickoff engine project references Aegis 2.0.1"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/engine/App.Engine.fsproj"
                     |> Option.exists (fun text ->
                         text.Contains "<PackageReference Include=\"EchelonFoundry.Aegis.Core\" Version=\"2.0.1\" />"
                         && not (text.Contains "Version=\"2.0.0\""))))

/// The kickoff manifest moved to the 1.42.0 selections: Aegis 2.0.2.
let private kickoffComponents1420 =
    kickoffComponents1410.Replace("""{"id":"aegis","version":"2.0.1"}""", """{"id":"aegis","version":"2.0.2"}""")

/// echelon-current 1.42.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (sha256 6be3bc97...): the approved
/// 1.41.0 with only Aegis 2.0.1 -> 2.0.2, whose detached capture makes no
/// blocking wait, so a single-threaded WebAssembly host never freezes.
let private echelonCurrent1420 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.42.0-linux-x64.json")

let runKickoffSet1420 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.42.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1420

        check "the vendored echelon-current 1.42.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "6be3bc97fbdd314abc4c712c2b1b47c1a18487995d9e1b9db445b4d141a8ee8a")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "aegis"; "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.42.0 selects Aegis 2.0.2 and keeps every other selection of 1.41.0"
            (selections = [ Some "2.0.2"; Some "3.25.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.1.0"; Some "0.7.0"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.42.0 selects Aegis 2.0.2 from nuget.org at its re-hashed package digest"
            (entry "aegis"
             |> Option.exists (fun c ->
                 c.GetProperty("artifacts").EnumerateArray()
                 |> Seq.exists (fun a -> a.GetProperty("sha256").GetString() = "56342207b7db3384f970c3953a64cfd25db859b0419c5e00382a85841126da4e")))

        check "Conditor qualifies Aegis 2.0.2 and keeps 1.0.0, 2.0.0 and 2.0.1 qualified as its upgrade sources"
            (Registry.qualifiedVersions "aegis" = Some(Set.ofList [ "1.0.0"; "2.0.0"; "2.0.1"; "2.0.2" ]))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1420 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.42.0: {joined errors}" false
            | Ok plan ->
                check "under 1.42.0 the kickoff engine project references Aegis 2.0.2"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/engine/App.Engine.fsproj"
                     |> Option.exists (fun text ->
                         text.Contains "<PackageReference Include=\"EchelonFoundry.Aegis.Core\" Version=\"2.0.2\" />"
                         && not (text.Contains "Version=\"2.0.1\""))))

/// The kickoff manifest moved to the 1.43.0 selections: Praxis 3.26.0.
let private kickoffComponents1430 =
    kickoffComponents1420.Replace("""{"id":"praxis","version":"3.25.0"}""", """{"id":"praxis","version":"3.26.0"}""")

/// echelon-current 1.43.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (sha256 4851c24d...): the approved
/// 1.42.0 with only Praxis 3.25.0 -> 3.26.0 (web and hub pages on Forma 1.0.1
/// and the Echelon theme 1.1.0; foundations verify recognises forma- markup)
/// and Arca 0.7.0 -> 0.7.1 (rebuilt against Aegis 2.0.2, public API
/// unchanged). Arca has no Conditor descriptor; Conditor installs it from the
/// release-asset NuGet feed on Registry authority.
let private echelonCurrent1430 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.43.0-linux-x64.json")

let runKickoffSet1430 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.43.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1430

        check "the vendored echelon-current 1.43.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "4851c24d52cf3a7ef6dd2ccec26ef7a97c769dd06076b51dfede387c5a8cf8c9")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let selections =
            [ "aegis"; "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp" ]
            |> List.map selected

        check "1.43.0 selects Praxis 3.26.0 and Arca 0.7.1 and keeps every other selection of 1.42.0"
            (selections = [ Some "2.0.2"; Some "3.26.0"; Some "0.11.1"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.1.0"; Some "0.7.1"; Some "0.9.1"; Some "0.4.1"; Some "0.9.0" ])

        check "1.43.0 selects the three Arca 0.7.1 packages at their release-asset digests"
            (entry "arca"
             |> Option.exists (fun c ->
                 let digests =
                     c.GetProperty("artifacts").EnumerateArray()
                     |> Seq.map (fun a -> a.GetProperty("name").GetString(), a.GetProperty("sha256").GetString())
                     |> Map.ofSeq

                 c.GetProperty("distributionClass").GetString() = "nuget-library"
                 && digests |> Map.tryFind "EchelonFoundry.Arca.Core.0.7.1.nupkg" = Some "25f88d29d38b33cb46f50478e73db76906dc9e7cf7fbf74233efb2e6f24ce81b"
                 && digests |> Map.tryFind "EchelonFoundry.Arca.GitHub.0.7.1.nupkg" = Some "3cfbff0479925a76f449b97af933a8fe75d8a815c86ec44e818ac1d3732efb6f"
                 && digests |> Map.tryFind "EchelonFoundry.Arca.Limen.0.7.1.nupkg" = Some "9253b88c80f350e3f87ca7585c95211489ea8af6029a25b2bf04e0a47bc2bdbf"))

        check "Conditor qualifies Praxis 3.26.0 and keeps 3.25.0 qualified as its upgrade source"
            (Registry.qualifiedVersions "praxis"
             |> Option.exists (Set.isSubset (Set.ofList [ "3.25.0"; "3.26.0" ])))

        check "1.43.0 records the verified-completion-attested pairing as enabled"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c -> c.GetProperty("id").GetString() = "verified-completion-attested" && c.GetProperty("state").GetString() = "enabled"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1430 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.43.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs Praxis 3.26.0 from 1.43.0 with the published linux-x64 asset digest"
                (installed "praxis"
                 |> Option.exists (fun c ->
                     c.Version = "3.26.0"
                     && c.Tag = "v3.26.0"
                     && c.Assets
                        |> Map.tryFind "linux-x64"
                        |> Option.exists (fun asset ->
                            asset.Name = "praxis-linux-x64.tar.gz"
                            && asset.Sha256 = "d417b99188d56d4d47eb672154fc53de7a0e7e53df2180c7fc1de3f5bece7fdb")))

            check "the workstation keeps Dokimos 0.11.1, percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.43.0"
                (installed "dokimos" |> Option.exists (fun c -> c.Version = "0.11.1" && c.Tag = "dokimos-v0.11.1")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

            check "the workstation installs no native tool for Arca, a NuGet library"
                (installed "arca" |> Option.isNone)

        check "the 1.43.0 kickoff manifest declares Praxis 3.26.0 and no other Praxis version"
            (kickoffComponents1430.Contains """{"id":"praxis","version":"3.26.0"}"""
             && not (kickoffComponents1430.Contains """{"id":"praxis","version":"3.25.0"}"""))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1430 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.43.0: {joined errors}" false
            | Ok plan ->
                check "under 1.43.0 the kickoff engine project keeps Aegis 2.0.2"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/engine/App.Engine.fsproj"
                     |> Option.exists (fun text -> text.Contains "<PackageReference Include=\"EchelonFoundry.Aegis.Core\" Version=\"2.0.2\" />")))

/// The kickoff manifest moved to the 1.44.0 selections: limen-fsharp 0.9.1.
let private kickoffComponents1440 =
    kickoffComponents1430.Replace("""{"id":"limen-fsharp","version":"0.9.0"}""", """{"id":"limen-fsharp","version":"0.9.1"}""")

/// echelon-current 1.44.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the approved cut (echelon-registry branch
/// claude/echelon-current-1.44.0 at 2a04204, channels/echelon-current/linux-x64.json,
/// sha256 80854f52...; set record sets/echelon-current/1.44.0.json sha256
/// 26863788...): the approved 1.43.0 with only Fides 0.2.0 -> 0.3.0 (a
/// release-asset NuGet library), Dokimos 0.11.1 -> 0.12.0 and Strata 0.1.1 ->
/// 0.1.2 (native tools the workstation installs) and limen-fsharp 0.9.0 ->
/// 0.9.1 (the release-asset NuGet feed that carries EchelonFoundry.Limen.Routing).
/// None of the four has a Conditor component descriptor, so no descriptor
/// qualifies a version here: Conditor installs them on Registry authority.
let private echelonCurrent1440 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.44.0-linux-x64.json")

let runKickoffSet1440 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.44.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1440

        check "the vendored echelon-current 1.44.0 set is the Registry tools' resolution of the approved cut"
            (sha256Hex set = "80854f5294ccf80c9b3607051e20b4e853c56510f5ff52046468ea3bac27d34a")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let digests systemId =
            entry systemId
            |> Option.map (fun c ->
                c.GetProperty("artifacts").EnumerateArray()
                |> Seq.map (fun a ->
                    let text (name: string) = a.GetProperty(name).GetString() |> Option.ofObj |> Option.defaultValue ""
                    text "name", text "sha256")
                |> Map.ofSeq)
            |> Option.defaultValue Map.empty

        let selections =
            [ "aegis"; "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp"; "fides"; "strata" ]
            |> List.map selected

        check "1.44.0 selects Dokimos 0.12.0, limen-fsharp 0.9.1, Fides 0.3.0 and Strata 0.1.2 and keeps every other selection of 1.43.0"
            (selections = [ Some "2.0.2"; Some "3.26.0"; Some "0.12.0"; Some "0.4.0"; Some "1.20.0"; Some "1.0.1"; Some "1.1.0"; Some "0.7.1"; Some "0.9.1"; Some "0.4.1"; Some "0.9.1"; Some "0.3.0"; Some "0.1.2" ])

        check "1.44.0 selects the four limen-fsharp 0.9.1 packages at their release-asset digests"
            (entry "limen-fsharp" |> Option.exists (fun c -> c.GetProperty("distributionClass").GetString() = "nuget-library")
             && (let d = digests "limen-fsharp"
                 d |> Map.tryFind "EchelonFoundry.Limen.Contract.0.9.1.nupkg" = Some "4d30d6e563b57163ff53a85a56537b924bbe757ae9b4e5ee36487d70613a73d2"
                 && d |> Map.tryFind "EchelonFoundry.Limen.Guest.0.9.1.nupkg" = Some "58c3b32abc4ff8b0944c5c447ae74f0f971ec2885374dd5f8482acc4fa26993f"
                 && d |> Map.tryFind "EchelonFoundry.Limen.Routing.0.9.1.nupkg" = Some "3aea16f67b43ef5edc2b7b55fea7b20f247d19d19ac5077064625b974ffb84ec"
                 && d |> Map.tryFind "EchelonFoundry.Limen.Store.0.9.1.nupkg" = Some "816845b7aaf8578247e24fe92d6d02d500fa7ce762661fa5d8dffce949c1e696"))

        check "1.44.0 selects the four Fides 0.3.0 packages at their release-asset digests"
            (entry "fides" |> Option.exists (fun c -> c.GetProperty("distributionClass").GetString() = "nuget-library")
             && (let d = digests "fides"
                 d |> Map.tryFind "EchelonFoundry.Fides.0.3.0.nupkg" = Some "7fd9ccc9e322b1037872328921898a4a6951c2ef160954eccdd0d3638f51e945"
                 && d |> Map.tryFind "EchelonFoundry.Fides.Arca.0.3.0.nupkg" = Some "72383596a71dd95e11ac5ae24db462c887f94ad14bda9d10e181a93452f86181"
                 && d |> Map.tryFind "EchelonFoundry.Fides.Client.0.3.0.nupkg" = Some "a057e209304a8e1af344f01a83f4cbb47140de906eccac7499bf37385a2bb75c"
                 && d |> Map.tryFind "EchelonFoundry.Fides.Hosting.0.3.0.nupkg" = Some "395fca1f9ecdd36db3931f3ceed39cb66ef3bae838e4cf8cad23dc9b63238a7f"))

        check "none of the four systems 1.44.0 moves has a Conditor component descriptor"
            ([ "fides"; "dokimos"; "strata"; "limen-fsharp" ] |> List.forall (fun id -> Registry.tryFind id |> Option.isNone))

        check "1.44.0 records the verified-completion-attested pairing as enabled, with Dokimos 0.12.0"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c ->
                 c.GetProperty("id").GetString() = "verified-completion-attested"
                 && c.GetProperty("state").GetString() = "enabled"
                 && c.GetProperty("requires").GetProperty("selected").GetString() = "0.12.0"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1440 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.44.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            check "the workstation installs Dokimos 0.12.0 and Strata 0.1.2 from 1.44.0 with their published linux-x64 asset digests"
                (installed "dokimos"
                 |> Option.exists (fun c ->
                     c.Version = "0.12.0"
                     && c.Tag = "dokimos-v0.12.0"
                     && c.Assets |> Map.tryFind "linux-x64" |> Option.exists (fun asset -> Some asset.Sha256 = (digests "dokimos" |> Map.tryFind asset.Name)))
                 && installed "strata"
                    |> Option.exists (fun c ->
                        c.Version = "0.1.2"
                        && c.Tag = "v0.1.2"
                        && c.Assets |> Map.tryFind "linux-x64" |> Option.exists (fun asset -> Some asset.Sha256 = (digests "strata" |> Map.tryFind asset.Name))))

            check "the workstation keeps Praxis 3.26.0, percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.43.0"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.26.0" && c.Tag = "v3.26.0")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

            check "the workstation installs no native tool for Fides or limen-fsharp, NuGet libraries"
                (installed "fides" |> Option.isNone && installed "limen-fsharp" |> Option.isNone)

        check "the 1.44.0 kickoff manifest declares limen-fsharp 0.9.1 and no other limen-fsharp version"
            (kickoffComponents1440.Contains """{"id":"limen-fsharp","version":"0.9.1"}"""
             && not (kickoffComponents1440.Contains """{"id":"limen-fsharp","version":"0.9.0"}"""))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1440 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.44.0: {joined errors}" false
            | Ok plan ->
                check "under 1.44.0 the kickoff engine project references Limen.Routing 0.9.1 and keeps Aegis 2.0.2"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/engine/App.Engine.fsproj"
                     |> Option.exists (fun text ->
                         text.Contains "<PackageReference Include=\"EchelonFoundry.Limen.Routing\" Version=\"0.9.1\" />"
                         && text.Contains "<PackageReference Include=\"EchelonFoundry.Aegis.Core\" Version=\"2.0.2\" />"
                         && not (text.Contains "Version=\"0.9.0\""))))

/// The kickoff manifest moved to the 1.45.0 selections: Praxis 3.27.1, Forma
/// 1.3.1, the Echelon theme 1.1.3 and Folio 0.4.3.
let private kickoffComponents1450 =
    kickoffComponents1440
        .Replace("""{"id":"praxis","version":"3.26.0"}""", """{"id":"praxis","version":"3.27.1"}""")
        .Replace("""{"id":"forma","version":"1.0.1"}""", """{"id":"forma","version":"1.3.1"}""")
        .Replace("""{"id":"echelon-theme","version":"1.1.0"}""", """{"id":"echelon-theme","version":"1.1.3"}""")
        .Replace("""{"id":"folio","version":"0.4.1"}""", """{"id":"folio","version":"0.4.3"}""")

let private FormaAsset131 =
    "https://github.com/kemiller2002/forma/releases/download/v1.3.1/echelon-foundry-design-system-1.3.1.tgz"

let private EchelonThemeAsset113 =
    "https://github.com/kemiller2002/echelon-design-system/releases/download/v1.1.3/echelon-foundry-echelon-theme-1.1.3.tgz"

let private FolioAsset043 =
    "https://github.com/kemiller2002/folio/releases/download/v0.4.3/echelon-foundry-print-components-0.4.3.tgz"

/// echelon-current 1.45.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the cut the owner approved on 2026-12-08
/// (echelon-registry#139, branch claude/echelon-current-1.45.0 at 5ac3eba,
/// channels/echelon-current/linux-x64.json, sha256 46a15f48...; set record
/// sets/echelon-current/1.45.0.json sha256 3d1ec8ca...): the approved 1.44.0
/// with only Praxis 3.26.0 -> 3.27.1 (init's starter workflow groups main per
/// ref, so a fresh repository passes CIP-001), Dokimos 0.12.0 -> 0.13.0 (a
/// native tool without a Conditor descriptor), and Forma 1.0.1 -> 1.3.1, Folio
/// 0.4.1 -> 0.4.3 and the Echelon theme 1.1.0 -> 1.1.3 (release-asset web
/// packages Conditor 0.10.33 qualified). Praxis, Forma, Folio and the theme
/// are REG-RU-007 declared components, so the set needs the Conditor release
/// that qualifies Praxis 3.27.1.
let private echelonCurrent1450 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.45.0-linux-x64.json")

let runKickoffSet1450 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.45.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1450

        check "the vendored echelon-current 1.45.0 set is the Registry tools' resolution of the approved cut"
            (sha256Hex set = "46a15f4826c90cf390433c1ad07f909ec7647a399d9ccb125ed8c7c9517998c8")

        use document = JsonDocument.Parse set
        let root = document.RootElement

        let entry systemId =
            root.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = systemId)

        let selected systemId =
            entry systemId |> Option.map (fun c -> c.GetProperty("version").GetString())

        let digests systemId =
            entry systemId
            |> Option.map (fun c ->
                c.GetProperty("artifacts").EnumerateArray()
                |> Seq.map (fun a ->
                    let text (name: string) = a.GetProperty(name).GetString() |> Option.ofObj |> Option.defaultValue ""
                    text "name", text "sha256")
                |> Map.ofSeq)
            |> Option.defaultValue Map.empty

        let selections =
            [ "aegis"; "praxis"; "dokimos"; "percepta-semantic"; "ordo"; "forma"; "echelon-theme"; "arca"; "limen"; "folio"; "limen-fsharp"; "fides"; "strata" ]
            |> List.map selected

        check "1.45.0 selects Praxis 3.27.1, Dokimos 0.13.0, Forma 1.3.1, the Echelon theme 1.1.3 and Folio 0.4.3 and keeps every other selection of 1.44.0"
            (selections = [ Some "2.0.2"; Some "3.27.1"; Some "0.13.0"; Some "0.4.0"; Some "1.20.0"; Some "1.3.1"; Some "1.1.3"; Some "0.7.1"; Some "0.9.1"; Some "0.4.3"; Some "0.9.1"; Some "0.3.0"; Some "0.1.2" ])

        check "1.45.0 selects the Praxis 3.27.1 linux-x64 bundle and release record that the release's checksums name"
            (entry "praxis" |> Option.exists (fun c -> c.GetProperty("tag").GetString() = "v3.27.1" && c.GetProperty("commit").GetString() = "51a5e3e4f90f73b7801e0851a9f987e1a72469ef")
             && (let d = digests "praxis"
                 d |> Map.tryFind "praxis-linux-x64.tar.gz" = Some "3339295e285c865920cf7153d838ef5a518e1605c68cb7dcfee5a85287712384"
                 && d |> Map.tryFind "native-checksums.txt" = Some "fac6c05cffa1631fd04c38f7a1f23b39a97535c6bc578fde32b41ccb29340493"))

        check "1.45.0 selects Forma 1.3.1, the Echelon theme 1.1.3 and Folio 0.4.3 at the release-asset digests Conditor 0.10.33 qualified"
            (digests "forma" |> Map.tryFind "echelon-foundry-design-system-1.3.1.tgz" = Some "18ca14fbb08d9fe09c233adbf2e712ecf05ea11a6a06418cd6ea37fb4ea27c04"
             && digests "echelon-theme" |> Map.tryFind "echelon-foundry-echelon-theme-1.1.3.tgz" = Some "997e4154c1560ea26153116ff99fd20519842714d7daecec2d4a494d5c1a0a00"
             && digests "folio" |> Map.tryFind "echelon-foundry-print-components-0.4.3.tgz" = Some "e5a30bce399602bc9b7f3d8f9940bf7297f9b7ddbbca09825f35bc3aad279518")

        check "Conditor qualifies every 1.45.0 selection that has a component descriptor at exactly the selected version"
            ([ "praxis", "3.27.1"; "forma", "1.3.1"; "echelon-theme", "1.1.3"; "folio", "0.4.3" ]
             |> List.forall (fun (id, version) -> Registry.qualifiedVersions id |> Option.exists (Set.contains version)))

        check "Dokimos, which 1.45.0 also moves, has no Conditor component descriptor"
            (Registry.tryFind "dokimos" |> Option.isNone)

        check "1.45.0 records the verified-completion-attested pairing as enabled, with Praxis 3.27.1 and Dokimos 0.13.0"
            (root.GetProperty("capabilities").EnumerateArray()
             |> Seq.exists (fun c ->
                 c.GetProperty("id").GetString() = "verified-completion-attested"
                 && c.GetProperty("state").GetString() = "enabled"
                 && c.GetProperty("host").GetProperty("selected").GetString() = "3.27.1"
                 && c.GetProperty("requires").GetProperty("selected").GetString() = "0.13.0"))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1450 (sha256Hex set) with
        | Error error -> check $"the workstation loads echelon-current 1.45.0: {error}" false
        | Ok profile ->
            let installed id = profile.Components |> List.tryFind (fun c -> c.Id = id)

            let publishedAsset systemId (c: Workstation.ProfileComponent) =
                c.Assets |> Map.tryFind "linux-x64" |> Option.exists (fun asset -> Some asset.Sha256 = (digests systemId |> Map.tryFind asset.Name))

            check "the workstation installs Praxis 3.27.1 and Dokimos 0.13.0 from 1.45.0 with their published linux-x64 asset digests"
                (installed "praxis" |> Option.exists (fun c -> c.Version = "3.27.1" && c.Tag = "v3.27.1" && publishedAsset "praxis" c)
                 && installed "dokimos" |> Option.exists (fun c -> c.Version = "0.13.0" && c.Tag = "dokimos-v0.13.0" && publishedAsset "dokimos" c))

            check "the workstation keeps Strata 0.1.2, percepta-semantic 0.4.0 and Ordo 1.20.0 from 1.44.0"
                (installed "strata" |> Option.exists (fun c -> c.Version = "0.1.2" && c.Tag = "v0.1.2")
                 && installed "percepta-semantic" |> Option.exists (fun c -> c.Version = "0.4.0" && c.Tag = "percepta-semantic-v0.4.0")
                 && installed "ordo" |> Option.exists (fun c -> c.Version = "1.20.0" && c.Tag = "v1.20.0"))

            check "the workstation installs no native tool for Forma, Folio or the Echelon theme, web packages"
                (installed "forma" |> Option.isNone && installed "folio" |> Option.isNone && installed "echelon-theme" |> Option.isNone)

        check "the 1.45.0 kickoff manifest declares Praxis 3.27.1, Forma 1.3.1, the Echelon theme 1.1.3 and Folio 0.4.3 and none of their 1.44.0 versions"
            (kickoffComponents1450.Contains """{"id":"praxis","version":"3.27.1"}"""
             && kickoffComponents1450.Contains """{"id":"forma","version":"1.3.1"}"""
             && kickoffComponents1450.Contains """{"id":"echelon-theme","version":"1.1.3"}"""
             && kickoffComponents1450.Contains """{"id":"folio","version":"0.4.3"}"""
             && [ "praxis", "3.26.0"; "forma", "1.0.1"; "echelon-theme", "1.1.0"; "folio", "0.4.1" ]
                |> List.forall (fun (id, version) -> not (kickoffComponents1450.Contains $"{{\"id\":\"{id}\",\"version\":\"{version}\"}}")))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1450 with
            | Error errors -> check $"the kickoff manifest plans under echelon-current 1.45.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: under 1.45.0, Forma 1.3.1, the Echelon theme 1.1.3 and Folio 0.4.3 are pinned to their Registry release assets"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset131
                     && dependencies |> Map.tryFind "@echelon-foundry/echelon-theme" = Some EchelonThemeAsset113
                     && dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset043)

                check "under 1.45.0 the kickoff scaffold keeps the SD-1 pins its Registry distributions declare"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 4
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier))

                check "under 1.45.0 the kickoff page uses Forma 1.x markup branded by the Echelon theme"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/kernel/index.html"
                     |> Option.exists (fun text ->
                         text.Contains "<html lang=\"en\" data-forma-brand=\"echelon\">"
                         && text.Contains "<forma-button>"
                         && text.Contains "@echelon-foundry/echelon-theme/dist/echelon-app.css"
                         && not (text.Contains "<ef-button>")))

                check "under 1.45.0 the kickoff engine project keeps Limen.Routing 0.9.1 and Aegis 2.0.2"
                    (scaffoldFiles plan
                     |> Map.tryFind "src/engine/App.Engine.fsproj"
                     |> Option.exists (fun text ->
                         text.Contains "<PackageReference Include=\"EchelonFoundry.Limen.Routing\" Version=\"0.9.1\" />"
                         && text.Contains "<PackageReference Include=\"EchelonFoundry.Aegis.Core\" Version=\"2.0.2\" />")))

/// echelon-current 1.46.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve for the proposed cut (echelon-registry#141, branch
/// claude/ecstatic-ritchie-r9uuxq at 52c3612,
/// channels/echelon-current/linux-x64.json, sha256 d47e5626...; set record
/// sets/echelon-current/1.46.0.json sha256 43358a54...): the approved 1.45.0
/// with only Fides 0.3.0 -> 0.4.0. Fides is a NuGet library without a Conditor
/// descriptor, installed through the release-asset feed on Registry authority;
/// 0.4.0 ships a fifth package, EchelonFoundry.Fides.Authority. Fides is a
/// REG-RU-007 declared component. No kickoff selection moves.
let private echelonCurrent1460 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.46.0-linux-x64.json")

let runKickoffSet1460 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.46.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1460

        check "the vendored echelon-current 1.46.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "d47e562690f361ef023a080bf527c225c487929c7ec5fe1974efb5ef8a8ca35d")

        use document = JsonDocument.Parse set
        use previous = JsonDocument.Parse(File.ReadAllBytes echelonCurrent1450)

        let versions (root: JsonElement) =
            root.GetProperty("components").EnumerateArray()
            |> Seq.map (fun c -> c.GetProperty("systemId").GetString() |> Option.ofObj |> Option.defaultValue "", c.GetProperty("version").GetString() |> Option.ofObj |> Option.defaultValue "")
            |> Map.ofSeq

        let now = versions document.RootElement
        let before = versions previous.RootElement

        check "1.46.0 selects Fides 0.4.0 and keeps every other selection of 1.45.0"
            (before |> Map.tryFind "fides" = Some "0.3.0"
             && now |> Map.tryFind "fides" = Some "0.4.0"
             && now.Remove "fides" = before.Remove "fides")

        let fides =
            document.RootElement.GetProperty("components").EnumerateArray()
            |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = "fides")

        let digests =
            fides
            |> Option.map (fun c ->
                c.GetProperty("artifacts").EnumerateArray()
                |> Seq.map (fun a ->
                    let text (name: string) = a.GetProperty(name).GetString() |> Option.ofObj |> Option.defaultValue ""
                    text "name", text "sha256")
                |> Map.ofSeq)
            |> Option.defaultValue Map.empty

        check "1.46.0 selects Fides at tag v0.4.0, the release's commit and release record"
            (fides
             |> Option.exists (fun c ->
                 c.GetProperty("distributionClass").GetString() = "nuget-library"
                 && c.GetProperty("tag").GetString() = "v0.4.0"
                 && c.GetProperty("commit").GetString() = "8ee7d8deed4502d1aafe6d285d1ac43c79ed34d9"
                 && c.GetProperty("releaseManifest").GetProperty("sha256").GetString() = "927720f597a80020f7fa1ad7880baa7d616985466ef9edb9bb831de522d3a060"))

        check "1.46.0 selects the five Fides 0.4.0 packages at their release-asset digests"
            ([ "EchelonFoundry.Fides.0.4.0.nupkg", "5f5ec1ea24a43f14b19bb6bf2d0f949d410cc630b9886a935d1318c0ab413cc0"
               "EchelonFoundry.Fides.Arca.0.4.0.nupkg", "648a24e8d40d53a4c3205d7792c1512be0676c3e480391e5e5043d4f2acd6747"
               "EchelonFoundry.Fides.Authority.0.4.0.nupkg", "d157528b850fc94647b9a91c102219312cf63d78c72dae4533aa0c5511c5e7af"
               "EchelonFoundry.Fides.Client.0.4.0.nupkg", "1fef89035fe9a1c89fbefd7e6b697d7a88ec9846901e4031f22d38677811b544"
               "EchelonFoundry.Fides.Hosting.0.4.0.nupkg", "e06076bb40652393790f93c8717b1d9bcb44adf863b8bb70567278d6a21c8009" ]
             |> List.forall (fun (name, sha256) -> digests |> Map.tryFind name = Some sha256)
             && (digests |> Map.filter (fun name _ -> name.EndsWith ".nupkg")).Count = 5)

        check "Fides, the only selection 1.46.0 moves, has no Conditor component descriptor"
            (Registry.tryFind "fides" |> Option.isNone)

        check "Conditor still qualifies every 1.46.0 selection that has a component descriptor at exactly the selected version"
            (EchelonCurrent.selections
             |> List.forall (fun (id, version) ->
                 (now |> Map.tryFind id |> Option.forall ((=) version))
                 && Registry.qualifiedVersions id |> Option.exists (Set.contains version)))

        match Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1460 (sha256Hex set), Workstation.ResolvedReleaseSets.loadFile "linux-x64" echelonCurrent1450 (sha256Hex (File.ReadAllBytes echelonCurrent1450)) with
        | Ok profile, Ok earlier ->
            let tools (found: Workstation.WorkstationProfile) =
                found.Components |> List.map (fun (c: Workstation.ProfileComponent) -> c.Id, c.Version, c.Tag) |> List.sort

            check "the workstation installs the same native tools from 1.46.0 as from 1.45.0, and none for Fides, a NuGet library"
                (tools profile = tools earlier && profile.Components |> List.forall (fun (c: Workstation.ProfileComponent) -> c.Id <> "fides"))
        | Error error, _
        | _, Error error -> check $"the workstation loads echelon-current 1.46.0 and 1.45.0: {error}" false

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1450, planUnderAuthority target (File.ReadAllBytes echelonCurrent1450) kickoffComponents1450 with
            | Ok plan, Ok earlier ->
                check "under 1.46.0 the kickoff manifest plans the same pins and the same scaffold as under 1.45.0"
                    (dependenciesOf plan = dependenciesOf earlier && scaffoldFiles plan = scaffoldFiles earlier)
            | Error errors, _
            | _, Error errors -> check $"the kickoff manifest plans under echelon-current 1.46.0: {joined errors}" false)

/// echelon-current 1.47.0 (linux-x64), byte for byte what the Registry's own
/// tools resolve on echelon-registry#142: proposed, not approved. Against
/// 1.46.0 it moves only Forma 1.3.1 -> 2.2.1.
let private echelonCurrent1470 =
    Path.Combine(repositoryRoot, "tests", "fixtures", "registry", "echelon-current-1.47.0-linux-x64.json")

/// The kickoff manifest with the Forma version 1.47.0 selects.
let private kickoffComponents1470 =
    kickoffComponents1450.Replace("""{"id":"forma","version":"1.3.1"}""", """{"id":"forma","version":"2.2.1"}""")

let runKickoffSet1470 (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "echelon-current 1.47.0 kickoff-set qualification (linux-x64 set) is skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent1470

        check "the vendored echelon-current 1.47.0 set is the Registry tools' resolution of the proposed cut"
            (sha256Hex set = "be390ace370bdea1f54927fbb609dadffb1991034fb0f47c29fb738dde4d46ab")

        use document = JsonDocument.Parse set
        use previous = JsonDocument.Parse(File.ReadAllBytes echelonCurrent1460)

        let versions (root: JsonElement) =
            root.GetProperty("components").EnumerateArray()
            |> Seq.map (fun c -> c.GetProperty("systemId").GetString() |> Option.ofObj |> Option.defaultValue "", c.GetProperty("version").GetString() |> Option.ofObj |> Option.defaultValue "")
            |> Map.ofSeq

        let now = versions document.RootElement
        let before = versions previous.RootElement

        check "1.47.0 selects Forma 2.2.1 and keeps every other selection of 1.46.0"
            (before |> Map.tryFind "forma" = Some "1.3.1"
             && now |> Map.tryFind "forma" = Some "2.2.1"
             && now.Remove "forma" = before.Remove "forma")

        check "1.47.0 selects Forma at tag v2.2.1, the release's commit and package digest"
            (document.RootElement.GetProperty("components").EnumerateArray()
             |> Seq.tryFind (fun c -> c.GetProperty("systemId").GetString() = "forma")
             |> Option.exists (fun c ->
                 c.GetProperty("tag").GetString() = "v2.2.1"
                 && c.GetProperty("commit").GetString() = "20c8282046200254ed2323f23cac3a1f9bf9cb7d"
                 && c.GetProperty("artifacts").EnumerateArray()
                    |> Seq.exists (fun a ->
                        a.GetProperty("name").GetString() = "echelon-foundry-design-system-2.2.1.tgz"
                        && a.GetProperty("sha256").GetString() = "79d7a63b2ecb3667a71168a9c31ff885863532200b27009a178f1f0244e6ac51")))

        check "Conditor qualifies every 1.47.0 selection that has a component descriptor at exactly the selected version"
            (now
             |> Map.forall (fun id version ->
                 Registry.qualifiedVersions id |> Option.forall (Set.contains version)))

        withTarget (fun target ->
            match planUnderAuthority target set kickoffComponents1470, planUnderAuthority target (File.ReadAllBytes echelonCurrent1460) kickoffComponents1450 with
            | Ok plan, Ok earlier ->
                let moved = dependenciesOf plan |> Map.filter (fun name pin -> dependenciesOf earlier |> Map.tryFind name <> Some pin)

                check "under 1.47.0 the kickoff manifest moves one pin, Forma, to its Registry release asset"
                    (moved = Map.ofList [ "@echelon-foundry/design-system", "https://github.com/kemiller2002/forma/releases/download/v2.2.1/echelon-foundry-design-system-2.2.1.tgz" ])

                check "under 1.47.0 the scaffolded pages are the pages of 1.46.0, byte for byte"
                    ([ "src/kernel/index.html"; "src/kernel/print.html" ]
                     |> List.forall (fun page ->
                         scaffoldFiles plan |> Map.containsKey page
                         && scaffoldFiles plan |> Map.tryFind page = (scaffoldFiles earlier |> Map.tryFind page)))
            | Error errors, _
            | _, Error errors -> check $"the kickoff manifest plans under echelon-current 1.47.0: {joined errors}" false)

let runRegistryDistribution (check: string -> bool -> unit) =
    if Workstation.Platform.runtimeIdentifier () <> "linux-x64" then
        check "Registry distribution scaffold fixtures (linux-x64 sets) are skipped on this platform" true
    else
        let set = File.ReadAllBytes echelonCurrent125

        check "the vendored echelon-current 1.25.0 set is the rehearsal authority"
            (sha256Hex set = "06026da529d5408a7363793790a0eed32b3f5414246fe4509a216adb27d403e3")

        withTarget (fun target ->
            match planUnderAuthority target set rehearsalComponents with
            | Error errors -> check $"the rehearsal manifest plans under echelon-current 1.25.0: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "SD-1: Folio 0.4.0 is pinned to its Registry release asset, not the npm reference \"0.4.0\""
                    (dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset040)

                check "Limen 0.9.0, which the Registry distributes through npm, keeps its exact npm version"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.9.0")

                check "Forma 0.9.0, which the Registry distributes as a GitHub release asset, is pinned to that asset"
                    (dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some FormaAsset090)

                check "every scaffold dependency is exactly the specifier its Registry distribution declares"
                    (let declared = declaredSpecifiers set
                     dependencies.Count = 3
                     && dependencies |> Map.forall (fun package specifier -> declared |> Map.tryFind package = Some specifier)))

        withTarget (fun target ->
            // The same releases with their distributions exchanged: the pin
            // follows the declaration, not the component's identity.
            let exchanged =
                set
                |> redistribute "folio" """{"mechanism":"npm","package":"@echelon-foundry/print-components","url":"https://registry.npmjs.org/@echelon-foundry/print-components/-/print-components-0.4.0.tgz"}"""
                |> redistribute "limen" """{"mechanism":"github-release","package":"@echelon-foundry/limen","url":"https://github.com/kemiller2002/limen/releases/tag/v0.9.0"}"""

            match planUnderAuthority target exchanged rehearsalComponents with
            | Error errors -> check $"a set with exchanged distributions plans: {joined errors}" false
            | Ok plan ->
                let dependencies = dependenciesOf plan

                check "a component the Registry declares as npm-distributed is pinned by exact version"
                    (dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some "0.4.0")

                check "a component the Registry declares as a GitHub release asset is pinned to that asset"
                    (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some LimenAsset090))

        withTarget (fun target ->
            let unsupported =
                set |> redistribute "folio" """{"mechanism":"container","package":"@echelon-foundry/print-components","url":null}"""

            match planUnderAuthority target unsupported rehearsalComponents with
            | Ok _ -> check "a scaffold binding with an unsupported Registry distribution must be refused" false
            | Error errors ->
                check "a scaffold binding with an unsupported Registry distribution is refused before mutation, naming it"
                    (errors |> List.exists (fun error -> error.Contains("'folio'", StringComparison.Ordinal))))

        withTarget (fun target ->
            let unlocated =
                set |> redistribute "folio" """{"mechanism":"npm","package":"@echelon-foundry/print-components","url":null}"""

            match planUnderAuthority target unlocated rehearsalComponents with
            | Ok _ -> check "an npm distribution with no npmjs.org tarball must be refused" false
            | Error errors ->
                check "an npm distribution with no npmjs.org tarball is refused, not pinned by a guessed version"
                    (errors |> List.exists (fun error -> error.Contains("'folio'@0.4.0", StringComparison.Ordinal) && error.Contains("npmjs.org", StringComparison.Ordinal))))

        withTarget (fun target ->
            let renamed =
                set |> redistribute "folio" """{"mechanism":"github-release","package":"@echelon-foundry/print","url":null}"""

            match planUnderAuthority target renamed rehearsalComponents with
            | Ok _ -> check "a Registry package identity that disagrees with Conditor's must be refused" false
            | Error errors ->
                check "a Registry package identity that disagrees with Conditor's is refused, not guessed"
                    (errors |> List.exists (fun error -> error.Contains("@echelon-foundry/print", StringComparison.Ordinal) && error.Contains("folio", StringComparison.Ordinal))))

    // Without a Registry authority the embedded descriptors' declarations
    // govern: a release-asset version by its declared asset, every other
    // version by its exact npm version.
    withTarget (fun target ->
        let json =
            webManifest
                .Replace("{\"id\":\"folio\",\"version\":\"0.3.0\"}", "{\"id\":\"folio\",\"version\":\"0.4.0\"}")

        match planFor target json with
        | Error errors -> check $"an embedded-catalog web scaffold with Folio 0.4.0 plans: {joined errors}" false
        | Ok plan ->
            let dependencies = dependenciesOf plan

            check "without an authority, Folio 0.4.0 is pinned to the release asset its descriptor declares"
                (dependencies |> Map.tryFind "@echelon-foundry/print-components" = Some FolioAsset040)

            check "without an authority, npm-distributed Limen and Forma keep their exact npm versions"
                (dependencies |> Map.tryFind "@echelon-foundry/limen" = Some "0.7.1"
                 && dependencies |> Map.tryFind "@echelon-foundry/design-system" = Some "0.5.0"))

/// CON-375: the opt-in test-environment contract. Only a scaffold that sets
/// `testEnvironment: true` gets the contract and the Playwright config that
/// reads it; every other repository keeps the unchanged config.
let runTestEnvironmentOptIn (check: string -> bool -> unit) (validateContract: string -> Result<unit, string list>) =
    let optedIn =
        webManifest.Replace(
            "\"scaffold\":{\"kind\":\"fsharp-limen-web\",\"name\":\"Indy Web\"}",
            "\"scaffold\":{\"kind\":\"fsharp-limen-web\",\"name\":\"Indy Web\",\"testEnvironment\":true}"
        )

    check "the opt-in manifest differs from the default one" (optedIn <> webManifest)

    withTarget (fun target ->
        match planFor target webManifest with
        | Error errors -> check $"the default web scaffold plans: {joined errors}" false
        | Ok plan ->
            let files = scaffoldFiles plan
            check "a scaffold that does not opt in emits no test-environment contract" (not (files.ContainsKey "conditor.test-environment.json"))

            check
                "a scaffold that does not opt in keeps the unchanged Playwright config"
                (files.TryFind "playwright.config.js"
                 |> Option.exists (fun text -> text.Contains "const port = 4321;" && not (text.Contains "conditor.test-environment.json"))))

    withTarget (fun target ->
        match planFor target optedIn with
        | Error errors -> check $"the opted-in web scaffold plans: {joined errors}" false
        | Ok plan ->
            let files = scaffoldFiles plan

            match files.TryFind "conditor.test-environment.json", files.TryFind "playwright.config.js" with
            | Some contract, Some config ->
                check
                    "the emitted contract conforms to conditor-test-environment.schema.json"
                    (validateContract contract = Ok())

                check "the emitted contract parses as a test-environment contract" (TestEnvironment.parse contract |> Result.isOk)
                check "the opted-in Playwright config reads the contract" (config.Contains "readFileSync(new URL(\"./conditor.test-environment.json\"")
                check "the opted-in Playwright config writes no port literal" (not (config.Contains "4321"))
                check "the contract is the one place the test port is written" (contract.Contains "\"port\": 4321")

                let otherFiles =
                    files
                    |> Map.filter (fun path text -> path <> "conditor.test-environment.json" && text.Contains "4321")
                    |> Map.keys
                    |> List.ofSeq

                let listed = String.concat ", " otherFiles
                check $"no other scaffold file writes the test port ({listed})" otherFiles.IsEmpty
            | _ -> check "the opted-in scaffold emits the contract and the Playwright config" false)

/// Scaffold defects found bootstrapping a new application (WI-0086, WI-0087):
/// every project pins the FSharp.Core Aegis 2.0.2 needs, and the print page
/// exists only when Folio is declared, in the declared Forma's namespace.
let runScaffoldDefects (check: string -> bool -> unit) =
    let manifestWith (forma: string) (folio: bool) =
        let folioEntry = if folio then ",{\"id\":\"folio\",\"version\":\"0.3.0\"}" else ""

        let head = """{"schemaVersion":1,"name":"Aevor","components":[{"id":"praxis","version":"3.7.2"},{"id":"ordo","version":"1.5.0"},{"id":"percepta","version":"0.1.0"},{"id":"aegis","version":"1.0.0"},{"id":"limen","version":"0.7.1"},{"id":"forma","version":"FORMA"}"""
        let tail = """],"requirements":[],"execution":{"enabled":false},"scaffold":{"kind":"fsharp-limen-web","name":"Aevor"}}"""
        head.Replace("FORMA", forma) + folioEntry + tail

    let scaffoldOf json =
        withTarget (fun target ->
            match planFor target json with
            | Ok plan -> Ok(scaffoldFiles plan)
            | Error errors -> Error(joined errors))

    // WI-0086: NU1605 on a .NET 10 SDK older than the FSharp.Core Aegis needs.
    match scaffoldOf (manifestWith "1.0.1" false) with
    | Error errors -> check $"the Folio-free web scaffold plans: {errors}" false
    | Ok files ->
        let props = files |> Map.tryFind "Directory.Build.props" |> Option.defaultValue ""

        check
            "the scaffold pins FSharp.Core 10.1.400 for every project (Aegis 2.0.2 requires it; NU1605 otherwise)"
            (props.Contains("<FSharpCoreImplicitPackageVersion>10.1.400</FSharpCoreImplicitPackageVersion>", StringComparison.Ordinal)
             && Scaffolding.FSharpCoreVersion = "10.1.400")

        // WI-0087: a project that does not declare Folio gets no print page.
        check "without Folio no print page is emitted" (not (files |> Map.containsKey "src/kernel/print.html"))
        check "without Folio the smoke suite loads only the application page"
            (files |> Map.tryFind "tests/browser/smoke.spec.js"
             |> Option.exists (fun text ->
                 text.Contains("const pages = [\"src/kernel/index.html\"];", StringComparison.Ordinal)
                 && not (text.Contains("print.html", StringComparison.Ordinal))))
        check "without Folio nothing references print-components"
            (files |> Map.forall (fun path text -> path = "package.json" || not (text.Contains("print-components", StringComparison.Ordinal))))

    // With Folio and Forma 1.x the page uses the forma- namespace.
    match scaffoldOf (manifestWith "1.0.1" true) with
    | Error errors -> check $"the Folio web scaffold plans: {errors}" false
    | Ok files ->
        let print = files |> Map.tryFind "src/kernel/print.html" |> Option.defaultValue ""
        check "with Folio and Forma 1.x the print page uses forma- names, not ef-"
            (print.Contains("<forma-print-document>", StringComparison.Ordinal)
             && not (print.Contains("ef-", StringComparison.Ordinal)))
        check "with Folio the smoke suite also loads the print page"
            (files |> Map.tryFind "tests/browser/smoke.spec.js"
             |> Option.exists (fun text -> text.Contains("\"src/kernel/index.html\", \"src/kernel/print.html\"", StringComparison.Ordinal)))

    // Before the namespace release the legacy names remain.
    match scaffoldOf (manifestWith "0.5.0" true) with
    | Error errors -> check $"the pre-namespace Folio web scaffold plans: {errors}" false
    | Ok files ->
        check "with Forma before 1.0.0 the print page keeps ef- names"
            (files |> Map.tryFind "src/kernel/print.html"
             |> Option.exists (fun text -> text.Contains("<ef-print-document>", StringComparison.Ordinal)))
