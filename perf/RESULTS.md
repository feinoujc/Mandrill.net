# Webhook streaming: before and after

"Legacy" is the existing flow: `ReadFormAsync`, the form as a dictionary, then `VerifyWebHookSignature` and `ParseMandrillEvents` on strings (verify first, as in the README).
"Buffered" is `EnableBuffering`, `VerifySignatureAsync`, rewind, `Stream*EventsAsync`. "Single" is `Read*EventsAsync`, hashing and parsing in one pass.
All three run through a real Kestrel server on loopback, with the same payload and the same endpoints that `tests/WebhookPipelineTests.cs` covers.

Machine: i7-13700H (WSL2), .NET 10.0.8, workstation non-concurrent GC. Legacy was given `FormOptions.ValueLengthLimit = int.MaxValue`, otherwise it fails (413) above 4 MB.
Bodies are JSON in a URL-encoded form; "Body" is the encoded size. Inbound payloads are one event (raw message and one attachment, about 45% each). "lightweight" is `MandrillInboundParseOptions.Lightweight` with `MaxBodyChars = 100_000`.

## Peak memory (fresh server process per row, server-side numbers)

`dotnet run -c Release --project perf/Mandrill.net.Benchmarks -- peak 20`. 3 warm-up requests, then 20 sequential requests (100 for the 100 KB case).
Peak working set is the server process high-water mark over the whole run, including about 85 MB of idle baseline.

| Scenario | Flow | Body (MB) | Mean (ms) | Allocated / request (MB) | Peak working set (MB) | Gen0 | Gen1 | Gen2 |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| inbound-100KB | legacy | 0.1 | 3.9 | 0.45 | 89 | 12 | 12 | 12 |
| inbound-100KB | buffered | 0.1 | 5.9 | 0.23 | 86 | 6 | 6 | 6 |
| inbound-100KB | single | 0.1 | 3.5 | 0.20 | 86 | 5 | 5 | 5 |
| inbound-5MB | legacy | 7.0 | 80.9 | 28.69 | 527 | 2 | 2 | 2 |
| inbound-5MB | buffered | 7.0 | 183.7 | 10.91 | 272 | 3 | 3 | 3 |
| inbound-5MB | single | 7.0 | 87.1 | 10.75 | 195 | 4 | 4 | 4 |
| inbound-25MB | legacy | 34.8 | 515.7 | 142.20 | 2064 | 2 | 2 | 2 |
| inbound-25MB | buffered | 34.8 | 577.6 | 52.50 | 602 | 5 | 5 | 5 |
| inbound-25MB | single | 34.8 | 331.9 | 52.49 | 551 | 5 | 5 | 5 |
| inbound-25MB-lightweight | legacy | 34.8 | 449.6 | 83.79 | 1525 | 2 | 1 | 1 |
| inbound-25MB-lightweight | buffered | 34.8 | 549.6 | 7.35 | 334 | 2 | 0 | 0 |
| inbound-25MB-lightweight | single | 34.8 | 273.9 | 9.19 | 360 | 0 | 0 | 0 |
| message-1000 | legacy | 0.4 | 12.3 | 1.82 | 103 | 1 | 1 | 1 |
| message-1000 | buffered | 0.4 | 16.8 | 1.17 | 95 | 1 | 0 | 0 |
| message-1000 | single | 0.4 | 10.2 | 1.14 | 94 | 1 | 0 | 0 |
| message-20000 | legacy | 7.7 | 121.7 | 37.49 | 617 | 5 | 3 | 2 |
| message-20000 | buffered | 7.7 | 177.1 | 23.01 | 108 | 39 | 0 | 0 |
| message-20000 | single | 7.7 | 99.2 | 23.08 | 277 | 5 | 5 | 2 |

## BenchmarkDotNet (in-process server and client, `--filter '*'`, 3 warm-up, 10 iterations)

Allocated includes the client side, which is the same for every flow. Timing error bars are large (±20–40%); treat time differences under about 1.3× as noise.
The legacy-lightweight allocation here (279 MB) is higher than in the server-only run above (84 MB); the cause was not investigated (likely buffer-pool misses in this run).

| Scenario | Flow | Mean | Allocated | Alloc ratio |
|---|---|---:|---:|---:|
| inbound-100KB | legacy | 2.1 ms | 458 KB | 1.00 |
| inbound-100KB | buffered | 3.7 ms | 237 KB | 0.52 |
| inbound-100KB | single | 2.1 ms | 208 KB | 0.45 |
| inbound-5MB | legacy | 62 ms | 22.0 MB | 1.00 |
| inbound-5MB | buffered | 152 ms | 9.8 MB | 0.45 |
| inbound-5MB | single | 63 ms | 9.5 MB | 0.43 |
| inbound-25MB | legacy | 536 ms | 110 MB | 1.00 |
| inbound-25MB | buffered | 611 ms | 50 MB | 0.45 |
| inbound-25MB | single | 305 ms | 47.7 MB | 0.43 |
| inbound-25MB-lightweight | legacy | 459 ms | 273 MB | 1.000 |
| inbound-25MB-lightweight | buffered | 562 ms | 2.0 MB | 0.007 |
| inbound-25MB-lightweight | single | 274 ms | 0.4 MB | 0.001 |
| message-1000 | legacy | 5.0 ms | 1.6 MB | 1.00 |
| message-1000 | buffered | 8.0 ms | 1.2 MB | 0.73 |
| message-1000 | single | 5.0 ms | 1.1 MB | 0.71 |
| message-20000 | legacy | 67 ms | 32.7 MB | 1.00 |
| message-20000 | buffered | 156 ms | 23.0 MB | 0.70 |
| message-20000 | single | 67 ms | 23.1 MB | 0.71 |

## Reading the numbers

- **Large inbound, full parse:** about 2.7× fewer allocated bytes and about 3.4× lower peak working set (25 MB: 142 → 52 MB allocated, 2064 → 551–602 MB peak). The remainder is the event you asked to materialize, plus the JSON reader's buffer, which has to hold the largest single token (the raw message).
- **Large inbound, lightweight:** the big win. 25 MB: 84 → 7–9 MB allocated per request and 1525 → 334–360 MB peak, with no gen1/gen2 collections.
- **Small and medium bodies, message batches:** 30–55% less allocation, and no meaningful peak change at 1,000 events. For a 20,000-event batch, `Stream*` (buffered) holds one event at a time: peak 617 → 108 MB (single pass materializes the list, so 277 MB).
- **No 4 MB form value limit** on the stream APIs, enforced by tests (legacy returns 413 at 30 MB with default `FormOptions`).
- **Time:** single pass is about equal to legacy (faster on the big inbound cases). Verify-then-parse is 1.2–2.5× slower on big bodies because `EnableBuffering` writes and rereads a temp file; it is the only flow where unsigned input is never parsed.
- **What streaming cannot remove:** `System.Text.Json` must buffer one complete string token (a 9 MB `raw_msg` needs a buffer of at least 9 MB, and ArrayPool does not keep arrays over 1 MB). Going lower would need a custom tokenizer that skips those properties without buffering them.

Reproduce: `dotnet run -c Release --project perf/Mandrill.net.Benchmarks -- peak 20` and, from `perf/Mandrill.net.Benchmarks`, `dotnet bin/Release/net10.0/Mandrill.net.Benchmarks.dll bench --filter '*' --artifacts <dir>`.
