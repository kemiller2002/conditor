namespace Conditor.Core

open System

/// File names that usually hold a secret. A name is a hint and nothing more:
/// no content is read.
module SecretNames =
    let private exact =
        set
            [ ".netrc"; "_netrc"; ".npmrc"; ".pypirc"; ".pgpass"; ".htpasswd"; ".git-credentials"; ".dockercfg"
              ".envrc"; "terraform.tfstate" ]

    let private extensions =
        [ ".env"; ".pem"; ".key"; ".pfx"; ".p12"; ".p8"; ".ppk"; ".jks"; ".keystore"; ".kdbx"; ".tfvars" ]

    let private examples = [ ".example"; ".sample"; ".template"; ".dist" ]
    let private directories = set [ ".ssh"; ".aws"; ".gnupg"; ".azure"; ".kube" ]
    let private privateKeys = [ "id_rsa"; "id_dsa"; "id_ecdsa"; "id_ed25519" ]
    let private words = set [ "secret"; "secrets"; "credential"; "credentials"; "password"; "passwords" ]
    let private dataFormats = set [ ""; "json"; "yml"; "yaml"; "txt"; "toml"; "ini"; "xml"; "csv"; "properties" ]

    let private endsWithAny (endings: string list) (name: string) =
        endings |> List.exists (fun ending -> name.EndsWith(ending, StringComparison.Ordinal))

    let private startsWithAny (starts: string list) (name: string) =
        starts |> List.exists (fun start -> name.StartsWith(start, StringComparison.Ordinal))

    /// `credentials.json`, `.secrets`, `client_secret_1.json`; not `secrets.md`.
    let private namesSecretData (name: string) =
        let bare = name.TrimStart '.'

        let stem, format =
            match bare.LastIndexOf '.' with
            | -1 -> bare, ""
            | dot -> bare.Substring(0, dot), bare.Substring(dot + 1)

        dataFormats.Contains format && (words.Contains stem || startsWithAny [ "client_secret" ] stem)

    /// `path` uses '/' between directories.
    let isLikely (path: string) =
        let segments = path.TrimEnd('/').ToLowerInvariant().Split '/'
        let name = Array.last segments

        if endsWithAny examples name || endsWithAny [ ".pub" ] name then
            false
        else
            exact.Contains name
            || endsWithAny extensions name
            || startsWithAny [ ".env." ] name
            || startsWithAny privateKeys name
            || namesSecretData name
            || segments |> Array.exists directories.Contains
