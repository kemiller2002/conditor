namespace Conditor.Core

open System
open System.IO
open System.Net
open System.Net.Http
open System.Threading

/// Bounded retry with exponential backoff for release-asset downloads.
/// Registry and GitHub downloads fail transiently (5xx, timeouts, and the
/// non-standard 618 `jwt:expired` answer). Only the transfer is retried:
/// callers verify checksums and receipts on what was downloaded, exactly as
/// before, and an integrity mismatch is never retried.
module HttpRetry =
    type Policy =
        { MaxAttempts: int
          BaseDelay: TimeSpan
          MaxDelay: TimeSpan }

    /// `CONDITOR_DOWNLOAD_ATTEMPTS` (default 4) and
    /// `CONDITOR_DOWNLOAD_BACKOFF_MS` (default 1000) configure the policy.
    let defaultPolicy () =
        let number (name: string) (fallback: int) =
            match Environment.GetEnvironmentVariable name |> Option.ofObj |> Option.map Int32.TryParse with
            | Some(true, value) when value >= 0 -> value
            | _ -> fallback

        { MaxAttempts = max 1 (number "CONDITOR_DOWNLOAD_ATTEMPTS" 4)
          BaseDelay = TimeSpan.FromMilliseconds(float (number "CONDITOR_DOWNLOAD_BACKOFF_MS" 1000))
          MaxDelay = TimeSpan.FromSeconds 30.0 }

    /// A status worth retrying: server errors, request timeout, throttling and
    /// the 618 (jwt:expired) answer. Other client errors are final.
    let isTransientStatus (status: int) =
        status >= 500 || status = 408 || status = 429

    let private isTransientFailure (ex: exn) =
        match ex with
        | :? HttpRequestException as e ->
            // Connection failures carry no status; a status is judged by value.
            not e.StatusCode.HasValue || isTransientStatus (int e.StatusCode.Value)
        | :? System.Threading.Tasks.TaskCanceledException
        | :? TimeoutException
        | :? IOException -> true
        | _ -> false

    let private delayFor (policy: Policy) (attempt: int) =
        let scaled = policy.BaseDelay.TotalMilliseconds * Math.Pow(2.0, float (attempt - 1))
        TimeSpan.FromMilliseconds(min scaled policy.MaxDelay.TotalMilliseconds)

    /// GET `url` and hand each successful response to `consume`, retrying
    /// transient failures. `sleep` is injectable for tests.
    let getWith (policy: Policy) (sleep: TimeSpan -> unit) (client: HttpClient) (url: string) (consume: HttpResponseMessage -> unit) =
        let rec attempt number =
            let outcome =
                try
                    use response = client.GetAsync(url).GetAwaiter().GetResult()

                    if response.IsSuccessStatusCode then
                        consume response
                        Ok()
                    else
                        let code = int response.StatusCode
                        Error(isTransientStatus code || code > 599, $"HTTP {code}")
                with ex when isTransientFailure ex ->
                    Error(true, ex.Message)

            match outcome with
            | Ok() -> ()
            | Error(true, _) when number < policy.MaxAttempts ->
                sleep (delayFor policy number)
                attempt (number + 1)
            | Error(transient, reason) ->
                let attempts = if transient then $"after {number} attempt(s)" else "(not retried: a permanent failure)"
                raise (HttpRequestException $"Download of {url} failed {attempts}: {reason}")

        attempt 1

    /// Download `url` to `destination` through a `.partial` file, so a failed
    /// or interrupted transfer never leaves a half-written destination.
    let downloadFile (policy: Policy) (sleep: TimeSpan -> unit) (client: HttpClient) (url: string) (destination: string) =
        let partial = destination + ".partial"

        getWith policy sleep client url (fun response ->
            use output = File.Create partial
            response.Content.CopyToAsync(output).GetAwaiter().GetResult())

        File.Move(partial, destination, true)

    /// The bytes at `url`, with the default policy.
    let getBytes (client: HttpClient) (url: string) : byte[] =
        let mutable bytes = [||]
        getWith (defaultPolicy ()) (fun delay -> Thread.Sleep delay) client url (fun response -> bytes <- response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult())
        bytes

    let download (client: HttpClient) (url: string) (destination: string) =
        downloadFile (defaultPolicy ()) (fun delay -> Thread.Sleep delay) client url destination
