/// Release-asset downloads retry transient failures with bounded backoff
/// (WI-0090) and never retry an integrity mismatch.
module HttpRetryTests

open System
open System.IO
open System.Net
open System.Net.Http
open System.Threading
open System.Threading.Tasks
open Conditor.Core

/// Answers from a script, one status per request (618 is non-standard).
type private ScriptedHandler(statuses: int list, body: string) =
    inherit HttpMessageHandler()
    let mutable remaining = statuses
    member val Calls = 0 with get, set

    override this.SendAsync(_request: HttpRequestMessage, _token: CancellationToken) : Task<HttpResponseMessage> =
        this.Calls <- this.Calls + 1

        let status =
            match remaining with
            | head :: tail ->
                remaining <- tail
                head
            | [] -> 200

        let response = new HttpResponseMessage(enum<HttpStatusCode> status)
        if status = 200 then response.Content <- new StringContent(body)
        Task.FromResult response

let run (check: string -> bool -> unit) =
    let policy: HttpRetry.Policy = { MaxAttempts = 4; BaseDelay = TimeSpan.FromMilliseconds 100.0; MaxDelay = TimeSpan.FromSeconds 1.0 }
    let target = Path.Combine(Path.GetTempPath(), $"conditor-retry-{Guid.NewGuid():N}.bin")

    let attempt statuses =
        let handler = new ScriptedHandler(statuses, "payload")
        let client = new HttpClient(handler)
        let sleeps = ResizeArray<TimeSpan>()
        if File.Exists target then File.Delete target

        let result =
            try
                HttpRetry.downloadFile policy sleeps.Add client "https://example.test/asset.tgz" target
                Ok()
            with ex ->
                Error ex.Message

        handler.Calls, List.ofSeq sleeps, result

    let calls, sleeps, result = attempt [ 618; 503 ]
    check "a download that fails twice (618, 503) and then succeeds is retried to success" (result = Ok() && calls = 3)
    check "the delivered file is the successful response" (File.ReadAllText target = "payload" && not (File.Exists(target + ".partial")))
    check "backoff doubles between attempts" (sleeps = [ TimeSpan.FromMilliseconds 100.0; TimeSpan.FromMilliseconds 200.0 ])

    let calls, sleeps, result = attempt [ 500; 500; 500; 500; 500 ]
    check "a persistent failure stops after the configured attempts" (calls = 4 && sleeps.Length = 3)
    check "the final error names the URL and the attempts"
        (match result with
         | Error message -> message.Contains "https://example.test/asset.tgz" && message.Contains "after 4 attempt(s)" && message.Contains "HTTP 500"
         | Ok() -> false)
    check "a failed download leaves no destination file" (not (File.Exists target))

    let calls, _, result = attempt [ 404 ]
    check "a permanent client error is not retried" (calls = 1 && Result.isError result)

    // Retry covers the transfer only: a corrupt but successful download is
    // delivered as-is, so the caller's checksum verification still fails it.
    let calls, _, result = attempt []
    check "a successful response is never repeated" (calls = 1 && result = Ok())
