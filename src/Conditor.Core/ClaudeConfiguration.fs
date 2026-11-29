namespace Conditor.Core

open System
open System.Text.Json
open System.Text.Json.Nodes

/// Additive merge of Conditor-managed JSON defaults into a repository-owned
/// JSON document (DF-CON-2026-A009). The repository's own content always
/// wins: every existing key, value and array entry is kept, and Conditor only
/// adds what is missing. The merge is pure, deterministic and idempotent:
/// `merge (merge e d) d = merge e d`.
module ManagedJson =
    let private sameJson (left: JsonNode | null) (right: JsonNode | null) = JsonNode.DeepEquals(left, right)

    let private clone (node: JsonNode | null) : JsonNode | null =
        match node with
        | null -> null
        | value -> value.DeepClone()

    /// `existing` with `defaults` added:
    /// - a key only in `defaults` is added;
    /// - two objects merge recursively;
    /// - two arrays are unioned: every existing entry in its order, then each
    ///   default entry the array does not already contain;
    /// - any other pair (scalars, or differing kinds) keeps the existing value.
    let rec private mergeNode (existing: JsonNode | null) (defaults: JsonNode | null) : JsonNode | null =
        match existing, defaults with
        | (:? JsonObject as current), (:? JsonObject as wanted) ->
            let result = JsonObject()

            for pair in current do
                let value =
                    if wanted.ContainsKey pair.Key then
                        mergeNode pair.Value wanted[pair.Key]
                    else
                        clone pair.Value

                result[pair.Key] <- value

            for pair in wanted do
                if not (current.ContainsKey pair.Key) then
                    result[pair.Key] <- clone pair.Value

            (result :> JsonNode | null)
        | (:? JsonArray as current), (:? JsonArray as wanted) ->
            let kept = current |> Seq.map clone |> List.ofSeq

            let added =
                wanted
                |> Seq.fold
                    (fun (acc: (JsonNode | null) list) item ->
                        if acc |> List.exists (fun present -> sameJson present item) then acc else acc @ [ clone item ])
                    kept

            (JsonArray(Array.ofList added) :> JsonNode | null)
        | _ -> clone existing

    /// The merge of two JSON objects, or None when either is not a JSON object.
    let mergeObjects (existing: JsonNode | null) (defaults: JsonNode | null) : JsonObject option =
        match existing, defaults with
        | (:? JsonObject), (:? JsonObject) ->
            match mergeNode existing defaults with
            | :? JsonObject as merged -> Some merged
            | _ -> None
        | _ -> None

    let private parseObject (text: string) : JsonNode option =
        try
            match JsonNode.Parse text with
            | :? JsonObject as root -> Some(root :> JsonNode)
            | _ -> None
        with :? JsonException ->
            None

    let private indented = JsonSerializerOptions(WriteIndented = true, IndentSize = 2)

    /// Renders a document the way Conditor writes managed JSON.
    let render (node: JsonNode) = node.ToJsonString indented + "\n"

    /// The text a managed JSON file should hold, given its current text (None
    /// when absent) and Conditor's defaults. `Ok None` means the file already
    /// contains every default and must not be rewritten; an existing file that
    /// is not a JSON object is refused, never overwritten.
    let ensure (relativePath: string) (existing: string option) (defaults: string) : Result<string option, string> =
        match parseObject defaults with
        | None -> Error $"Conditor's managed defaults for '{relativePath}' are not a JSON object."
        | Some wanted ->
            match existing with
            | None -> Ok(Some(render wanted))
            | Some text ->
                match parseObject text with
                | None ->
                    Error
                        $"'{relativePath}' exists but is not a JSON object; Conditor will not overwrite it. Fix or remove it, then re-run."
                | Some current ->
                    match mergeObjects current wanted with
                    | None -> Error $"'{relativePath}' cannot be merged with Conditor's defaults."
                    | Some merged when sameJson merged current -> Ok None
                    | Some merged -> Ok(Some(render merged))

    /// True for a repository path Conditor manages as merged JSON.
    let manages (relativePath: string) =
        relativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)

/// The versioned Claude Code defaults Conditor distributes to every governed
/// (scaffolded) repository (Praxis issue #316, DF-CON-2026-A009).
module ClaudeDefaults =
    /// The version of the defaults below. Bump it whenever they change, and
    /// record the change in the decision record.
    [<Literal>]
    let Version = "1"

    [<Literal>]
    let SettingsPath = ".claude/settings.json"

    [<Literal>]
    let EntryPointPath = "CLAUDE.md"

    /// Read denies for secrets and for generated output that is never
    /// evidence. CSV, JSONL, lockfiles, logs and generated requirements are
    /// deliberately not denied: they can be authoritative evidence.
    let readDenies =
        [ "Read(./.env)"
          "Read(./.env.*)"
          "Read(./**/.env)"
          "Read(./**/.env.*)"
          "Read(./**/node_modules/**)"
          "Read(./**/bin/**)"
          "Read(./**/obj/**)"
          "Read(./**/*.min.js)"
          "Read(./**/*.min.css)" ]

    /// The settings every governed repository receives. Merged into an
    /// existing file by `ManagedJson.ensure`, so a repository's own model,
    /// keys and permission entries are kept.
    let settings =
        let deny = JsonArray()

        for rule in readDenies do
            deny.Add(JsonValue.Create rule)

        let permissions = JsonObject()
        permissions["deny"] <- deny

        let root = JsonObject()
        root["$schema"] <- JsonValue.Create "https://json.schemastore.org/claude-code-settings.json"
        root["model"] <- JsonValue.Create "sonnet"
        root["permissions"] <- permissions
        ManagedJson.render root

    /// A thin entry point. Written only where the repository has no CLAUDE.md;
    /// an existing one is the repository's own and is never touched.
    let entryPoint =
        $"""# Claude Code entry point

Read and follow [`AGENTS.md`](AGENTS.md), this repository's canonical agent
contract. Keep rules there, not here.

Defaults distributed by Conditor (Claude defaults v{Version}):
`.claude/settings.json` selects the `sonnet` model and denies reads of
secrets (`.env`, `.env.*`) and generated output (`node_modules`, `bin`, `obj`,
minified assets). The deny list reduces noise; it is not a security boundary.
"""
