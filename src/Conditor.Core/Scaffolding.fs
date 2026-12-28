namespace Conditor.Core

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open System.Text.RegularExpressions

module Scaffolding =
    let private normalize (value: string) =
        value.Replace("\r\n", "\n")

    let private jsonString value =
        JsonSerializer.Serialize(value)

    let private identifier (value: string) =
        let words =
            Regex.Split(value, "[^A-Za-z0-9]+")
            |> Array.filter (String.IsNullOrWhiteSpace >> not)

        let candidate =
            words
            |> Array.map (fun word ->
                if word.Length = 1 then
                    word.ToUpperInvariant()
                else
                    word.Substring(0, 1).ToUpperInvariant() + word.Substring(1))
            |> String.concat String.Empty

        let candidate =
            if String.IsNullOrWhiteSpace candidate then "Application" else candidate

        if Char.IsDigit candidate[0] then "Application" + candidate else candidate

    let private packageSlug (value: string) =
        let slug =
            Regex.Replace(value.ToLowerInvariant(), "[^a-z0-9-]+", "-").Trim('-')

        if String.IsNullOrWhiteSpace slug then "application" else slug

    let private resolvedBindings (manifest: ProjectManifest) =
        manifest.Components
        |> List.choose (fun request ->
            Registry.tryFind request.Id
            |> Option.bind (fun definition ->
                definition.ApplicationBinding
                |> Option.map (fun binding ->
                    let version =
                        request.Version |> Option.defaultValue definition.DefaultVersion

                    binding, ComponentDefinition.packageFor version definition, version)))

    /// Where the scaffold's npm dependency pins come from (CON-367).
    type NpmDistributions =
        /// No Registry authority: each embedded descriptor's declared
        /// distribution (its `releaseArtifacts`, otherwise the npm registry).
        | EmbeddedCatalog
        /// The declared Registry authority's `web-package` selections, by
        /// component id, each with its release or why it cannot be pinned.
        | RegistryDistributions of Map<string, Result<WebPackageRelease, string list>>

    /// The package.json specifier that pins `version` of an npm-bound
    /// component through its declared distribution: an npm registry release
    /// by exact version, a release asset by its exact tarball URL. Under a
    /// Registry authority the authority's declaration is the only source, and
    /// anything Conditor cannot pin exactly is refused rather than guessed.
    let private npmSpecifier (distributions: NpmDistributions) (definition: ComponentDefinition) (package: string) (version: string) =
        match distributions with
        | EmbeddedCatalog -> Ok(definition.ReleaseArtifacts |> Map.tryFind version |> Option.defaultValue version)
        | RegistryDistributions selections ->
            match selections |> Map.tryFind definition.Id with
            | None ->
                Error
                    [ $"Scaffold dependency '{definition.Id}'@{version} has no {WebPackageRelease.DistributionClass} distribution in the declared Registry authority; Conditor will not guess how to pin it." ]
            | Some(Error errors) -> Error errors
            | Some(Ok release) when release.Version <> version ->
                Error
                    [ $"Registry selection '{definition.Id}' is {release.Version}, but the scaffold binds {version}; Conditor will not pin a release the authority did not select." ]
            | Some(Ok release) when release.Package <> package ->
                Error
                    [ $"Registry selection '{definition.Id}'@{version} distributes package '{release.Package}', but Conditor binds '{definition.Id}' {version} as '{package}'; Conditor will not guess which package identity to pin." ]
            | Some(Ok release) -> Ok release.Specifier

    let private renderDependencies dependencies =
        match dependencies with
        | [] -> "  }"
        | values ->
            values
            |> List.mapi (fun index (package, specifier) ->
                let comma = if index = values.Length - 1 then String.Empty else ","
                let encodedPackage = jsonString package
                let encodedSpecifier = jsonString specifier
                $"    {encodedPackage}: {encodedSpecifier}{comma}")
            |> fun lines -> String.concat "\n" lines + "\n  }"

    let private collectResults (results: Result<'T, string list> list) : Result<'T list, string list> =
        match results |> List.collect (function Error errors -> errors | Ok _ -> []) with
        | [] -> Ok(results |> List.choose (function Ok value -> Some value | Error _ -> None))
        | errors -> Error errors

    /// The Playwright release the browser suite pins exactly (the version
    /// Signal pins). The pin fixes the Chromium build CI caches.
    [<Literal>]
    let PlaywrightVersion = "1.63.0"

    let private packageJson projectName (distributions: NpmDistributions) (manifest: ProjectManifest) =
        let encodedName = jsonString (packageSlug projectName)

        manifest.Components
        |> List.choose (fun request ->
            Registry.tryFind request.Id
            |> Option.filter (fun definition -> definition.ApplicationBinding = Some NpmDependency)
            |> Option.map (fun definition ->
                let version = request.Version |> Option.defaultValue definition.DefaultVersion
                let package = ComponentDefinition.packageFor version definition

                npmSpecifier distributions definition package version
                |> Result.map (fun specifier -> package, specifier)))
        |> collectResults
        |> Result.map (fun dependencies ->
            let dependencyBody = dependencies |> List.sortBy fst |> renderDependencies

            $"{{\n  \"name\": {encodedName},\n  \"private\": true,\n  \"type\": \"module\",\n  \"scripts\": {{\n    \"check\": \"tsc --noEmit\",\n    \"test:browser\": \"playwright test\"\n  }},\n  \"dependencies\": {{\n{dependencyBody},\n  \"devDependencies\": {{\n    \"@playwright/test\": \"{PlaywrightVersion}\",\n    \"typescript\": \"5.9.3\"\n  }}\n}}\n")

    /// The Registry system whose NuGet release-asset feed carries the F# Limen
    /// packages, EchelonFoundry.Limen.Routing among them (Limen LCP-110).
    [<Literal>]
    let LimenFsharpSystem = "limen-fsharp"

    /// The first `limen-fsharp` release that ships EchelonFoundry.Limen.Routing.
    [<Literal>]
    let LimenRoutingRelease = "0.9.0"

    let private versionParts (version: string) =
        match version.Split('.') |> Array.map Int32.TryParse with
        | [| (true, major); (true, minor); (true, patch) |] -> Some(major, minor, patch)
        | _ -> None

    /// The `limen-fsharp` version the project declares, when it ships
    /// EchelonFoundry.Limen.Routing. The engine then routes through
    /// Limen.Routing (CON-293); without it (a project with no Registry
    /// authority for the feed, or a frozen preset) the scaffold keeps the pure
    /// placeholder codec.
    let limenRoutingVersion (manifest: ProjectManifest) =
        manifest.Components
        |> List.tryFind (fun request -> request.Id = LimenFsharpSystem)
        |> Option.bind _.Version
        |> Option.filter (fun version ->
            match versionParts version, versionParts LimenRoutingRelease with
            | Some candidate, Some floor -> candidate >= floor
            | _ -> false)

    /// The FSharp.Core the web scaffold pins for every project it creates,
    /// through the F# SDK's own `FSharpCoreImplicitPackageVersion` (an explicit
    /// PackageReference would duplicate the implicit one: NU1504).
    /// Aegis 2.0.2 depends on FSharp.Core >= 10.1.400, while the implicit
    /// FSharp.Core of an older .NET 10 SDK feature band (10.0.1xx) is lower;
    /// restore then fails with NU1605 (a package downgrade, an error under
    /// TreatWarningsAsErrors). Chrona and Aevor pin the same version centrally.
    [<Literal>]
    let FSharpCoreVersion = "10.1.400"

    let private projectFile projectName manifest =
        let packageReferences =
            resolvedBindings manifest
            |> List.choose (fun (binding, package, version) ->
                match binding with
                | NugetReference -> Some(package, version)
                | NpmDependency -> None)
            // EchelonFoundry.Limen.Routing comes from the limen-fsharp NuGet feed.
            |> List.append (limenRoutingVersion manifest |> Option.map (fun version -> "EchelonFoundry.Limen.Routing", version) |> Option.toList)
            |> List.sortBy fst

        let itemGroup =
            match packageReferences with
            | [] -> String.Empty
            | references ->
                let lines =
                    references
                    |> List.map (fun (package, version) ->
                        $"    <PackageReference Include=\"{package}\" Version=\"{version}\" />")
                    |> String.concat "\n"

                $"\n  <ItemGroup>\n{lines}\n  </ItemGroup>"

        let assembly = identifier projectName + ".Engine"

        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n    <AssemblyName>{assembly}</AssemblyName>\n  </PropertyGroup>{itemGroup}\n  <ItemGroup>\n    <Compile Include=\"Operational.fs\" />\n    <Compile Include=\"Routes.fs\" />\n    <Compile Include=\"Domain.fs\" />\n  </ItemGroup>\n</Project>\n"


    let private requestedComponent id (manifest: ProjectManifest) =
        manifest.Components |> List.tryFind (fun request -> request.Id = id)

    let private resolvedVersion id (manifest: ProjectManifest) =
        requestedComponent id manifest
        |> Option.bind (fun request ->
            Registry.tryFind id
            |> Option.map (fun definition -> request.Version |> Option.defaultValue definition.DefaultVersion))

    /// The Limen package the scaffold's browser kernel imports: the identity
    /// under which the requested Limen version is distributed.
    let private limenPackage (manifest: ProjectManifest) =
        Registry.tryFind "limen"
        |> Option.map (fun definition ->
            let version =
                resolvedVersion "limen" manifest |> Option.defaultValue definition.DefaultVersion

            ComponentDefinition.packageFor version definition)

    let private kernelBootstrap (limen: string) =
        let protocolModule = jsonString (limen + "/protocol")

        $"import type {{ ViewState }} from {protocolModule};\n\nexport const scaffoldReady = true as const;\nexport type ScaffoldView = ViewState;\n"

    // ---------------------------------------------------------------------
    // URL-addressable state (Praxis SAF-URL-1..10; Limen LCP-088..112 and
    // DF-LIMEN-2026-0006). A web application keeps its navigable state in
    // the URL, publishes a route inventory, and routes through Limen's
    // routing module from Limen 0.9.0. Until the application can install
    // 0.9.0, the scaffold gives it a pure placeholder codec with round-trip
    // tests, and `praxis foundations verify` reports Limen routing as pending
    // (ECHELON-FND-ROUTING-005), not failed.
    // ---------------------------------------------------------------------

    /// Where every Echelon web application publishes its route inventory.
    [<Literal>]
    let RouteInventoryPath = ".echelon/routes.json"

    /// The starting `echelon.routes/v1` inventory: hash mode for a static
    /// site, a home route and a not-found route. Written as Limen's
    /// Inventory.render writes it (sorted keys, two-space indent, final
    /// newline), so regenerating it with Limen later changes only content.
    let webRouteInventory =
        """{
  "home": "home",
  "legacy": [],
  "mode": "hash",
  "notFound": "notFound",
  "routes": [
    {
      "guards": [],
      "name": "home",
      "params": [],
      "pattern": "/",
      "requires": [],
      "returnTarget": true
    },
    {
      "guards": [],
      "name": "notFound",
      "params": [
        {
          "default": null,
          "in": "path",
          "name": "rest",
          "required": false,
          "type": "string",
          "values": null
        }
      ],
      "pattern": "/{*rest}",
      "requires": [],
      "returnTarget": false
    }
  ],
  "schema": "echelon.routes/v1",
  "signIn": null
}
"""

    /// The engine's route codec: pure, total, and replaced by Limen.Routing
    /// once the application is on Limen 0.9.0.
    let private webRoutesSource =
        """namespace @@NS@@.Engine

open System

/// The application's navigable views (SAF-URL-1..10). The URL is the source
/// of truth: the engine derives the view from `Routes.parse` and writes the
/// URL with `Routes.format`. Routes live in the hash (`index.html#/...`), so a
/// reloaded or pasted deep link never 404s on GitHub Pages
/// (DF-LIMEN-2026-0006).
///
/// PLACEHOLDER until the project declares limen-fsharp 0.9.0 or later in
/// conditor.json (Conditor then scaffolds this module on `Limen.Routing`). To
/// switch by hand, replace it with `Limen.Routing` (package EchelonFoundry.Limen.Routing:
/// RouteTable.define, RouteCodec.create/parse/format, Navigation.adopt,
/// navigate and refine, ReturnTo.capture/resume, Link.share), and regenerate
/// `.echelon/routes.json` with `Inventory.render`. Keep the inventory in step
/// with this table meanwhile.
type Route =
    | Home
    | NotFound of path: string

[<RequireQualifiedAccess>]
module Routes =
    let private pathOf (location: string) =
        let fragment = if location.StartsWith("#", StringComparison.Ordinal) then location.Substring 1 else location

        match fragment.IndexOf '?' with
        | -1 -> fragment
        | index -> fragment.Substring(0, index)

    /// Pure and total: a location hash (with or without the leading '#') to
    /// its route. Unknown paths are a value, never an exception.
    let parse (location: string) : Route =
        match pathOf location with
        | ""
        | "/" -> Home
        | path when path.StartsWith("/", StringComparison.Ordinal) -> NotFound path
        | path -> NotFound("/" + path)

    /// Pure: the canonical location hash of a route.
    let format (route: Route) : string =
        match route with
        | Home -> "#/"
        | NotFound path -> "#" + path
"""

    let private webRouteTests =
        """module App.Engine.Tests.RouteTests

open System
open Xunit
open @@NS@@.Engine

// SAF-URL-9: format (parse url) is the canonical url, and parse (format route)
// is the route, for generated input.
let private generated count =
    let random = Random 20261008
    let alphabet = "abcdefghijklmnopqrstuvwxyz0123456789-"
    let segment () = String(Array.init (random.Next(1, 9)) (fun _ -> alphabet[random.Next alphabet.Length]))

    List.init count (fun _ -> "/" + String.Join("/", Array.init (random.Next(1, 4)) (fun _ -> segment ())))

[<Fact>]
let ``the home route is the empty and the root hash`` () =
    Assert.Equal(Home, Routes.parse "")
    Assert.Equal(Home, Routes.parse "#/")
    Assert.Equal("#/", Routes.format Home)

[<Fact>]
let ``format (parse url) is the canonical url`` () =
    for path in generated 500 do
        Assert.Equal("#" + path, Routes.format (Routes.parse ("#" + path + "?undeclared=1")))

[<Fact>]
let ``parse (format route) is the route`` () =
    for path in generated 500 do
        let route = NotFound path
        Assert.Equal(route, Routes.parse (Routes.format route))
"""

    /// The engine's routes through EchelonFoundry.Limen.Routing (SAF-URL-1..10).
    let private webLimenRoutesSource =
        """namespace @@NS@@.Engine

open Limen.Routing

/// The application's navigable views (SAF-URL-1..10). The URL is the source of
/// truth: the engine adopts the location the Limen kernel reports, renders the
/// view it names, and moves only through Navigation effects. Routes live in the
/// hash (`index.html#/...`), so a reloaded or pasted deep link never 404s on
/// GitHub Pages (DF-LIMEN-2026-0006). Extend `View`, the table, `toTarget` and
/// `ofMatch` together, and regenerate `.echelon/routes.json` with
/// `Routes.inventory` (the inventory test fails until you do).
type View =
    | Home

/// The validated route table and the typed codec over it.
type Routing =
    { Table: RouteTable
      Codec: RouteCodec<View> }

[<RequireQualifiedAccess>]
module Routes =
    /// Hash mode: static hosting with relative links and no base href.
    let mode = LocationMode.Hash

    /// Interface guards decide what the interface shows, never access.
    let guard: string -> Match -> GuardDecision = Router.allowAll

    let private toTarget (view: View) : Target =
        match view with
        | Home -> { Route = "home"; Params = Map.empty; Query = Map.empty }

    let private ofMatch (matched: Match) : Result<View, string> =
        match matched.Route with
        | "home" -> Ok Home
        | route -> Error $"unmapped route {route}"

    /// The URL space as a value, validated when it is defined: a problem is a
    /// DefinitionError, never an exception.
    let define () : Result<Routing, DefinitionError list> =
        RouteTable.define
            [ Route.create "home" ""
              { Route.create "signIn" "sign-in" with
                  ReturnTarget = false
                  Query = [ QueryParam.optional ReturnTo.parameter ParamType.String ] }
              Route.create "notFound" "{*rest}" ]
            []
            { Home = "home"
              SignIn = Some "signIn"
              NotFound = Some "notFound" }
        |> Result.map (fun table ->
            { Table = table
              Codec = RouteCodec.create table toTarget ofMatch })

    /// A routed location ("/path?query") to its view, or the typed reason it
    /// is not one: NotFound, NotPermitted, Invalid, Malformed, RedirectLoop or
    /// Unmapped. Render each; none is a blank page or another view.
    let parse (routing: Routing) (location: string) : Result<View, RouteError> =
        RouteCodec.parse routing.Codec guard location

    /// A view to its one canonical location.
    let format (routing: Routing) (view: View) : Result<string, BuildError> = RouteCodec.format routing.Codec view

    /// A deep link (Initialize) or Back/Forward (LocationChanged): never a push,
    /// at most a replace to the canonical form.
    let adopt (routing: Routing) (state: RouterState) (location: string) =
        RouteCodec.adopt routing.Codec guard state location

    /// Moving to another place: a push.
    let navigate (routing: Routing) (state: RouterState) (view: View) = RouteCodec.navigate routing.Codec state view

    /// Refining the current view (filter, sort, search, tab, page, period): a
    /// replace, so Back steps between places.
    let refine (routing: Routing) (state: RouterState) (view: View) = RouteCodec.refine routing.Codec state view

    /// The sign-in location that keeps `location` as its return target.
    let signInFor (routing: Routing) (location: string) : Result<string, BuildError> =
        ReturnTo.signIn routing.Table (ReturnTo.capture routing.Table location)

    /// Where to go after sign-in: the kept target when it is still allowed,
    /// otherwise home. Apply it with Navigation.replace.
    let afterSignIn (routing: Routing) (target: string option) : string = ReturnTo.resume routing.Table guard target

    /// The absolute URL "Copy link" writes with the Core Clipboard effect.
    let share (page: PageLocation) (location: string) : string = Link.share mode page location

    /// `.echelon/routes.json` (echelon.routes/v1), byte for byte.
    let inventory (routing: Routing) : string = Inventory.render mode routing.Table
"""

    let private webLimenRouteTests =
        """module App.Engine.Tests.RouteTests

open System
open System.IO
open Xunit
open Limen.Routing
open @@NS@@.Engine

// SAF-URL-1..10 through Limen.Routing: the table is valid, every view
// round-trips, history moves are push/replace as specified, sign-in keeps the
// target, Copy link is absolute, and .echelon/routes.json is the table's
// Inventory.render output byte for byte.

let private routing =
    match Routes.define () with
    | Ok value -> value
    | Error errors -> failwith $"the route table is invalid: %A{errors}"

/// Every view the application has. Extend it with View.
let private views = [ Home ]

let private generatedPaths count =
    let random = Random 20261008
    let alphabet = "abcdefghijklmnopqrstuvwxyz0123456789-"
    let segment () = String(Array.init (random.Next(1, 9)) (fun _ -> alphabet[random.Next alphabet.Length]))
    List.init count (fun _ -> "/" + String.Join("/", Array.init (random.Next(1, 4)) (fun _ -> segment ())))

[<Fact>]
let ``the route table is valid`` () =
    Assert.True(Result.isOk (Routes.define ()))

[<Fact>]
let ``parse (format view) is the view, for every view`` () =
    for view in views do
        match Routes.format routing view with
        | Ok location -> Assert.Equal<Result<View, RouteError>>(Ok view, Routes.parse routing location)
        | Error problem -> failwith $"{view} has no location: %A{problem}"

[<Fact>]
let ``format (parse url) is the canonical url, and an unknown url is a typed not-found`` () =
    Assert.Equal<Result<string, BuildError>>(Ok "/", Routes.format routing Home)

    for path in generatedPaths 500 do
        match Routes.parse routing path with
        | Ok view -> Assert.Equal<Result<string, BuildError>>(Ok path, Routes.format routing view)
        | Error RouteError.NotFound -> ()
        | Error other -> failwith $"{path}: %A{other}"

[<Fact>]
let ``a deep link is adopted without a push and replaced by its canonical form`` () =
    let state, view, effect = Routes.adopt routing Navigation.initial "/"
    Assert.Equal<Result<View, RouteError>>(Ok Home, view)
    Assert.Equal(None, effect)
    Assert.Equal(Some "/", state.Current)

    let _, _, corrected = Routes.adopt routing Navigation.initial "/?undeclared=1"
    Assert.Equal(Some(NavigationEffect.Replace "/"), corrected)

[<Fact>]
let ``navigation pushes, refinement replaces, and the current place is no move`` () =
    let elsewhere = { Current = Some "/sign-in" }

    match Routes.navigate routing elsewhere Home with
    | Ok(_, effect) -> Assert.Equal(Some(NavigationEffect.Push "/"), effect)
    | Error problem -> failwith $"%A{problem}"

    match Routes.refine routing elsewhere Home with
    | Ok(_, effect) -> Assert.Equal(Some(NavigationEffect.Replace "/"), effect)
    | Error problem -> failwith $"%A{problem}"

    match Routes.navigate routing { Current = Some "/" } Home with
    | Ok(_, effect) -> Assert.Equal(None, effect)
    | Error problem -> failwith $"%A{problem}"

[<Fact>]
let ``sign-in keeps the target and returns to it, never outside the application`` () =
    match Routes.signInFor routing "/" with
    | Ok location -> Assert.StartsWith("/sign-in?returnTo=", location)
    | Error problem -> failwith $"%A{problem}"

    Assert.Equal("/", Routes.afterSignIn routing (ReturnTo.capture routing.Table "/"))
    Assert.Equal("/", Routes.afterSignIn routing (Some "//evil.example/"))
    Assert.Equal("/", Routes.afterSignIn routing None)

[<Fact>]
let ``copy link is the absolute hash url of the canonical location`` () =
    let page = { Origin = "https://example.org"; Path = "/app/"; Query = ""; Hash = "#/" }
    Assert.Equal("https://example.org/app/#/", Routes.share page "/")

[<Fact>]
let ``the committed route inventory is the table's Inventory.render output, byte for byte`` () =
    let rec find (directory: DirectoryInfo) =
        let candidate = Path.Combine(directory.FullName, ".echelon", "routes.json")

        if File.Exists candidate then candidate
        else
            match directory.Parent with
            | null -> failwith ".echelon/routes.json not found above the test output"
            | parent -> find parent

    let committed = File.ReadAllText(find (DirectoryInfo AppContext.BaseDirectory))
    Assert.Equal(Routes.inventory routing, committed)
"""

    /// `Inventory.render LocationMode.Hash` of the Limen.Routing table above,
    /// byte for byte; the generated inventory test keeps the two equal.
    let webLimenRouteInventory =
        """{
  "home": "home",
  "legacy": [],
  "mode": "hash",
  "notFound": "notFound",
  "routes": [
    {
      "guards": [],
      "name": "home",
      "params": [],
      "pattern": "/",
      "requires": [],
      "returnTarget": true
    },
    {
      "guards": [],
      "name": "signIn",
      "params": [
        {
          "default": null,
          "in": "query",
          "name": "returnTo",
          "required": false,
          "type": "string",
          "values": null
        }
      ],
      "pattern": "/sign-in",
      "requires": [],
      "returnTarget": false
    },
    {
      "guards": [],
      "name": "notFound",
      "params": [
        {
          "default": null,
          "in": "path",
          "name": "rest",
          "required": false,
          "type": "string",
          "values": null
        }
      ],
      "pattern": "/{*rest}",
      "requires": [],
      "returnTarget": false
    }
  ],
  "schema": "echelon.routes/v1",
  "signIn": "signIn"
}
"""

    /// The web application's deep-linking requirements, as a checklist the
    /// application's agent works through (Praxis SAF-URL-1..10).
    let private webUrlRequirements =
        """# URL-addressable state (deep linking)

Status: **Required** for this application. The canonical text is
[Praxis `requirements/SHARED-APPLICATION-FOUNDATIONS.md`](https://github.com/kemiller2002/praxis/blob/main/requirements/SHARED-APPLICATION-FOUNDATIONS.md)
("URL-addressable state (deep linking)", SAF-URL-1..10). Limen 0.9.0
implements it (`@echelon-foundry/limen/routing`, `EchelonFoundry.Limen.Routing`;
LCP-088..112, DF-LIMEN-2026-0006).

Navigable state means the screen or route, entity IDs, and view parameters
such as the selected date or period, filters, sort, search, tab and page. It
lives in the URL, so a copied URL opens the same view in another browser.

## Checklist

- [ ] **SAF-URL-1** The URL is the source of truth. A cold load of a copied
      URL reproduces the view, and sign-in returns to the target.
- [ ] **SAF-URL-2** IDs are path parameters and view parameters are query
      parameters, typed (`string`, `int`, `bool`, `date`, `month`, `enum`,
      `set`). The canonical form has declared parameters only, in
      declaration order, with defaults omitted, sets sorted and
      de-duplicated, and `%20` with upper-case hex.
- [ ] **SAF-URL-3** Navigation pushes history and refinement replaces it.
      Back, Forward and reload restore the view from the URL alone.
- [ ] **SAF-URL-4** An unknown, deleted or forbidden ID shows not found or
      not permitted, with a way back. The page is never blank and never
      shows another record.
- [ ] **SAF-URL-5** No secrets, tokens or sensitive personal or financial
      data in any URL. Limen's reserved parameter names are refused. No
      transient UI state goes in the URL.
- [ ] **SAF-URL-6** Hash routes (`index.html#/...`), relative links and no
      `<base href>`, so a reloaded deep link never 404s on GitHub Pages.
- [ ] **SAF-URL-7** Renamed routes keep their old URLs as legacy redirects.
- [ ] **SAF-URL-8** `.echelon/routes.json` (`echelon.routes/v1`) lists every
      addressable view and stays current with the route table.
- [ ] **SAF-URL-9** One pure parse/format codec with round-trip property
      tests (`src/engine/Routes.fs` until Limen 0.9.0, then `Limen.Routing`).
- [ ] **SAF-URL-10** A Copy link action wherever sharing is natural.

## Verification

`praxis foundations verify` (the `routing` capability in
`.echelon/foundations.json`) checks the inventory on every pull request.
Until the application can install Limen 0.9.0, it reports Limen routing as
pending (`ECHELON-FND-ROUTING-005`), which is not a failure.
"""

    let private foundationManifest (webApplication: bool) (projectName: string) (manifest: ProjectManifest) =
        let capabilities = JsonObject()

        let addCapability (id: string) (configure: JsonObject -> unit) =
            let node = JsonObject()
            let request = requestedComponent id manifest
            node["required"] <- JsonValue.Create(request |> Option.exists _.Required)

            resolvedVersion id manifest
            |> Option.iter (fun (version: string) -> node["version"] <- JsonValue.Create version)

            configure node
            capabilities[id] <- node

        addCapability "aegis" (fun node -> node["boundaryManifest"] <- JsonValue.Create "aegis-boundaries.json")
        addCapability "forma" ignore

        // The frozen Indy Init environment's foundations record Folio 0.3.0's
        // release asset; later Praxis foundations schemas forbid the key.
        addCapability "folio" (fun node ->
            match resolvedVersion "folio" manifest with
            | Some("0.3.0" as version) ->
                Registry.tryFind "folio"
                |> Option.bind (fun definition -> definition.ReleaseArtifacts |> Map.tryFind version)
                |> Option.iter (fun url -> node["releaseArtifact"] <- JsonValue.Create url)
            | _ -> ())

        addCapability "limen" ignore
        addCapability "ordo" ignore
        // Exactly the capabilities of Praxis' echelon-foundations-v1 schema
        // (plus routing, below, for a web application), which forbids any
        // other key. Percepta verifies through its own
        // repository lifecycle (percepta-repo verify), not the foundations.
        addCapability "praxis" ignore

        // URL-addressable state (Praxis SAF-URL-1..10, Praxis 3.9.0 and later):
        // every web application publishes its route inventory and, from
        // Limen 0.9.0, routes through Limen. A static (GitHub Pages) site
        // uses hash routes (DF-LIMEN-2026-0006).
        if webApplication then
            let routing = JsonObject()
            routing["required"] <- JsonValue.Create true
            routing["hosting"] <- JsonValue.Create "static"
            routing["inventory"] <- JsonValue.Create RouteInventoryPath
            capabilities["routing"] <- routing

        let root = JsonObject()
        root["schemaVersion"] <- JsonValue.Create 1
        root["application"] <- JsonValue.Create projectName
        root["capabilities"] <- capabilities
        root.ToJsonString(JsonSerializerOptions(WriteIndented = true, IndentSize = 2)) + "\n"

    let private aegisBoundaryManifest (projectName: string) =
        let root = JsonObject()
        root["schema"] <- JsonValue.Create "aegis/boundaries/v1"
        root["application"] <- JsonValue.Create projectName

        let boundaries = JsonArray()

        let startup = JsonObject()
        startup["name"] <- JsonValue.Create "Configuration and startup"
        startup["kind"] <- JsonValue.Create "startup"
        startup["owner"] <- JsonValue.Create "application"
        startup["codes"] <- JsonArray(JsonValue.Create "AEGIS.CONFIG.INVALID_CONFIGURATION")
        startup["guarded"] <- JsonValue.Create true
        boundaries.Add startup

        let limen = JsonObject()
        limen["name"] <- JsonValue.Create "Limen interop"
        limen["kind"] <- JsonValue.Create "ui-interop"
        limen["owner"] <- JsonValue.Create "application"
        limen["codes"] <- JsonArray(JsonValue.Create "AEGIS.LIMEN.INTEROP_FAILED")
        limen["guarded"] <- JsonValue.Create false
        boundaries.Add limen

        root["boundaries"] <- boundaries
        root.ToJsonString(JsonSerializerOptions(WriteIndented = true, IndentSize = 2)) + "\n"

    let private operationalFile projectName =
        let ns = identifier projectName

        $"namespace {ns}.Engine\n\nopen Aegis\n\nmodule Operational =\n    let aegis = Aegis.configure {jsonString projectName} None [ Sinks.standardError ]\n\n    let validateConfiguration () =\n        Bootstrap.validate None aegis\n"

    let private agentEntryFile (manifest: ProjectManifest) =
        manifest.Execution
        |> Option.bind (fun execution ->
            execution.ContractPath
            |> Option.filter (String.IsNullOrWhiteSpace >> not)
            |> Option.map (fun contractPath ->
                let mission =
                    execution.Mission
                    |> Option.filter (String.IsNullOrWhiteSpace >> not)
                    |> Option.defaultValue "Execute the project contract and prove completion through repository evidence."

                "AGENTS.md",
                $"# Agent Entry\n\nThis repository was initialized by Conditor.\n\n## Canonical execution contract\n\nRead and obey `{contractPath}` before implementation.\n\n## Mission\n\n{mission}\n\n## Rules\n\n- Treat the contract and its referenced normative documents as authoritative.\n- Do not invent architecture decisions that the contract classifies as locked, experimental, or deferred.\n- Use installed lifecycle/component tooling rather than copying framework implementations.\n- Completion requires deterministic verification and repository evidence, not an agent completion statement.\n" ))

    let private markdownRequirementList (manifest: ProjectManifest) =
        match manifest.Requirements with
        | [] -> "- none declared"
        | requirements ->
            requirements
            |> List.map (fun requirement -> $"- `{requirement.Id}`: `{requirement.TargetPath}`")
            |> String.concat "\n"

    let private contractPathText (manifest: ProjectManifest) =
        manifest.Execution
        |> Option.bind _.ContractPath
        |> Option.filter (String.IsNullOrWhiteSpace >> not)
        |> Option.defaultValue "none declared"

    /// Where the Ordo baseline routes its first semantic area, per scaffold
    /// kind: the code location and the composition root it names.
    type private BaselineLocations =
        { SemanticArea: string
          CompositionRoot: string
          BoundaryChecks: string
          Placeholder: string }

    let private webBaselineLocations =
        { SemanticArea = "src/engine/"
          CompositionRoot = "src/kernel/bootstrap.ts"
          BoundaryChecks = "installed Limen and Aegis contracts where required"
          Placeholder = "The generated `src/engine/Domain.fs` state" }

    let private ordoBaselineFiles (locations: BaselineLocations) (manifest: ProjectManifest) =
        let hasOrdo =
            manifest.Components
            |> List.exists (fun request -> request.Id = "ordo" && request.Required)

        if not hasOrdo then
            []
        else
            let contractPath = contractPathText manifest
            let requirements = markdownRequirementList manifest

            let semanticMap =
                $"# Repository Semantic Map\n\nThis initial routing map was established by Conditor from accepted governing inputs. It does not infer application semantics.\n\n## Governing inputs\n\n- Canonical execution contract: `{contractPath}`\n- Accepted requirement artifacts:\n{requirements}\n\n## Semantic areas\n\n| Semantic area / feature | Purpose | Location | Manifest | Notes |\n|---|---|---|---|---|\n| Initial application mission | Establish the smallest semantic model required by the accepted contract | `{locations.SemanticArea}` | not established yet | Domain concepts, legal state, transitions, invariants, and guards are intentionally unknown until the governing inputs are interpreted. |\n\n## Repository-wide composition\n\n- Composition/root entry point: `{locations.CompositionRoot}`\n- Shared contracts: see the governing inputs above.\n- Architecture checks: installed Ordo/Praxis verification plus repository build/tests.\n- Boundary checks: {locations.BoundaryChecks}.\n\n## Areas without separate manifests\n\nNo feature manifest is generated merely to satisfy structure. Create one when the initial mission establishes a real semantic ownership boundary.\n"

            let currentState =
                $"# Current State — Conditor Baseline\n\nThis is the initial greenfield baseline. It records what Conditor can prove before application implementation begins.\n\n## Established facts\n\n- The declared Echelon capabilities were planned and installed through their supported lifecycle contracts.\n- Accepted requirement artifacts were materialized from immutable sources declared by `conditor.json`.\n- Canonical execution contract: `{contractPath}`.\n- {locations.Placeholder} is a scaffold placeholder, not a claim that the application domain has been modeled.\n\n## Accepted requirement artifacts\n\n{requirements}\n\n## Unknowns\n\n- Application domain concepts have not yet been derived.\n- Important legal state and illegal states have not yet been identified.\n- Legal transitions, invariants, guards, capabilities, and effect obligations have not yet been established.\n- Semantic feature boundaries and ownership are not yet known.\n\n## Obligations before implementation expands\n\n1. Read the canonical execution contract and its normative references.\n2. Identify the smallest domain concepts and legal state required by the first meaningful vertical behavior.\n3. Establish legal transitions, invariants, guards, capabilities, and explicit effects required by that behavior.\n4. Update `SDE-MAP.md` and create feature manifests only when real semantic ownership is known.\n5. Preserve unknowns explicitly rather than converting missing knowledge into assumptions.\n\n## Next action\n\nExecute the initial Praxis mission using the accepted governing inputs and establish the first evidence-backed Ordo semantic slice.\n"

            [ "SDE-MAP.md", semanticMap
              "context/CURRENT-STATE.md", currentState ]

    // ---------------------------------------------------------------------
    // fsharp-nuget-library: a new project-bound NuGet library repository.
    //
    // Everything the ecosystem expects of a package repository that the
    // lifecycle components themselves do not install: a buildable library
    // and test project, the foundations declaration with its CI check, a
    // build-and-test workflow, and the Registry release-contract workflow for
    // the `nuget-library` distribution class
    // (echelon-registry spec/ecosystem-release-workflow-requirements.md).
    // ---------------------------------------------------------------------

    /// The Praxis commit whose reusable foundations-verify workflow the
    /// generated CI pins: praxis#211 (WI-0079) on main, the verifier that
    /// checks the routing foundation (SAF-URL-8/9) against Limen 0.9.0's
    /// published routes schema. A declaration
    /// without routing verifies exactly as before.
    [<Literal>]
    let PraxisFoundationsRef = "aa7c7ca6a6e2cb270bdccfe117ea35ade7b0945c"

    /// The echelon-registry commit whose release-contract action and
    /// release-manifest schema the generated release workflow pins.
    [<Literal>]
    let RegistryReleaseContractRef = "abb470a2bf3cf838e4f4324c3b5c4f6fdfcfea0a"

    /// The version a fresh library declares. The release workflow treats it as
    /// "not released yet", so merging the scaffold publishes nothing.
    [<Literal>]
    let UnreleasedVersion = "0.0.0"

    let private libraryBaselineLocations (ns: string) =
        { SemanticArea = $"src/{ns}/"
          CompositionRoot = $"src/{ns}/{ns}.fsproj"
          BoundaryChecks = "installed Ordo/Praxis verification and the declared Echelon foundations"
          Placeholder = $"The generated `src/{ns}/Library.fs` value" }

    /// The NuGet identity of the library: Echelon packages publish under the
    /// `EchelonFoundry.` prefix (for example EchelonFoundry.Aegis.Core).
    let libraryPackageId (projectName: string) = "EchelonFoundry." + identifier projectName

    let private fill (tokens: (string * string) list) (template: string) =
        tokens |> List.fold (fun (text: string) (token, value) -> text.Replace(token, value)) template

    let private libraryProps =
        """<Project>
  <PropertyGroup>
    <!-- The release version. 0.0.0 means "not released yet": the release
         workflow builds, tests and packs it but never publishes it. -->
    <Version>@@VERSION@@</Version>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
  </PropertyGroup>
</Project>
"""

    let private librarySolution =
        """<Solution>
  <Folder Name="/src/">
    <Project Path="src/@@NS@@/@@NS@@.fsproj" />
  </Folder>
  <Folder Name="/tests/">
    <Project Path="tests/@@NS@@.Tests/@@NS@@.Tests.fsproj" />
  </Folder>
</Solution>
"""

    let private libraryProject (manifest: ProjectManifest) =
        let references =
            resolvedBindings manifest
            |> List.choose (fun (binding, package, version) ->
                match binding with
                | NugetReference -> Some(package, version)
                | NpmDependency -> None)
            |> List.sortBy fst
            |> List.map (fun (package, version) -> $"    <PackageReference Include=\"{package}\" Version=\"{version}\" />")

        let itemGroup =
            match references with
            | [] -> String.Empty
            | lines -> "\n  <ItemGroup>\n" + String.concat "\n" lines + "\n  </ItemGroup>"

        """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>true</IsPackable>
    <PackageId>@@PACKAGE@@</PackageId>
    <AssemblyName>@@NS@@</AssemblyName>
    <RootNamespace>@@NS@@</RootNamespace>
    <Description>@@NAME@@ (Echelon Foundry).</Description>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
  </PropertyGroup>@@ITEMS@@
  <ItemGroup>
    <Compile Include="Library.fs" />
  </ItemGroup>
</Project>
"""
        |> fill [ "@@ITEMS@@", itemGroup ]

    let private librarySource =
        """namespace @@NS@@

/// Scaffold placeholder established by Conditor. It is not a claim that the
/// library's domain has been modeled.
module Library =
    /// True once the scaffold builds; replace with the first real slice.
    let scaffoldReady = true
"""

    /// The test project is a real `dotnet test` project (xUnit, the
    /// versions Chrona and Signal pin) so test evidence reaches every TRX
    /// consumer, quality gates that read test results included.
    let private libraryTestProject =
        """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../src/@@NS@@/@@NS@@.fsproj" />
  </ItemGroup>
  <ItemGroup>
    <Compile Include="LibraryTests.fs" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.11.1" />
    <PackageReference Include="xunit" Version="2.9.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
  </ItemGroup>
</Project>
"""

    let private libraryTests =
        """module @@NS@@.Tests.LibraryTests

open Xunit

[<Fact>]
let ``scaffold builds and links the library`` () =
    Assert.True @@NS@@.Library.scaffoldReady
"""

    /// `dotnet test` exits 0 for an empty or fully skipped run, so the step
    /// also requires at least one passed test and no skipped ones.
    let private dotnetTestStep (solution: string) =
        """      - name: Test
        shell: bash
        run: |
          set -uo pipefail
          # GitHub's bash stops at a failing command, so its status is kept here.
          status=0
          output=$(dotnet test @@SOLUTION@@ -c Release --no-build 2>&1) || status=$?
          echo "$output"
          if [ "$status" -ne 0 ]; then exit "$status"; fi
          if ! echo "$output" | grep -qE 'Passed:[[:space:]]*[1-9]'; then
            echo "::error::No test passed. An empty test run is not a pass."; exit 1
          fi
          if echo "$output" | grep -qE 'Skipped:[[:space:]]*[1-9]'; then
            echo "::error::Tests were skipped. A run that skips tests is not a pass."; exit 1
          fi
"""
        |> fun step -> step.Replace("@@SOLUTION@@", solution)

    let private libraryTestStep = dotnetTestStep "@@NS@@.slnx"

    let private libraryBuildWorkflow =
        """name: Build and test

# Build the library and run its tests on every pull request and on main.
# The test step fails an empty or skipped run as well as a failing one.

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
  build-and-test:
    runs-on: ubuntu-latest
    timeout-minutes: 20
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
      - uses: actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9 # v4
        with:
          dotnet-version: "10.0.x"
      - name: Build
        run: dotnet build @@NS@@.slnx -c Release
@@TEST_STEP@@      - name: Pack
        run: dotnet pack src/@@NS@@/@@NS@@.fsproj -c Release --no-build -o dist
"""

    let private foundationsWorkflow =
        """name: Echelon foundations

# One run per ref: a push to a pull request's branch runs only through
# `pull_request`, and a newer push cancels the superseded run (Indy-init
# R7-REM-004; Rehearsal 6 ran this twice per push on every branch).
on:
  push:
    branches: [main]
  pull_request:

permissions:
  contents: read

concurrency:
  group: ${{ github.workflow }}-${{ github.ref }}
  cancel-in-progress: true

jobs:
  foundations:
    uses: kemiller2002/praxis/.github/workflows/foundations-verify.yml@@@PRAXIS_REF@@
    with:
      praxis_ref: @@PRAXIS_REF@@
"""

    let private libraryReleaseInput =
        """{
  "schema": "echelon.release-input/v1",
  "systemId": "@@SYSTEM@@",
  "distributionClass": "nuget-library",
  "executable": null,
  "compatibilityAliases": [],
  "provides": [],
  "distribution": {
    "mechanism": "nuget",
    "package": "@@PACKAGE@@",
    "url": null
  },
  "artifacts": [
    {
      "name": "@@PACKAGE@@.{version}.nupkg",
      "purpose": "package",
      "platform": null,
      "mediaType": "application/zip"
    },
    {
      "name": "checksums.txt",
      "purpose": "checksums",
      "platform": null,
      "mediaType": "text/plain"
    }
  ]
}
"""

    let private libraryReleaseWorkflow =
        """name: NuGet library release

# The Echelon release pattern for a `nuget-library` system
# (echelon-registry spec/ecosystem-release-workflow-requirements.md):
#
#   - the package is built, tested and packed once; checksums.txt holds the
#     SHA-256 of the exact bytes that ship;
#   - echelon-release.json, the echelon.release/v2 manifest, is generated by
#     the Registry's release-contract action from those same bytes and
#     validated against the Registry schema before anything is published;
#   - the package goes to nuget.org through Trusted Publishing (OIDC; no API
#     key is stored) and the same assets go to an immutable GitHub release
#     with build-provenance attestations.
#
# The version source is <Version> in Directory.Build.props. 0.0.0 means "not
# released yet": every job except publication still runs, so packaging is
# proven before the first release. A push to main that changes the version
# publishes `v<version>`; a dispatch from main publishes the current version if
# it is not out yet. A published version is never replaced.
#
# Publication needs the repository variable NUGET_USER (the nuget.org account
# that owns the Trusted Publishing policy for this repository and this
# workflow file). Without it publication fails rather than guessing.

on:
  pull_request:
    paths:
      - ".github/workflows/release.yml"
      - "release/**"
      - "Directory.Build.props"
      - "src/**"
  push:
    branches: [main]
    paths:
      - "Directory.Build.props"
      - ".github/workflows/release.yml"
      - "release/**"
  workflow_dispatch: {}

permissions:
  contents: read

concurrency:
  group: @@SYSTEM@@-release-${{ github.ref }}
  cancel-in-progress: ${{ github.event_name == 'pull_request' }}

env:
  DOTNET_CLI_TELEMETRY_OPTOUT: "1"
  # The Registry commit whose release-contract action and schema this uses.
  ECHELON_REGISTRY_REF: @@REGISTRY_REF@@

jobs:
  version:
    name: Resolve the release version
    runs-on: ubuntu-latest
    timeout-minutes: 5
    outputs:
      version: ${{ steps.read.outputs.version }}
      publishable: ${{ steps.read.outputs.publishable }}
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
      - id: read
        shell: bash
        run: |
          set -euo pipefail
          declared=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
          if ! [[ "$declared" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
            echo "::error::Directory.Build.props declares '$declared', not an X.Y.Z release version."; exit 1
          fi
          if [ "$GITHUB_EVENT_NAME" != "pull_request" ] && [ "$GITHUB_REF" != "refs/heads/main" ]; then
            echo "::error::Releases are published from main only, not $GITHUB_REF."; exit 1
          fi
          echo "version=$declared" >> "$GITHUB_OUTPUT"
          if [ "$declared" = "@@UNRELEASED@@" ]; then
            echo "publishable=false" >> "$GITHUB_OUTPUT"
          else
            echo "publishable=true" >> "$GITHUB_OUTPUT"
          fi

  build:
    name: Build, test, pack and describe the release
    needs: version
    runs-on: ubuntu-latest
    timeout-minutes: 20
    env:
      VERSION: ${{ needs.version.outputs.version }}
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
      - uses: actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9 # v4
        with:
          dotnet-version: "10.0.x"
      - name: Build
        run: dotnet build @@NS@@.slnx -c Release -p:ContinuousIntegrationBuild=true
@@TEST_STEP@@      - name: Pack
        shell: bash
        run: |
          set -euo pipefail
          mkdir -p dist/release
          dotnet pack src/@@NS@@/@@NS@@.fsproj -c Release --no-build -p:ContinuousIntegrationBuild=true -o dist/release
          test -f "dist/release/@@PACKAGE@@.${VERSION}.nupkg"
          (cd dist/release && sha256sum *.nupkg > checksums.txt)
          cat dist/release/checksums.txt

      - name: Generate the Echelon release manifest
        uses: kemiller2002/echelon-registry/actions/release-contract@@@REGISTRY_REF@@
        with:
          release-input: release/echelon.release-input.json
          artifact-dir: dist/release
          output: dist/release/echelon-release.json
          version: ${{ needs.version.outputs.version }}
          tag: v${{ needs.version.outputs.version }}
          commit: ${{ github.sha }}
          release-stage: stable

      - name: Validate the release manifest against the Registry schema
        shell: bash
        run: |
          set -euo pipefail
          python3 -m pip install --quiet --disable-pip-version-check jsonschema
          curl -fsSL "https://raw.githubusercontent.com/kemiller2002/echelon-registry/${ECHELON_REGISTRY_REF}/schemas/release-manifest-v2.schema.json" -o "$RUNNER_TEMP/release-manifest-v2.schema.json"
          python3 - "$RUNNER_TEMP/release-manifest-v2.schema.json" dist/release/echelon-release.json <<'PY'
          import json, sys, hashlib, pathlib
          from jsonschema import Draft202012Validator
          schema = json.load(open(sys.argv[1]))
          manifest = json.load(open(sys.argv[2]))
          Draft202012Validator(schema).validate(manifest)
          for artifact in manifest["artifacts"]:
              digest = hashlib.sha256(pathlib.Path("dist/release", artifact["name"]).read_bytes()).hexdigest()
              assert digest == artifact["sha256"], f"{artifact['name']}: manifest {artifact['sha256']} != file {digest}"
          print(json.dumps(manifest, indent=2))
          PY

      - uses: actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02 # v4
        with:
          name: @@SYSTEM@@-release-${{ needs.version.outputs.version }}
          path: dist/release
          if-no-files-found: error

  publish:
    name: Publish to nuget.org and GitHub
    needs: [version, build]
    if: github.event_name != 'pull_request' && needs.version.outputs.publishable == 'true'
    runs-on: ubuntu-latest
    timeout-minutes: 20
    permissions:
      contents: write
      id-token: write
      attestations: write
    env:
      VERSION: ${{ needs.version.outputs.version }}
      GH_TOKEN: ${{ github.token }}
      NUGET_USER: ${{ vars.NUGET_USER }}
    steps:
      - uses: actions/download-artifact@d3f86a106a0bac45b974a628896c90dbdf5c8093 # v4
        with:
          name: @@SYSTEM@@-release-${{ needs.version.outputs.version }}
          path: dist/release

      - name: Verify the artifacts against their checksums
        working-directory: dist/release
        run: sha256sum -c checksums.txt

      - name: Decide whether this version still needs publishing
        id: release
        shell: bash
        run: |
          set -euo pipefail
          if gh release view "v${VERSION}" --repo "$GITHUB_REPOSITORY" >/dev/null 2>&1; then
            echo "::warning::v${VERSION} is already published. Released versions are immutable; bump <Version> to publish a new build. Nothing was uploaded."
            echo "publish=false" >> "$GITHUB_OUTPUT"
          else
            if [ -z "${NUGET_USER}" ]; then
              echo "::error::Repository variable NUGET_USER is not set, so Trusted Publishing cannot be established truthfully. Nothing was published."; exit 1
            fi
            echo "publish=true" >> "$GITHUB_OUTPUT"
          fi

      - uses: actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9 # v4
        if: steps.release.outputs.publish == 'true'
        with:
          dotnet-version: "10.0.x"

      - name: NuGet login (OIDC -> short-lived API key)
        if: steps.release.outputs.publish == 'true'
        id: login
        uses: NuGet/login@8d196754b4036150537f80ac539e15c2f1028841 # v1
        with:
          user: ${{ vars.NUGET_USER }}

      - name: Push the package
        if: steps.release.outputs.publish == 'true'
        run: dotnet nuget push "dist/release/@@PACKAGE@@.${VERSION}.nupkg" --api-key "${{ steps.login.outputs.NUGET_API_KEY }}" --source https://api.nuget.org/v3/index.json

      - name: Attest build provenance
        if: steps.release.outputs.publish == 'true'
        uses: actions/attest-build-provenance@4d101475d8b20a2381f78447822ac1eab6504dd8 # v4
        with:
          subject-path: |
            dist/release/*.nupkg
            dist/release/checksums.txt
            dist/release/echelon-release.json

      - name: Create the GitHub release
        if: steps.release.outputs.publish == 'true'
        shell: bash
        run: |
          set -euo pipefail
          gh release create "v${VERSION}" --repo "$GITHUB_REPOSITORY" --target "$GITHUB_SHA" --title "@@NAME@@ v${VERSION}" \
            --notes "@@PACKAGE@@ ${VERSION} built from ${GITHUB_SHA}: the NuGet package, its SHA-256 checksums and the Echelon release manifest, each with a GitHub build-provenance attestation." \
            dist/release/*.nupkg dist/release/checksums.txt dist/release/echelon-release.json
"""

    /// Build and pack outputs never belong in the repository. The lifecycle
    /// components own the rest of .gitignore, so the scaffold adds only its
    /// own bounded region.
    let private libraryIgnores =
        "# .NET build, test and pack outputs (Conditor fsharp-nuget-library scaffold)\nbin/\nobj/\ndist/\nTestResults/\n*.nupkg\n"

    let private libraryFiles (projectName: string) (manifest: ProjectManifest) =
        let npmBindings =
            resolvedBindings manifest
            |> List.choose (fun (binding, package, _) ->
                match binding with
                | NpmDependency -> Some package
                | NugetReference -> None)

        match npmBindings with
        | _ :: _ ->
            let packages = String.Join(", ", npmBindings)
            Error
                [ $"Scaffold 'fsharp-nuget-library' binds NuGet packages only; it has no target for npm packages ({packages}). Use 'fsharp-limen-web' for a browser application." ]
        | [] ->
            let ns = identifier projectName
            let package = libraryPackageId projectName
            let system = packageSlug projectName

            let tokens =
                [ "@@NS@@", ns
                  "@@PACKAGE@@", package
                  "@@SYSTEM@@", system
                  "@@NAME@@", projectName
                  "@@VERSION@@", UnreleasedVersion
                  "@@UNRELEASED@@", UnreleasedVersion
                  "@@PRAXIS_REF@@", PraxisFoundationsRef
                  "@@REGISTRY_REF@@", RegistryReleaseContractRef ]

            let render = fill (("@@TEST_STEP@@", libraryTestStep) :: tokens)

            Ok(
                [ "Directory.Build.props", render libraryProps
                  $"{ns}.slnx", render librarySolution
                  $"src/{ns}/{ns}.fsproj", render (libraryProject manifest)
                  $"src/{ns}/Library.fs", render librarySource
                  $"tests/{ns}.Tests/{ns}.Tests.fsproj", render libraryTestProject
                  $"tests/{ns}.Tests/LibraryTests.fs", render libraryTests
                  ".echelon/foundations.json", foundationManifest false projectName manifest
                  ".github/workflows/build-and-test.yml", render libraryBuildWorkflow
                  ".github/workflows/echelon-foundations.yml", render foundationsWorkflow
                  ".github/workflows/release.yml", render libraryReleaseWorkflow
                  "release/echelon.release-input.json", render libraryReleaseInput
                  ".gitignore", libraryIgnores ]
                @ ordoBaselineFiles (libraryBaselineLocations ns) manifest
            )

    // ---------------------------------------------------------------------
    // fsharp-limen-web: a new browser application repository.
    //
    // The npm project lives at the repository root, as in Signal: the Praxis
    // foundations verifier reads the root package.json, and the pages under
    // src/kernel reach node_modules through relative paths. Beyond the
    // lifecycle components the scaffold establishes an engine test project,
    // a real-browser smoke suite, a build-and-test workflow (with the cached,
    // hang-proof Chromium install from signal#24), the foundations check, a
    // GitHub Pages deployment that stays inert until a target is chosen, and
    // the branch protection those checks back.
    // ---------------------------------------------------------------------

    /// The check runs a protected main requires: the job each scaffold
    /// workflow defines (build-and-test.yml; the reusable foundations
    /// workflow's job as echelon-foundations.yml calls it) and `validate`,
    /// the job of the praxis-validation.yml workflow `praxis init` installs.
    let webRequiredChecks =
        [ "build-and-test"; "foundations / verify-foundations"; "validate" ]

    /// A pull request merges into main only when the engine builds, its tests
    /// pass, the pages work in a browser, the foundations verify and Praxis
    /// validates. Administrators are bound too, so an agent working with the
    /// owner's credentials cannot merge around CI. No human review is needed.
    let webBranchProtection =
        { Branch = "main"
          RequiredChecks = webRequiredChecks
          StrictStatusChecks = false
          EnforceAdmins = true
          RequirePullRequest = true
          RequiredApprovingReviewCount = 0
          AllowForcePushes = false
          AllowDeletions = false }

    let private webSolution =
        """<Solution>
  <Folder Name="/src/">
    <Project Path="src/engine/App.Engine.fsproj" />
  </Folder>
  <Folder Name="/tests/">
    <Project Path="tests/App.Engine.Tests/App.Engine.Tests.fsproj" />
  </Folder>
</Solution>
"""

    let private webTestProject =
        """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../src/engine/App.Engine.fsproj" />
  </ItemGroup>
  <ItemGroup>
    <Compile Include="EngineTests.fs" />
    <Compile Include="RouteTests.fs" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.11.1" />
    <PackageReference Include="xunit" Version="2.9.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
  </ItemGroup>
</Project>
"""

    let private webEngineTests =
        """module App.Engine.Tests.EngineTests

open Xunit
open @@NS@@.Engine

[<Fact>]
let ``the scaffold engine starts uninitialized`` () =
    Assert.Equal(State.Uninitialized, State.initial)

[<Fact>]
let ``the Aegis configuration validates at startup`` () =
    Assert.True(Result.isOk (Operational.validateConfiguration ()))
"""

    let private webTsconfig =
        "{\n  \"compilerOptions\": {\n    \"target\": \"ES2022\",\n    \"module\": \"ES2022\",\n    \"moduleResolution\": \"Bundler\",\n    \"strict\": true,\n    \"noEmit\": true,\n    \"lib\": [\"ES2022\", \"DOM\"]\n  },\n  \"include\": [\"src/kernel/**/*.ts\"]\n}\n"

    /// Limen's user-owned boundary configuration. `limen init` adopts an
    /// existing file (`preserved-existing`) and never overwrites it.
    let private webLimenConfig =
        "{\n  \"configurationVersion\": 1,\n  \"boundary\": {\n    \"engine\": [\n      \"src/engine\"\n    ],\n    \"kernel\": [\n      \"src/kernel\"\n    ]\n  }\n}\n"

    /// The first Forma release of the `forma-` namespace (FORMA-NS-001):
    /// `<ef-*>` tags and `data-ef-*` attributes are `<forma-*>` and
    /// `data-forma-*` from here on.
    [<Literal>]
    let FormaNamespaceRelease = "1.0.0"

    /// The Echelon brand for Forma 1.x (EDS-ADR-002): an optional component
    /// an Echelon application declares; its CSS loads after Forma's and
    /// applies under `data-forma-brand="echelon"`.
    [<Literal>]
    let EchelonThemeComponent = "echelon-theme"

    /// The first Echelon theme release that ships the self-hosted fonts
    /// (`dist/echelon-fonts.css`) and the application layer
    /// (`dist/echelon-app.css`).
    [<Literal>]
    let EchelonThemeApplicationRelease = "1.1.0"

    /// How the scaffolded page presents Forma: the element namespace the
    /// declared Forma release styles, and the Echelon theme stylesheets that
    /// brand it, in the theme's documented load order (empty without the
    /// theme).
    type private PagePresentation =
        { Namespace: string
          ThemeStylesheets: string list }

    let private atLeast (release: string) (version: string option) =
        version
        |> Option.bind SemanticVersion.tryParse
        |> Option.exists (fun version -> SemanticVersion.tryParse release |> Option.exists (fun first -> version >= first))

    let private pagePresentation (manifest: ProjectManifest) =
        let formaNamespaced = resolvedVersion "forma" manifest |> atLeast FormaNamespaceRelease

        let themeVersion = resolvedVersion EchelonThemeComponent manifest

        let themeStylesheets =
            match formaNamespaced, themeVersion with
            | false, _
            | _, None -> []
            | true, Some _ when themeVersion |> atLeast EchelonThemeApplicationRelease ->
                [ "echelon.css"; "echelon-fonts.css"; "echelon-app.css" ]
            | true, Some _ -> [ "echelon.css" ]

        { Namespace = if formaNamespaced then "forma" else "ef"
          ThemeStylesheets = themeStylesheets }

    let private webIndexPage (manifest: ProjectManifest) =
        let presentation = pagePresentation manifest

        let htmlAttributes =
            if presentation.ThemeStylesheets.IsEmpty then String.Empty else " data-forma-brand=\"echelon\""

        let themeStylesheets =
            presentation.ThemeStylesheets
            |> List.map (fun file ->
                $"  <link rel=\"stylesheet\" href=\"../../node_modules/@echelon-foundry/echelon-theme/dist/{file}\">\n")
            |> String.concat String.Empty

        let tag = presentation.Namespace + "-button"

        $"<!doctype html>\n<html lang=\"en\"{htmlAttributes}>\n<head>\n  <meta charset=\"utf-8\">\n  <meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">\n  <link rel=\"stylesheet\" href=\"../../node_modules/@echelon-foundry/design-system/dist/all.css\">\n{themeStylesheets}  <title>Application</title>\n</head>\n<body>\n  <main>\n    <{tag}><button type=\"button\">Ready</button></{tag}>\n  </main>\n</body>\n</html>\n"

    /// Whether the project declares Folio, the package the print page loads.
    let private declaresFolio (manifest: ProjectManifest) =
        (requestedComponent "folio" manifest).IsSome

    /// The printable page, in the element namespace of the declared Forma
    /// release (`forma-` from 1.0.0, `ef-` before it). Emitted only when Folio
    /// is declared: without it the page references files that are not
    /// installed and the scaffold's own browser smoke test fails on them.
    let private webPrintPage (manifest: ProjectManifest) =
        let tag = (pagePresentation manifest).Namespace + "-print-document"

        $"<!doctype html>\n<html lang=\"en\">\n<head>\n  <meta charset=\"utf-8\">\n  <link rel=\"stylesheet\" href=\"../../node_modules/@echelon-foundry/print-components/src/styles/print.css\">\n  <script type=\"module\" src=\"../../node_modules/@echelon-foundry/print-components/src/components/register.js\"></script>\n  <title>Printable document</title>\n</head>\n<body>\n  <{tag}><main><h1>Printable document</h1></main></{tag}>\n</body>\n</html>\n"

    let private webPlaywrightConfig =
        """// Real-browser checks for the application pages.
//
// The .NET tests prove the engine decides correctly; they cannot prove a page
// loads. These tests serve the repository root (the pages reach into
// node_modules/ for Forma and Folio) and drive the pages in Chromium.
import { existsSync } from "node:fs";
import { defineConfig, devices } from "@playwright/test";

const port = 4321;
const origin = `http://127.0.0.1:${port}`;

// Some environments ship a Chromium that Playwright did not download itself.
// Where that binary exists it is used as-is; everywhere else Playwright
// resolves its own, so CI needs no special case.
const preinstalledChromium = "/opt/pw-browsers/chromium";
const launchOptions = existsSync(preinstalledChromium) ? { executablePath: preinstalledChromium } : {};

export default defineConfig({
  testDir: "./tests/browser",
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 60_000,
  reporter: process.env.CI ? [["github"], ["list"]] : [["list"]],
  use: { baseURL: origin, trace: "retain-on-failure" },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"], launchOptions } }],
  webServer: {
    command: `python3 -m http.server ${port} --bind 127.0.0.1`,
    url: `${origin}/src/kernel/index.html`,
    reuseExistingServer: !process.env.CI,
    timeout: 60_000
  }
});
"""

    /// The opted-in (`scaffold.testEnvironment: true`) test-environment
    /// contract: the one place the scaffold's test port, base URL and browser
    /// path are written (CON-375). It is a seed like every scaffold file.
    let private webTestEnvironmentContract =
        """{
  "schema": "conditor.test-environment/v1",
  "application": { "endpoint": null },
  "test": {
    "baseUrl": "http://127.0.0.1:4321/",
    "baseUrlVariable": null,
    "port": 4321,
    "portVariable": null,
    "readinessPath": "src/kernel/index.html"
  },
  "build": { "configuration": "source", "command": null },
  "runtime": { "configuration": "default", "environment": {} },
  "artifact": {
    "path": "src/kernel",
    "servedAt": "src/kernel/",
    "identityPath": "index.html",
    "buildInfo": null,
    "sha256": null,
    "sha256Variable": null
  },
  "fixtures": [],
  "browsers": [
    {
      "name": "chromium",
      "executable": "/opt/pw-browsers/chromium",
      "executableVariable": "CONDITOR_CHROMIUM_PATH",
      "revision": null
    }
  ],
  "diagnostics": { "path": "TestResults/test-environment" }
}
"""

    /// The opted-in Playwright config: the same configuration as
    /// `webPlaywrightConfig`, with every port, URL and browser path read from
    /// the contract. Reading the JSON is the only JavaScript it adds.
    let private webContractPlaywrightConfig =
        """// Real-browser checks for the application pages.
//
// The .NET tests prove the engine decides correctly; they cannot prove a page
// loads. These tests serve the repository root (the pages reach into
// node_modules/ for Forma and Folio) and drive the pages in Chromium.
//
// Every port, URL and browser path comes from conditor.test-environment.json,
// the repository's one test-environment contract. Change them there, never
// here or in a spec, and run `conditor test-env preflight` before this suite.
import { existsSync, readFileSync } from "node:fs";
import { defineConfig, devices } from "@playwright/test";

const environment = JSON.parse(readFileSync(new URL("./conditor.test-environment.json", import.meta.url), "utf8"));
const port = environment.test.port;
const origin = environment.test.baseUrl;

// Some environments ship a Chromium that Playwright did not download itself.
// Where that binary exists it is used as-is; everywhere else Playwright
// resolves its own, so CI needs no special case.
const preinstalledChromium = environment.browsers[0].executable;
const launchOptions = existsSync(preinstalledChromium) ? { executablePath: preinstalledChromium } : {};

export default defineConfig({
  testDir: "./tests/browser",
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 60_000,
  reporter: process.env.CI ? [["github"], ["list"]] : [["list"]],
  use: { baseURL: origin, trace: "retain-on-failure" },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"], launchOptions } }],
  webServer: {
    command: `python3 -m http.server ${port} --bind 127.0.0.1`,
    url: `${origin}${environment.test.readinessPath}`,
    reuseExistingServer: !process.env.CI,
    timeout: 60_000
  }
});
"""

    let private webSmokeSpecTemplate =
        """// Scaffold smoke suite: every page loads every resource it references and
// raises no script error. Extend it with the application's real journeys.
import { expect, test } from "@playwright/test";

const pages = [@@PAGES@@];

for (const path of pages) {
  test(`${path} loads every resource it references`, async ({ page }) => {
    const failures = [];
    page.on("response", (response) => {
      if (response.status() >= 400) failures.push(`${response.status()} ${response.url()}`);
    });
    page.on("requestfailed", (request) => failures.push(`failed ${request.url()}`));
    page.on("pageerror", (error) => failures.push(`script error: ${error.message}`));

    await page.goto(`/${path}`);
    await page.waitForLoadState("networkidle");

    expect(failures).toEqual([]);
  });
}

test("the application page renders its first control", async ({ page }) => {
  await page.goto("/src/kernel/index.html");
  await expect(page.getByRole("button", { name: "Ready" })).toBeVisible();
});
"""

    /// The pages the smoke suite loads: the application page, and the print
    /// page when the project declares Folio (the only case it is emitted).
    let private webSmokeSpec (printPage: bool) =
        let pages =
            if printPage then "\"src/kernel/index.html\", \"src/kernel/print.html\"" else "\"src/kernel/index.html\""

        webSmokeSpecTemplate.Replace("@@PAGES@@", pages)

    /// Installs from the lockfile when one is committed. A fresh scaffold has
    /// none until the first `npm install`; the step then says so loudly.
    let private npmInstallStep =
        """      - name: Install npm dependencies
        shell: bash
        run: |
          if [ -f package-lock.json ]; then
            npm ci
          else
            echo "::warning::package-lock.json is not committed; installing without a lockfile. Commit it so every run installs the same tree."
            npm install --no-audit --no-fund
          fi
"""

    /// The Chromium setup both browser workflows share: cached by Playwright
    /// version, never `--with-deps`, OS libraries proved present offline.
    let private chromiumSteps =
        """      # Chromium is never installed with `--with-deps`: that runs `sudo
      # apt-get update` on every run, and apt has no overall deadline, so an
      # unanswered mirror hung browser suites until the six-hour job limit
      # (signal#21, signal#22, summa#21; fixed in signal#24). The browser is
      # cached under the installed Playwright version (which fixes the
      # browser build), and the OS libraries are proved present offline.
      - name: Resolve the installed Playwright version
        id: playwright
        run: echo "version=$(node -p "require('./node_modules/playwright-core/package.json').version")" >> "$GITHUB_OUTPUT"

      # A stalled cache download falls back to a fresh browser download
      # after two minutes instead of the default ten.
      - name: Restore the Chromium build for that version
        id: chromium-cache
        uses: actions/cache@0057852bfaa89a56745cba8c7296529d2fc39830 # v4
        env:
          SEGMENT_DOWNLOAD_TIMEOUT_MINS: "2"
        with:
          path: ~/.cache/ms-playwright
          key: playwright-chromium-${{ runner.os }}-${{ runner.arch }}-${{ steps.playwright.outputs.version }}

      - name: Download Chromium for the browser suite
        if: steps.chromium-cache.outputs.cache-hit != 'true'
        timeout-minutes: 5
        run: npx playwright install chromium

      # `ldd` proves offline that every shared library the Chromium binaries
      # link against is on the runner. Only when a future runner image drops
      # one does apt run at all, with per-request timeouts, retries and an
      # overall deadline, and the result is checked again. A missing library
      # fails the step by name; it can no longer hang.
      - name: Verify Chromium's OS libraries
        timeout-minutes: 8
        run: |
          missing_libraries() {
            find ~/.cache/ms-playwright -type f \( -name chrome -o -name chrome-headless-shell \) -print0 \
              | xargs -0 --no-run-if-empty ldd \
              | awk '/not found/ { print $1 }' \
              | sort -u
          }

          missing="$(missing_libraries)"
          if [ -n "$missing" ]; then
            echo "::warning::Runner image lacks Chromium libraries: $(echo $missing). Installing Chromium's OS dependencies."
            printf '%s\n' 'Acquire::Retries "3";' 'Acquire::http::Timeout "30";' 'Acquire::https::Timeout "30";' \
              | sudo tee /etc/apt/apt.conf.d/99-bounded-network > /dev/null
            timeout 300 npx playwright install-deps chromium \
              || echo "::error::Installing Chromium's OS dependencies failed or took longer than five minutes."
          fi

          still_missing="$(missing_libraries)"
          if [ -n "$still_missing" ]; then
            echo "::error::Chromium cannot start; missing shared libraries: $(echo $still_missing)"
            exit 1
          fi
          echo "Every shared library Chromium links against is present."

"""

    let private webBuildWorkflow =
        """name: Build and test

# Every pull request and every push to main builds the F# engine and runs its
# tests, type-checks the browser kernel, and drives the pages in a real
# browser. Branch protection requires this job (.github/branch-protection.json).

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
  build-and-test:
    runs-on: ubuntu-latest
    # A normal run takes a few minutes. Anything that stalls fails here
    # instead of holding a runner for the six-hour default.
    timeout-minutes: 20
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
      - uses: actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9 # v4
        with:
          dotnet-version: "10.0.x"
      - uses: actions/setup-node@49933ea5288caeca8642d1e84afbd3f7d6820020 # v4
        with:
          node-version: "22"

      # Warnings are errors (Directory.Build.props), so this also gates
      # warning regressions.
      - name: Build
        run: dotnet build App.slnx -c Release
@@TEST_STEP@@@@NPM_INSTALL@@
      - name: Type-check the browser kernel
        run: npm run check

@@CHROMIUM_STEPS@@      - name: Verify the pages in a real browser
        run: npx playwright test

      - name: Upload browser traces on failure
        if: failure()
        uses: actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02 # v4
        with:
          name: playwright-traces
          path: test-results/
          retention-days: 7
"""

    /// Tier 3 (Indy-init R7-REM-004): one pinned release candidate, verified
    /// by a run nothing else can cancel. Tier 1 is build-and-test on every
    /// pull request and push to main, superseded runs cancelled.
    let private candidateAcceptanceWorkflow =
        """name: Candidate acceptance

# Tier 3 of the CI (Indy-init R7-REM-004). Verifies one release candidate,
# pinned by its full SHA on main. It runs only when dispatched, never on a
# push, and its concurrency group is the candidate itself: development
# commits cannot cancel or starve it, and two candidates never cancel each
# other. Tier 1 (build-and-test) gives fast feedback on every pull request
# and push to main, cancelling superseded runs; this workflow repeats it on
# exactly the candidate's tree and records which SHA it verified.
# `conditor ci-policy check` enforces these shapes (CIP-001..CIP-007).

on:
  workflow_dispatch:
    inputs:
      candidate:
        description: Full 40-character SHA of the release candidate on main
        required: true
        type: string

permissions:
  contents: read

concurrency:
  group: candidate-acceptance-${{ inputs.candidate }}
  cancel-in-progress: false

jobs:
  pin:
    runs-on: ubuntu-latest
    timeout-minutes: 5
    outputs:
      sha: ${{ steps.pin.outputs.sha }}
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
        with:
          fetch-depth: 0
      - name: Refuse anything but a full SHA on main
        id: pin
        env:
          CANDIDATE: ${{ inputs.candidate }}
        run: |
          if ! [[ "$CANDIDATE" =~ ^[0-9a-f]{40}$ ]]; then
            echo "::error::candidate must be a full 40-character commit SHA, got '$CANDIDATE'"
            exit 1
          fi
          if ! git merge-base --is-ancestor "$CANDIDATE" origin/main; then
            echo "::error::$CANDIDATE is not on main"
            exit 1
          fi
          echo "sha=$CANDIDATE" >> "$GITHUB_OUTPUT"

  verify:
    needs: pin
    runs-on: ubuntu-latest
    timeout-minutes: 30
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
        with:
          ref: ${{ needs.pin.outputs.sha }}
      - name: Prove the checkout is the candidate
        env:
          CANDIDATE: ${{ needs.pin.outputs.sha }}
        run: test "$(git rev-parse HEAD)" = "$CANDIDATE"
      - uses: actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9 # v4
        with:
          dotnet-version: "10.0.x"
      - uses: actions/setup-node@49933ea5288caeca8642d1e84afbd3f7d6820020 # v4
        with:
          node-version: "22"
      - name: Build
        run: dotnet build App.slnx -c Release
@@TEST_STEP@@@@NPM_INSTALL@@
      - name: Type-check the browser kernel
        run: npm run check

@@CHROMIUM_STEPS@@      - name: Verify the pages in a real browser
        run: npx playwright test

      - name: Record the verified candidate
        env:
          CANDIDATE: ${{ needs.pin.outputs.sha }}
          RUN_URL: ${{ github.server_url }}/${{ github.repository }}/actions/runs/${{ github.run_id }}
        run: |
          printf '{"schema":"conditor.candidate-verification/1","candidate":"%s","run":"%s","attempt":%s}\n' \
            "$CANDIDATE" "$RUN_URL" "${{ github.run_attempt }}" > candidate-verification.json
          cat candidate-verification.json

      - name: Upload the verification record
        uses: actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02 # v4
        with:
          name: candidate-verification-${{ needs.pin.outputs.sha }}
          path: candidate-verification.json
          retention-days: 90

      - name: Upload browser traces on failure
        if: failure()
        uses: actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02 # v4
        with:
          name: candidate-playwright-traces
          path: test-results/
          retention-days: 7
"""

    let private webDeployWorkflow =
        """name: Deploy to GitHub Pages

# The deployment target is not decided yet (Indy-init RQR-005; D-203 prefers
# GitHub Pages "where practical"). This workflow is wired but inert: it runs
# only when the repository variable DEPLOY_TARGET is `github-pages` and Pages
# is enabled with source "GitHub Actions". It deploys what `npm run build`
# writes to dist/. See DEPLOYMENT.md.

on:
  push:
    branches: [main]
  workflow_dispatch: {}

permissions:
  contents: read

concurrency:
  group: pages
  cancel-in-progress: false

jobs:
  build:
    if: vars.DEPLOY_TARGET == 'github-pages'
    runs-on: ubuntu-latest
    timeout-minutes: 15
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
      - uses: actions/setup-node@49933ea5288caeca8642d1e84afbd3f7d6820020 # v4
        with:
          node-version: "22"
@@NPM_INSTALL@@
      # Test data connection (Indy-init ODR-COMP-P13 / ODR-R10-36, an owner-approved
      # exception for a TEST deployment only). This build alone receives four
      # optional repository secrets; with CAUSA_DEPLOY_CONNECTION=1 the build writes
      # dist/deploy-connection.json so the deployed app connects to
      # REPO_OWNER/DATA_SOURCE on branch CAUSA_BRANCH with DATA_ACCESS_KEY_CAUSA.
      # The site is public: anyone can read that key from it. Use a least-privilege,
      # revocable key for a test repository only. Unset secrets are empty, and a
      # build that ignores CAUSA_DEPLOY_CONNECTION is unchanged. See DEPLOYMENT.md.
      - name: Build the site
        env:
          CAUSA_DEPLOY_CONNECTION: "1"
          REPO_OWNER: ${{ secrets.REPO_OWNER }}
          DATA_SOURCE: ${{ secrets.DATA_SOURCE }}
          CAUSA_BRANCH: ${{ secrets.CAUSA_BRANCH }}
          DATA_ACCESS_KEY_CAUSA: ${{ secrets.DATA_ACCESS_KEY_CAUSA }}
        run: npm run build

      - name: Require the site bundle
        run: |
          if [ ! -f dist/index.html ]; then
            echo "::error::npm run build must write the deployable site, including dist/index.html. See DEPLOYMENT.md."
            exit 1
          fi

      # The credential scan of what is published: any GitHub token literal fails,
      # except the one deploy key, and that only in dist/deploy-connection.json. A
      # build without the key may ship no connection. Findings name the file, never
      # the value.
      - name: Scan the site for credentials
        env:
          DATA_ACCESS_KEY_CAUSA: ${{ secrets.DATA_ACCESS_KEY_CAUSA }}
        shell: bash
        run: |
          set -uo pipefail
          pattern='gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}'
          config=dist/deploy-connection.json
          status=0
          # grep exits 1 when nothing matches. That is an answer, not a failure,
          # and GitHub's bash would stop here without saying why.
          matches() { grep "$@" || [ "$?" -eq 1 ]; }
          for f in $(grep -rlaE "$pattern" dist | grep -vxF "$config"); do
            echo "::error file=$f::a GitHub token literal is in the published site"; status=1
          done
          if [ -n "${DATA_ACCESS_KEY_CAUSA:-}" ]; then
            for f in $(grep -rlaF -- "$DATA_ACCESS_KEY_CAUSA" dist | grep -vxF "$config"); do
              echo "::error file=$f::the deploy key is outside $config"; status=1
            done
            if [ -f "$config" ]; then
              others=$(matches -oaE "$pattern" "$config" | matches -vxF -- "$DATA_ACCESS_KEY_CAUSA" | wc -l)
              if [ "$others" -ne 0 ]; then echo "::error file=$config::a credential other than the deploy key"; status=1; fi
            fi
          elif [ -f "$config" ] && grep -q '"connection"' "$config"; then
            echo "::error file=$config::a connection in a build without the deploy key"; status=1
          fi
          if [ "$status" -eq 0 ]; then echo "Credential scan: PASS"; fi
          exit "$status"

      - uses: actions/upload-pages-artifact@56afc609e74202658d3ffba0e8f6dda462b719fa # v3
        with:
          path: dist

  deploy:
    needs: build
    runs-on: ubuntu-latest
    timeout-minutes: 10
    permissions:
      pages: write
      id-token: write
    environment:
      name: github-pages
      url: ${{ steps.deployment.outputs.page_url }}
    steps:
      - id: deployment
        uses: actions/deploy-pages@d6db90164ac5ed86f2b6aed7e0febac5b3c0c03e # v4
"""

    let private webDeploymentGuide =
        """# Deployment

Conditor scaffolded a GitHub Pages deployment, `.github/workflows/deploy-pages.yml`.
It stays inert until a deployment target is chosen.

## Status

The target is not decided. The Indy-init planning set prefers GitHub Pages
"where practical" (D-203) and leaves the decision open (RQR-005). A static
Pages site cannot hold secrets: an AI provider key or an OAuth token exchange
needs a backend, which this workflow does not provide.

## Contract

- `npm run build` writes the complete deployable site to `dist/`, including
  `dist/index.html`. The scaffold defines no `build` script; add one with the
  first bundling decision.
- Every push to `main` deploys `dist/` once the workflow is enabled.
- Before publishing, the workflow scans `dist/` for GitHub token literals and
  fails on any, except the one test deploy key below, and that only in
  `dist/deploy-connection.json`.

## Test data connection (test deployments only)

Indy-init owner decision ODR-COMP-P13 (ODR-R10-36 for Rehearsal 010) allows one
exception to "credentials are never bundled", for a test deployment that holds
no secret data. The deploy build receives four optional repository secrets:

| Secret | Meaning |
|---|---|
| `REPO_OWNER` | owner of the designated test data repository |
| `DATA_SOURCE` | that repository's name |
| `CAUSA_BRANCH` | the branch the app reads and writes |
| `DATA_ACCESS_KEY_CAUSA` | a fine-grained key: contents read and write on that one repository only, short expiry, revocable |

With `CAUSA_DEPLOY_CONNECTION=1` (set only in this workflow's build step) the
application's `npm run build` writes `dist/deploy-connection.json`:

```
{"schema": "causa.deploy-connection/1",
 "connection": {"owner": "...", "repository": "...", "branch": "...", "key": "..."}}
```

and the app connects with it at load, without the user typing the key. With no
secret set the file holds only the schema and the app shows its Connect form.
The key is never committed, logged, put in a URL, error text, localStorage,
events, reports or Praxis state. **The site is public: anyone can read the key
from it.** Revoke it when the test ends. Without the owner decision, leave the
four secrets unset.

## Enable GitHub Pages

1. Settings, Pages: set the source to "GitHub Actions"
   (`gh api -X POST repos/OWNER/REPO/pages -f build_type=workflow`).
2. Set the repository variable: `gh variable set DEPLOY_TARGET --body github-pages`.
3. Push to `main`, or run the workflow from the Actions tab.

To choose another target, replace the workflow and update this file in the
same change.
"""

    /// Claude Code project settings for an unattended agent. In the `auto`
    /// permission mode the classifier still refuses destructive actions;
    /// these rules pre-approve the repository's own toolchain and pull-request
    /// flow, and let the agent merge its own pull requests once the required
    /// checks are green (the pattern the Praxis repository uses). Force pushes
    /// and repository deletion stay denied.
    let private webClaudeSettings =
        """{
  "$schema": "https://json.schemastore.org/claude-code-settings.json",
  "model": "sonnet",
  "permissions": {
    "allow": [
      "Bash(git *)",
      "Bash(gh pr *)",
      "Bash(gh run *)",
      "Bash(gh api *)",
      "Bash(dotnet *)",
      "Bash(npm *)",
      "Bash(npx *)",
      "Bash(node *)",
      "Bash(./praxis *)",
      "Bash(praxis *)",
      "Bash(ordo *)",
      "Bash(percepta-repo *)",
      "Bash(conditor *)"
    ],
    "deny": [
      "Bash(git push --force *)",
      "Bash(git push -f *)",
      "Bash(git push --force-with-lease *)",
      "Bash(gh repo delete *)",
      "Bash(gh api --method DELETE *)",
      "Bash(gh api -X DELETE *)",
      "Read(./.env)",
      "Read(./.env.*)",
      "Read(./**/.env)",
      "Read(./**/.env.*)",
      "Read(./**/node_modules/**)",
      "Read(./**/bin/**)",
      "Read(./**/obj/**)",
      "Read(./**/*.min.js)",
      "Read(./**/*.min.css)"
    ]
  },
  "autoMode": {
    "allow": [
      "$defaults",
      "Opening pull requests in this repository, pushing their branches, merging the base branch into them, and merging them without separate human review once every required check is green and the branch is conflict-free."
    ]
  }
}
"""

    let private webIgnores =
        "# Build, test, package and browser outputs (Conditor fsharp-limen-web scaffold)\nbin/\nobj/\ndist/\nTestResults/\nnode_modules/\ntest-results/\nplaywright-report/\n"

    let private webFiles (projectName: string) (manifest: ProjectManifest) (limen: string) (packageManifest: string) =
        let ns = identifier projectName

        let render =
            fill
                [ "@@CHROMIUM_STEPS@@", chromiumSteps
                  "@@TEST_STEP@@", dotnetTestStep "App.slnx"
                  "@@NPM_INSTALL@@", npmInstallStep
                  "@@PRAXIS_REF@@", PraxisFoundationsRef
                  "@@NS@@", ns ]

        // Limen.Routing when the project declares limen-fsharp 0.9.0 or later
        // (CON-293); otherwise the pure placeholder codec.
        let routesSource, routeTests, routeInventory =
            match limenRoutingVersion manifest with
            | Some _ -> webLimenRoutesSource, webLimenRouteTests, webLimenRouteInventory
            | None -> webRoutesSource, webRouteTests, webRouteInventory

        // CON-375: only a scaffold that opts in gets the contract; every other
        // repository keeps the unchanged Playwright config.
        let playwrightFiles =
            match manifest.Scaffold with
            | Some scaffold when scaffold.TestEnvironment ->
                [ "conditor.test-environment.json", webTestEnvironmentContract
                  "playwright.config.js", webContractPlaywrightConfig ]
            | _ -> [ "playwright.config.js", webPlaywrightConfig ]

        let printPage =
            if declaresFolio manifest then [ "src/kernel/print.html", webPrintPage manifest ] else []

        [ "Directory.Build.props",
          "<Project>\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <LangVersion>latest</LangVersion>\n    <Nullable>enable</Nullable>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n    <Deterministic>true</Deterministic>\n    <FSharpCoreImplicitPackageVersion>" + FSharpCoreVersion + "</FSharpCoreImplicitPackageVersion>\n  </PropertyGroup>\n</Project>\n"
          "App.slnx", webSolution
          "src/engine/App.Engine.fsproj", projectFile projectName manifest
          "src/engine/Operational.fs", operationalFile projectName
          "src/engine/Routes.fs", render routesSource
          "src/engine/Domain.fs",
          $"namespace {ns}.Engine\n\ntype State =\n    | Uninitialized\n\nmodule State =\n    let initial = Uninitialized\n"
          "tests/App.Engine.Tests/App.Engine.Tests.fsproj", webTestProject
          "tests/App.Engine.Tests/EngineTests.fs", render webEngineTests
          "tests/App.Engine.Tests/RouteTests.fs", render routeTests
          ".echelon/foundations.json", foundationManifest true projectName manifest
          "aegis-boundaries.json", aegisBoundaryManifest projectName
          RouteInventoryPath, routeInventory
          "requirements/URL-ADDRESSABLE-STATE.md", webUrlRequirements
          "package.json", packageManifest
          "tsconfig.json", webTsconfig
          "limen.config.json", webLimenConfig
          "src/kernel/bootstrap.ts", kernelBootstrap limen
          "src/kernel/index.html", webIndexPage manifest
          yield! printPage
          yield! playwrightFiles
          "tests/browser/smoke.spec.js", webSmokeSpec (declaresFolio manifest)
          ".github/workflows/build-and-test.yml", render webBuildWorkflow
          ".github/workflows/candidate-acceptance.yml", render candidateAcceptanceWorkflow
          ".github/workflows/echelon-foundations.yml", render foundationsWorkflow
          ".github/workflows/deploy-pages.yml", render webDeployWorkflow
          BranchProtection.RelativePath, BranchProtection.render webBranchProtection
          "DEPLOYMENT.md", webDeploymentGuide
          ClaudeDefaults.SettingsPath, webClaudeSettings
          ".gitignore", webIgnores ]
        @ ordoBaselineFiles webBaselineLocations manifest

    let private desiredFiles (distributions: NpmDistributions) (manifest: ProjectManifest) (scaffold: ScaffoldRequest) =
        let projectName =
            scaffold.Name
            |> Option.filter (String.IsNullOrWhiteSpace >> not)
            |> Option.defaultValue manifest.Name

        match scaffold.Kind, limenPackage manifest with
        | "fsharp-limen-web", None ->
            Error [ "Scaffold 'fsharp-limen-web' requires an embedded Limen descriptor to name the kernel's protocol package." ]
        | "fsharp-limen-web", Some limen ->
            packageJson projectName distributions manifest
            |> Result.map (fun packageManifest ->
                let files = webFiles projectName manifest limen packageManifest

                match agentEntryFile manifest with
                | Some agentFile -> agentFile :: files
                | None -> files)
        | "fsharp-nuget-library", _ ->
            libraryFiles projectName manifest
            |> Result.map (fun files ->
                let withSettings = files @ [ ClaudeDefaults.SettingsPath, ClaudeDefaults.settings ]

                match agentEntryFile manifest with
                | Some agentFile -> agentFile :: withSettings
                | None -> withSettings)
        | unknown, _ ->
            Error [ $"Unsupported scaffold kind '{unknown}'." ]
        |> Result.map (fun files -> files @ [ ClaudeDefaults.EntryPointPath, ClaudeDefaults.entryPoint ])

    let private safeFullPath target relativePath =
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

    /// The scaffold the Conditor lock records as established, if any.
    let establishedScaffold (target: string) : ScaffoldRequest option =
        let path = Path.Combine(target, ".conditor", "lock.json")

        if not (File.Exists path) then
            None
        else
            try
                let root = JsonNode.Parse(File.ReadAllText path)

                match root with
                | null -> None
                | node ->
                    match node["manifest"] with
                    | null -> None
                    | manifest ->
                        match manifest["scaffold"] with
                        | :? JsonObject as scaffold ->
                            let text (name: string) =
                                match scaffold[name] with
                                | :? JsonValue as value ->
                                    match value.TryGetValue<string>() with
                                    | true, found -> Option.ofObj found
                                    | _ -> None
                                | _ -> None

                            let testEnvironment =
                                match scaffold["testEnvironment"] with
                                | :? JsonValue as value -> value.GetValueKind() = JsonValueKind.True
                                | _ -> false

                            text "kind"
                            |> Option.map (fun kind ->
                                { Kind = kind
                                  Name = text "name"
                                  TestEnvironment = testEnvironment })
                        | _ -> None
            with _ ->
                None

    /// The scaffold's files to write. A scaffold is a seed: once the lock
    /// records it as established for this manifest, its files belong to the
    /// project, which may grow, rename or remove them. Conditor then neither
    /// recreates nor compares them, and keeps ensuring only its bounded
    /// managed regions. Before that, an existing file with other content is
    /// refused rather than overwritten.
    ///
    /// `distributions` is where npm dependency pins come from: the declared
    /// Registry authority's distributions when there is one, otherwise the
    /// embedded descriptors' (CON-367).
    let plan target (distributions: NpmDistributions) (manifest: ProjectManifest) =
        match manifest.Scaffold with
        | None -> Ok []
        | Some scaffold ->
            match desiredFiles distributions manifest scaffold with
            | Error errors -> Error errors
            | Ok desired ->
                let errors = ResizeArray<string>()
                let changes = ResizeArray<string * string>()
                let established = establishedScaffold target = Some scaffold

                for relativePath, content in desired do
                    match safeFullPath target relativePath with
                    | None ->
                        errors.Add $"Scaffold path escapes the target repository: {relativePath}"
                    | Some fullPath when relativePath = "AGENTS.md" || relativePath = "context/CURRENT-STATE.md" || relativePath = ".gitignore" ->
                        // These are shared integration surfaces. The installer owns only
                        // bounded Conditor regions and resolves current file contents at execution time.
                        changes.Add(relativePath, content)
                    | Some fullPath when relativePath = ClaudeDefaults.SettingsPath ->
                        // A shared integration surface in JSON: the installer merges
                        // Conditor's defaults into the current file at execution time,
                        // keeping every repository key and entry (DF-CON-2026-A009). A file
                        // that cannot be merged is refused before any mutation.
                        let existing = if File.Exists fullPath then Some(File.ReadAllText fullPath) else None

                        // Planned only when the merge would change the file, so a
                        // repository already at the defaults is at its declared state
                        // (upgrade's established-scaffold check, repair, re-runs).
                        match ManagedJson.ensure relativePath existing content with
                        | Error error -> errors.Add error
                        | Ok None -> ()
                        | Ok(Some _) -> changes.Add(relativePath, content)
                    | Some fullPath when relativePath = ClaudeDefaults.EntryPointPath ->
                        // A thin entry point, written only where none exists; an
                        // existing CLAUDE.md is the repository's own.
                        if not (File.Exists fullPath) then
                            changes.Add(relativePath, content)
                    | Some _ when established -> ()
                    | Some fullPath ->
                        if File.Exists fullPath then
                            let existing = File.ReadAllText fullPath

                            if normalize existing <> normalize content then
                                errors.Add
                                    $"Scaffold file '{relativePath}' already exists with different content; Conditor will not overwrite it."
                        else
                            changes.Add(relativePath, content)

                if errors.Count > 0 then
                    Error(List.ofSeq errors)
                else
                    Ok(List.ofSeq changes)
