namespace Conditor.Core

// The NuGet configuration of a repository with a release-asset feed
// (docs/nuget-feed-contract.md). A package source mapping makes .NET search
// only the sources it names, so mapping the feed must not hide a source that
// was in use. The files .NET would merge are read at the edge (`inherited`);
// everything else is a pure function of their content. Only names of
// inherited sources are ever written: never an address or a credential.

open System
open System.IO
open System.Text
open System.Xml.Linq

module NugetConfiguration =
    /// The feed directory, relative to the repository root.
    [<Literal>]
    let FeedDirectory = "vendor/nuget"

    /// The package source key of the feed.
    [<Literal>]
    let SourceKey = "echelon-vendor"

    [<Literal>]
    let private PublicKey = "nuget.org"

    [<Literal>]
    let private PublicAddress = "https://api.nuget.org/v3/index.json"

    /// A configuration file .NET merges below the repository's own.
    type Level = { Path: string; Root: XElement }

    /// Sources in use that the mapping leaves out, by where they come from.
    type LostSources =
        { /// Declared in the repository's own file.
          Declared: string list
          /// Only inherited on this machine.
          Inherited: string list
          /// Inherited too, but with a name that cannot be written.
          Unwritable: string list }

    let noneLost = { Declared = []; Inherited = []; Unwritable = [] }

    /// A source name that can hold a credential: an address, or `user:password@`.
    /// A plain `@` is fine: Azure DevOps names feed views `feed@view`.
    let private holdsAddress (key: string) =
        let user = key.IndexOf ':'
        key.Contains "://" || (user >= 0 && user < key.LastIndexOf '@')

    /// A source name as it may be shown. Every message goes through here.
    let shownName (key: string) =
        if holdsAddress key then "(a name that may hold a credential, not shown)" else $"'{key}'"

    let shownNames (keys: string list) =
        keys |> List.map shownName |> List.distinct |> String.concat ", "

    /// Why no mapping can name a source: .NET trims the names in a mapping,
    /// but not those of the sources.
    let private unmappable (key: string) =
        if key <> key.Trim() || key = "" then
            Some "has a name that is empty or starts or ends with white space, which no mapping can match"
        else
            None

    /// Why an inherited source name cannot be written into the repository.
    let private unwritable (key: string) =
        if holdsAddress key then
            Some "is named by an address that may hold a credential"
        else
            unmappable key

    let private element (name: string) = XName.Get name

    let private attribute (name: string) (node: XElement) =
        match node.Attribute(XName.Get name) with
        | null -> None
        | value -> Some value.Value

    let private keyOf (entry: XElement) = attribute "key" entry |> Option.defaultValue ""

    let private section (name: string) (root: XElement) = root.Element(element name) |> Option.ofObj

    let private clears (name: string) (root: XElement) =
        section name root |> Option.exists (fun node -> node.Element(element "clear") |> isNull |> not)

    /// The entries .NET uses in a section. It first drops every entry equal to
    /// an earlier one, whatever its letter case, and so every <clear/> but the
    /// first; then that <clear/> drops the entries before it.
    let private active (name: string) (section: XElement option) : XElement list =
        let identity (entry: XElement) =
            let attributes = entry.Attributes() |> Seq.map (fun a -> a.Name.LocalName, a.Value.ToLowerInvariant()) |> Seq.sort |> List.ofSeq
            entry.Name.LocalName, attributes, String.Concat(entry.Nodes())

        let entries =
            section
            |> Option.map (fun node -> node.Elements() |> List.ofSeq)
            |> Option.defaultValue []
            |> List.distinctBy identity

        entries
        |> List.tryFindIndex (fun entry -> entry.Name = element "clear")
        |> Option.map (fun cleared -> entries |> List.skip (cleared + 1))
        |> Option.defaultValue entries
        |> List.filter (fun entry -> entry.Name = element name)

    /// Puts an entry first in a section, but after any <clear/>.
    let private addFirst (section: XElement) (entry: XElement) =
        match section.Elements(element "clear") |> Seq.tryLast with
        | Some clear -> clear.AddAfterSelf entry
        | None -> section.AddFirst entry

    let private isKey (expected: string) (key: string) = String.Equals(key, expected, StringComparison.OrdinalIgnoreCase)

    let private hasKey (expected: string) (entry: XElement) =
        attribute "key" entry |> Option.exists (isKey expected)

    /// Removes the entries of a key that .NET already drops. Left before a
    /// <clear/>, one can still make .NET drop or refuse its replacement.
    let private removeDropped (section: XElement) (name: string) (key: string) =
        section.Elements(element name) |> Seq.filter (hasKey key) |> List.ofSeq |> List.iter _.Remove()

    /// One name for every address of nuget.org; any other address is itself.
    let private address (value: string) =
        match Uri.TryCreate(value, UriKind.Absolute) with
        | true, uri when (uri |> Option.ofObj |> Option.exists (fun known -> Set.contains known.Host (set [ "api.nuget.org"; "www.nuget.org"; "nuget.org" ]))) -> PublicAddress
        | _ -> value

    /// .NET overwrites an earlier entry of a key with a later one of the same
    /// file, except in the farthest file that has the section: there the first
    /// one counts.
    let private withLastValue (entries: XElement list) =
        entries
        |> List.map (fun entry -> entries |> List.findBack (fun other -> keyOf other = keyOf entry))

    let private patternsOf (source: XElement) =
        source.Elements(element "package") |> Seq.choose (attribute "pattern") |> List.ofSeq

    /// What .NET makes of several files, nearest first: a <clear/> drops what
    /// comes from farther away, and of two entries with one key the nearer
    /// one counts, whole.
    let private merged (name: string) (entryName: string) (roots: XElement list) : XElement list =
        let rec collect remaining =
            match remaining with
            | [] -> []
            | root :: farther ->
                active entryName (section name root) @ (if clears name root then [] else collect farther)

        collect roots

    /// The sources of several files, nearest first.
    let private mergedSources (roots: XElement list) : XElement list =
        let rec collect remaining =
            match remaining with
            | [] -> []
            | root :: farther ->
                let entries = active "add" (section "packageSources" root)
                let isFarthest = farther |> List.forall (section "packageSources" >> Option.isNone)
                (if isFarthest then entries else withLastValue entries)
                @ (if clears "packageSources" root then [] else collect farther)

        collect roots

    let private byKey entries = entries |> List.distinctBy (fun entry -> (keyOf entry).ToLowerInvariant())

    /// Left in a mapping the user wrote, which Conditor must not later take
    /// for one it wrote itself.
    [<Literal>]
    let private UserMappingNote = "Conditor added its feed to this mapping and leaves the rest as you wrote it."

    let private hasNote (root: XElement) =
        section "packageSourceMapping" root
        |> Option.exists (fun node -> node.Nodes() |> Seq.exists (function :? XComment as comment -> comment.Value.Trim() = UserMappingNote | _ -> false))

    /// The configuration .NET uses in the repository.
    type private Effective =
        { /// Every enabled source but the feed: its key and address.
          InUse: (string * string) list
          /// .NET compares these keys with their letter case.
          Disabled: Set<string>
          /// The feed was added to a mapping the user wrote.
          UserMapping: bool
          /// The repository's own mapping: each source and its patterns.
          Own: (string * string list) list
          /// The inherited mapping entries the repository does not replace.
          InheritedMapping: (string * string list) list
          /// The whole mapping .NET inherits, replaced entries included.
          FartherMapping: (string * string list) list }

    let private effective (inherited: Level list) (root: XElement) : Effective =
        let farther = inherited |> List.map _.Root
        let disabled = merged "disabledPackageSources" "add" (root :: farther) |> List.map keyOf |> Set.ofList
        let mapping roots = merged "packageSourceMapping" "packageSource" roots |> byKey |> List.map (fun source -> keyOf source, patternsOf source)
        let own = mapping [ root ]
        let fartherMapping = if clears "packageSourceMapping" root then [] else mapping farther

        { InUse =
            mergedSources (root :: farther)
            |> byKey
            |> List.map (fun add -> keyOf add, attribute "value" add |> Option.defaultValue "" |> address)
            |> List.filter (fun (key, _) -> not (isKey SourceKey key || disabled.Contains key))
          Disabled = disabled
          UserMapping = hasNote root
          Own = own
          InheritedMapping = fartherMapping |> List.filter (fun (key, _) -> not (own |> List.exists (fst >> isKey key)))
          FartherMapping = fartherMapping }

    let private withoutFeed mapping = mapping |> List.filter (fun (key, _) -> not (isKey SourceKey key))

    /// True for a mapping in which every source, nuget.org among them, serves
    /// everything, as Conditor writes it. Any other is the user's choice.
    let private servesEverything (state: Effective) =
        let others = withoutFeed state.Own

        others |> List.exists (fst >> isKey PublicKey)
        && others |> List.forall (fun (_, patterns) -> patterns = [ "*" ])
        && (withoutFeed state.FartherMapping).IsEmpty

    /// True for a mapping Conditor wrote: that form, with the feed in it.
    let private isConditors (state: Effective) =
        servesEverything state && not state.UserMapping && state.Own |> List.exists (fst >> isKey SourceKey)

    /// The sources in use that a mapping Conditor wrote leaves out. A source
    /// with the web address of a mapped one is still searched.
    let private leftOut (state: Effective) : string list =
        if not (isConditors state) then
            []
        else
            let isMapped (key, _) = state.Own |> List.exists (fst >> isKey key)
            let searched = state.InUse |> List.filter isMapped |> List.map snd |> List.filter _.StartsWith("http", StringComparison.OrdinalIgnoreCase) |> Set.ofList

            state.InUse
            |> List.filter (fun source -> not (isMapped source || searched.Contains(snd source)))
            |> List.map fst

    let private declares (root: XElement) (key: string) =
        active "add" (section "packageSources" root) |> List.exists (hasKey key)

    let private isPublic (key, value) = isKey PublicKey key || value = PublicAddress

    /// The repository's own sources that only this machine disables. Others
    /// use them, and naming them changes nothing here.
    let private idleHere (root: XElement) (state: Effective) : string list =
        let disabled = merged "disabledPackageSources" "add" [ root ] |> List.map keyOf |> Set.ofList

        active "add" (section "packageSources" root)
        |> byKey
        |> List.map keyOf
        |> List.filter (fun key ->
            not (isKey SourceKey key || disabled.Contains key || state.InUse |> List.exists (fst >> isKey key)))

    /// An inherited mapping, made safe to commit. On a machine without it,
    /// .NET searched the repository's own sources and normally nuget.org, and
    /// must still find every package there. Naming nuget.org changes nothing
    /// here when no source has that name.
    let private copied (root: XElement) (state: Effective) : Result<(string * string list) list, string> =
        let mapping = withoutFeed state.FartherMapping
        let patternsFor key = mapping |> List.tryFind (fst >> isKey key) |> Option.map snd
        let servesAll key = patternsFor key |> Option.exists (List.contains "*")
        let publicInUse = state.InUse |> List.filter isPublic
        let named = publicInUse |> List.filter (fst >> isKey PublicKey)
        let isMirror = named |> List.exists (snd >> (<>) PublicAddress)
        let unserved = state.InUse |> List.map fst |> List.filter (fun key -> declares root key && (patternsFor key).IsNone)
        let existing = patternsFor PublicKey |> Option.defaultValue []
        let idle = idleHere root state |> List.filter (fun key -> not (isKey PublicKey key) && (patternsFor key).IsNone)
        let expectsPublic = not (clears "packageSources" root) || idleHere root state @ List.map fst named |> List.exists (isKey PublicKey)

        // Another machine knows a public feed of another name as nuget.org,
        // so nuget.org needs that feed's patterns too.
        let missing =
            publicInUse
            |> List.filter (snd >> (=) PublicAddress)
            |> List.collect (fst >> patternsFor >> Option.defaultValue [])
            |> List.except existing

        if not unserved.IsEmpty then
            Error $"leaves out {shownNames unserved}, which the repository's file declares"
        elif not expectsPublic then
            Ok(mapping @ (idle |> List.map (fun key -> key, [ "*" ])))
        elif not named.IsEmpty && not (servesAll PublicKey) then
            Error "does not let nuget.org serve every package (\"*\")"
        elif not publicInUse.IsEmpty && not (publicInUse |> List.exists (fst >> servesAll)) then
            Error $"does not let {publicInUse |> List.map fst |> shownNames}, the nuget.org feed, serve every package (\"*\")"
        elif isMirror && not missing.IsEmpty then
            Error $"sends some packages to {publicInUse |> List.map fst |> List.filter (isKey PublicKey >> not) |> shownNames} and not to nuget.org"
        else
            let patterns = existing @ missing @ (if named.IsEmpty then [ "*" ] else []) |> List.distinct
            Ok((mapping |> List.filter (fst >> isKey PublicKey >> not)) @ [ PublicKey, patterns ] @ (idle |> List.map (fun key -> key, [ "*" ])))

    /// The entries to add to the repository's mapping so that every source
    /// that was searched still is, or why the inherited mapping must not be
    /// copied. An inherited source whose name cannot be written does not stop
    /// a repository that already has its mapping.
    let private additions (root: XElement) (state: Effective) : Result<(string * string list) list, string> =
        let everything = List.map (fun key -> key, [ "*" ])

        if not state.Own.IsEmpty then
            leftOut state |> List.filter (fun key -> declares root key || (unwritable key).IsNone) |> everything |> Ok
        elif not (withoutFeed state.FartherMapping).IsEmpty then
            // Another machine may not have the inherited mapping, and there
            // the feed's own entry would leave every other package unserved.
            copied root state
        else
            let keys = (state.InUse |> List.map fst) @ idleHere root state
            let disabledHere = active "add" (section "disabledPackageSources" root) |> List.exists (hasKey PublicKey)

            // Without <clear/>, another machine normally inherits nuget.org.
            // Naming it adds no source where there is none.
            let expected = not (clears "packageSources" root || disabledHere || keys |> List.exists (isKey PublicKey))
            Ok(everything (keys @ (if expected || keys.IsEmpty then [ PublicKey ] else [])))

    /// True when the repository's file must declare nuget.org itself: nothing
    /// else is in use, so this replaces no mirror and hides no source.
    let private needsPublicSource (root: XElement) (state: Effective) =
        let alone =
            if state.Own.IsEmpty then
                (withoutFeed state.FartherMapping).IsEmpty
                && state.InUse |> List.forall (fun (key, value) -> isKey PublicKey key && value = PublicAddress)
            else
                // An earlier release put it before <clear/>, where it is dropped.
                isConditors state && state.InUse.IsEmpty && clears "packageSources" root

        alone && not (declares root PublicKey) && not (state.Disabled |> Set.exists (isKey PublicKey))

    /// The inherited file that satisfies a condition, for a message.
    let private levelWhere (inherited: Level list) (condition: XElement -> bool) =
        inherited |> List.tryFind (fun level -> condition level.Root) |> Option.map _.Path |> Option.defaultValue "NuGet.config"

    let private maps (id: string) (_, patterns: string list) =
        patterns |> List.exists (fun pattern -> String.Equals(pattern, id, StringComparison.OrdinalIgnoreCase))

    let private inheritedMappingFile inherited key id =
        levelWhere inherited (fun root ->
            active "packageSource" (section "packageSourceMapping" root)
            |> List.exists (fun source -> hasKey key source && maps id (key, patternsOf source)))

    let private disabledFeed inherited root (state: Effective) =
        if state.Disabled.Contains SourceKey then
            let holds node = active "add" (section "disabledPackageSources" node) |> List.exists (fun entry -> keyOf entry = SourceKey)
            let file = if holds root then "NuGet.config" else levelWhere inherited holds
            Some $"{file} lists package source '{SourceKey}' as disabled, so .NET would not use the feed; remove that entry"
        else
            None

    /// Why the feed cannot be set up safely in this configuration.
    let private refusal (inherited: Level list) (root: XElement) (state: Effective) (added: (string * string list) list) (packageIds: string list) =
        let taken file key id = $"{file} already maps {id} to package source {shownName key}"

        let conflicts =
            packageIds
            |> List.choose (fun id ->
                match withoutFeed state.Own |> List.tryFind (maps id), withoutFeed state.InheritedMapping |> List.tryFind (maps id) with
                | Some(key, _), _ -> Some(taken "NuGet.config" key id)
                | None, Some(key, _) -> Some(taken (inheritedMappingFile inherited key id) key id)
                | None, None -> None)

        let feedSource = active "add" (section "packageSources" root) |> withLastValue |> List.tryFind (hasKey SourceKey)
        let inheritsFeedSource =
            not (clears "packageSources" root)
            && mergedSources (inherited |> List.map _.Root) |> List.exists (hasKey SourceKey)

        // A name the repository's file already holds reveals nothing new.
        let problemOf key = if declares root key then unmappable key else unwritable key
        let badName = added |> List.map fst |> List.tryPick (fun key -> problemOf key |> Option.map (fun why -> key, why))

        match feedSource, badName with
        // The address is not shown: it can hold a password.
        | Some known, _ when attribute "value" known <> Some FeedDirectory ->
            Some $"NuGet.config already defines package source '{SourceKey}' with another address, not '{FeedDirectory}'"
        | None, _ when inheritsFeedSource ->
            let file = levelWhere inherited (fun node -> active "add" (section "packageSources" node) |> List.exists (hasKey SourceKey))
            Some $"{file} already defines package source '{SourceKey}', and the repository's own feed would hide it. In a Git worktree inside another repository, move the worktree out of that folder. Otherwise make the repository's NuGet.config stand alone: start its packageSources with <clear /><add key=\"{PublicKey}\" value=\"{PublicAddress}\" />, then add any other source it needs, and run Conditor again"
        | _ when not conflicts.IsEmpty -> Some(String.concat "; " conflicts)
        | _, Some(key, why) ->
            let holds node = active "add" (section "packageSources" node) @ active "packageSource" (section "packageSourceMapping" node) |> List.exists (hasKey key)
            let file = if holds root then "NuGet.config" else levelWhere inherited holds
            Some $"{file}: package source {shownName key} {why}. Rename it to a plain name, because Conditor writes the names of the sources in use into the repository's mapping"
        | _ -> disabledFeed inherited root state

    let private notCopied (inherited: Level list) (why: string) =
        let file =
            levelWhere inherited (fun root ->
                active "packageSource" (section "packageSourceMapping" root) |> List.exists (hasKey SourceKey >> not))

        $"The package source mapping in {file} {why}. A mapping committed from it would stop packages from restoring on other machines, and Conditor does not widen it. Write a packageSourceMapping that fits everyone into the repository's own NuGet.config, or add nuget.org with \"*\" to that file, and run Conditor again"

    /// The entries Conditor would add to the repository's mapping besides its
    /// feed: each source and its patterns. Empty when it would refuse.
    let planned (inherited: Level list) (existing: string option) : (string * string list) list =
        try
            let root =
                match existing with
                | Some text when not (String.IsNullOrWhiteSpace text) -> (XDocument.Parse text).Root |> Option.ofObj
                | _ -> Some(XElement(element "configuration"))

            root
            |> Option.map (fun root -> additions root (effective inherited root) |> Result.defaultValue [])
            |> Option.defaultValue []
        with :? Xml.XmlException ->
            []

    /// NuGet.config with the feed source and a package source mapping that
    /// sends exactly `packageIds` to the feed. Every source in use, inherited
    /// ones included, is still searched as before; the user's own mapping is
    /// kept as it is. A configuration that could take a feed package from
    /// anywhere else is refused.
    let configure (inherited: Level list) (existing: string option) (packageIds: string list) : Result<string, string> =
        try
            let document =
                match existing with
                | Some text when not (String.IsNullOrWhiteSpace text) -> XDocument.Parse(text, LoadOptions.None)
                | _ -> XDocument(XElement(element "configuration"))

            match document.Root with
            | null -> Error "NuGet.config has no root element"
            | root when root.Name.LocalName <> "configuration" -> Error "NuGet.config's root element is not <configuration>"
            | root ->
                let state = effective inherited root
                let copying = additions root state
                let added = copying |> Result.defaultValue []

                match refusal inherited root state added packageIds, copying with
                | Some problem, _ -> Error problem
                | None, Error why -> Error(notCopied inherited why)
                | None, Ok _ ->
                    let declarePublic = needsPublicSource root state

                    let child (name: string) =
                        match root.Element(element name) with
                        | null ->
                            let created = XElement(element name)
                            root.Add created
                            created
                        | found -> found

                    let sources = child "packageSources"
                    let mapping = child "packageSourceMapping"
                    let source (key: string) (value: string) = XElement(element "add", XAttribute(element "key", key), XAttribute(element "value", value))
                    let pattern (value: string) = XElement(element "package", XAttribute(element "pattern", value))

                    if not (declares root SourceKey) then
                        removeDropped sources "add" SourceKey
                        sources.Add(source SourceKey FeedDirectory)

                    if declarePublic then
                        removeDropped sources "add" PublicKey
                        let entry = source PublicKey PublicAddress
                        entry.Add(XAttribute(element "protocolVersion", "3"))
                        addFirst sources entry

                    for key, patterns in added do
                        removeDropped mapping "packageSource" key
                        mapping.Add(XElement(element "packageSource", XAttribute(element "key", key), patterns |> List.map pattern))

                    let vendor =
                        match active "packageSource" (Some mapping) |> List.tryFind (hasKey SourceKey) with
                        | Some found -> found
                        | None ->
                            removeDropped mapping "packageSource" SourceKey
                            let created = XElement(element "packageSource", XAttribute(element "key", SourceKey))
                            addFirst mapping created
                            if servesEverything state then created.AddBeforeSelf(XComment $" {UserMappingNote} ")
                            created

                    let present = patternsOf vendor |> Set.ofList

                    for id in packageIds |> List.sort do
                        if not (present.Contains id) then vendor.Add(pattern id)

                    let settings = Xml.XmlWriterSettings(Indent = true, Encoding = UTF8Encoding(false))
                    use stream = new MemoryStream()

                    do
                        use writer = Xml.XmlWriter.Create(stream, settings)
                        document.Save writer

                    Ok(Encoding.UTF8.GetString(stream.ToArray()) + "\n")
        with :? Xml.XmlException as ex ->
            Error $"NuGet.config is not valid XML (line {ex.LineNumber})"

    let private lostIn (inherited: Level list) (root: XElement) =
        let declared, elsewhere = effective inherited root |> leftOut |> List.partition (declares root)
        let writable, others = elsewhere |> List.partition (unwritable >> Option.isNone)
        { Declared = declared; Inherited = writable; Unwritable = others }

    /// The sources in use that the repository's mapping leaves out, when that
    /// mapping has the form Conditor writes.
    let lost (inherited: Level list) (text: string) : LostSources =
        try
            match (XDocument.Parse text).Root with
            | null -> noneLost
            | root -> lostIn inherited root
        with :? Xml.XmlException ->
            noneLost

    /// Problems with the repository's configuration: each package id must map
    /// to the feed and to no other source, inherited mappings included, and
    /// the file's own sources must still be searched.
    let check (inherited: Level list) (text: string) (packageIds: string list) : string list =
        try
            match (XDocument.Parse text).Root with
            | null -> [ "NuGet.config has no root element" ]
            | root ->
                let state = effective inherited root
                let feed = active "add" (section "packageSources" root) |> withLastValue |> List.tryFind (hasKey SourceKey)

                [ if feed |> Option.bind (attribute "value") <> Some FeedDirectory then
                      $"NuGet.config does not define package source '{SourceKey}' as '{FeedDirectory}'"
                  yield! disabledFeed inherited root state |> Option.toList
                  for id in packageIds do
                      match state.Own |> List.filter (maps id) |> List.map fst with
                      | [ key ] when isKey SourceKey key -> ()
                      | [] -> $"NuGet.config does not map {id} to '{SourceKey}'"
                      | keys ->
                          $"NuGet.config maps {id} to {shownNames keys}, not only '{SourceKey}'"

                      for key, _ in withoutFeed state.InheritedMapping |> List.filter (maps id) do
                          $"{inheritedMappingFile inherited key id} maps {id} to {shownName key}, not only '{SourceKey}'"
                  match (lostIn inherited root).Declared with
                  | [] -> ()
                  | names ->
                      $"NuGet.config names package sources that its mapping leaves out, so .NET no longer searches them: {shownNames names}. Run 'conditor upgrade' to map them again. .NET then looks for every package there too, except the feed's own. To keep a restriction you chose, do not run it: list the source under disabledPackageSources, or map it to its own ids only, such as \"Company.*\"." ]
        with :? Xml.XmlException as ex ->
            [ $"NuGet.config is not valid XML (line {ex.LineNumber})" ]

    // ---- Reading the files .NET merges ------------------------------------

    let private variable (name: string) =
        Environment.GetEnvironmentVariable name |> Option.ofObj |> Option.filter (String.IsNullOrWhiteSpace >> not)

    let private folder (known: Environment.SpecialFolder) = Environment.GetFolderPath known

    let private userDirectory () =
        if OperatingSystem.IsWindows() then
            let data = variable "APPDATA" |> Option.defaultWith (fun () -> folder Environment.SpecialFolder.ApplicationData)
            Path.Combine(data, "NuGet")
        else
            let home =
                variable "DOTNET_CLI_HOME"
                |> Option.orElse (variable "HOME")
                |> Option.defaultWith (fun () -> folder Environment.SpecialFolder.UserProfile)

            Path.Combine(home, ".nuget", "NuGet")

    let private machineDirectory () =
        let common =
            if OperatingSystem.IsWindows() then
                variable "ProgramFiles(x86)"
                |> Option.orElse (variable "ProgramFiles")
                |> Option.defaultWith (fun () -> folder Environment.SpecialFolder.ProgramFiles)
            else
                variable "NUGET_COMMON_APPLICATION_DATA"
                |> Option.defaultValue (if OperatingSystem.IsMacOS() then "/Library/Application Support" else "/etc/opt")

        Path.Combine(common, "NuGet", "Config")

    let private configsIn (directory: string) =
        if Directory.Exists directory then
            Directory.GetFiles(directory, "*.config") |> Array.sort |> List.ofArray
        else
            []

    /// The path without symbolic links, as .NET sees it from inside the folder.
    let rec private physical (path: string) : string =
        match Path.GetDirectoryName path with
        | null -> path
        | parent ->
            let here = Path.Combine(physical parent, Path.GetFileName path |> Option.ofObj |> Option.defaultValue "")

            match (if Directory.Exists here then DirectoryInfo(here).ResolveLinkTarget true else null) with
            | null -> here
            | link -> physical (Path.TrimEndingDirectorySeparator link.FullName)

    let private parentConfigs (target: string) =
        let rec above (directory: DirectoryInfo | null) =
            match directory with
            | null -> []
            | known ->
                let found =
                    [ "nuget.config"; "NuGet.config"; "NuGet.Config" ]
                    |> List.map (fun name -> Path.Combine(known.FullName, name))
                    |> List.tryFind File.Exists
                    |> Option.toList

                found @ above known.Parent

        above (DirectoryInfo(physical (Path.TrimEndingDirectorySeparator(Path.GetFullPath target)))).Parent

    /// What .NET writes when a user has no configuration yet.
    let private defaultUserLevel path =
        { Path = path
          Root = XElement(element "configuration", XElement(element "packageSources", XElement(element "add", XAttribute(element "key", PublicKey), XAttribute(element "value", PublicAddress)))) }

    let private readLevel (path: string) : Result<Level, string> =
        try
            match (XDocument.Load path).Root with
            | null -> Error $"{path} has no root element"
            | root -> Ok { Path = path; Root = root }
        with
        // The parser's message can quote the file, which can hold passwords.
        | :? Xml.XmlException as ex -> Error $"{path}, which .NET also reads, is not valid XML (line {ex.LineNumber})"
        | :? IOException
        | :? UnauthorizedAccessException -> Error $"{path}, which .NET also reads, cannot be read"

    /// The files .NET merges below the repository's own, nearest first: every
    /// parent directory's, the user's, then the machine's.
    let inherited (target: string) : Result<Level list, string> =
        let userDirectory = userDirectory ()
        let userFile = Path.Combine(userDirectory, "NuGet.Config")

        [ yield! parentConfigs target |> List.map readLevel
          if File.Exists userFile then readLevel userFile else Ok(defaultUserLevel userFile)
          yield! configsIn (Path.Combine(userDirectory, "config")) @ configsIn (machineDirectory ()) |> List.map readLevel ]
        |> List.fold
            (fun state level ->
                match state, level with
                | Ok levels, Ok value -> Ok(levels @ [ value ])
                | Error problem, _
                | Ok _, Error problem -> Error problem)
            (Ok [])
