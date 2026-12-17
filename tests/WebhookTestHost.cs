using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mandrill.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tests
{
    /// <summary>
    /// A real Kestrel server with the webhook endpoints from the README, once built on the form/string APIs
    /// (<c>/legacy</c>) and twice on the stream APIs (<c>/buffered</c>, <c>/single</c>). Shared with the benchmark project.
    /// Routes are <c>/{flow}/{kind}</c> with kind message, inbound or sync; add <c>?lw=1</c> for lightweight inbound parsing.
    /// </summary>
    public sealed class WebhookTestHost : IAsyncDisposable
    {
        public const string Key = "webhook-test-key";

        private static readonly MandrillInboundParseOptions LightweightOptions = MandrillInboundParseOptions.Lightweight with { MaxBodyChars = 100_000 };

        private readonly WebApplication _app;

        private WebhookTestHost(WebApplication app, string address)
        {
            _app = app;
            Address = address.TrimEnd('/');
            Client = new HttpClient { BaseAddress = new Uri(Address), Timeout = TimeSpan.FromMinutes(5) };
        }

        public string Address { get; }
        public HttpClient Client { get; }

        public string Url(string flow, string kind, bool lightweight = false)
            => $"{Address}/{flow}/{kind}" + (lightweight ? "?lw=true" : "");

        /// <param name="raiseFormLimit">Lifts ASP.NET's 4 MB per-value form limit, as anyone receiving big inbound mail has to.</param>
        public static async Task<WebhookTestHost> StartAsync(bool raiseFormLimit, int port = 0)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(o =>
            {
                o.Limits.MaxRequestBodySize = null;
                o.Listen(IPAddress.Loopback, port);
            });
            builder.Services.Configure<FormOptions>(o =>
            {
                if (raiseFormLimit) o.ValueLengthLimit = int.MaxValue;
            });

            var app = builder.Build();
            app.MapPost("/legacy/{kind}", Legacy);
            app.MapPost("/buffered/{kind}", Buffered);
            app.MapPost("/single/{kind}", SinglePass);
            app.MapGet("/stats", Stats);

            await app.StartAsync().ConfigureAwait(false);
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new WebhookTestHost(app, address);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
        }

        public sealed record Summary(int Count, long Chars);

        private static Uri SignedUrl(HttpRequest r) => new($"{r.Scheme}://{r.Host}{r.PathBase}{r.Path}{r.QueryString}");

        private static long Size(MandrillInboundEvent e)
            => (e.Msg.Html?.Length ?? 0) + (e.Msg.Text?.Length ?? 0) + (e.Msg.RawMsg?.Length ?? 0)
               + e.Msg.Attachments.Values.Sum(a => (long)(a.Content?.Length ?? 0));

        private static Summary Summarize(IEnumerable<MandrillMessageEvent> events)
            => new(events.Count(), events.Sum(e => (long)(e.Msg?.Subject?.Length ?? 0)));

        private static Summary Summarize(IEnumerable<MandrillSyncEvent> events) => new(events.Count(), 0);

        private static Summary Summarize(IEnumerable<MandrillInboundEvent> events)
            => new(events.Count(), events.Sum(Size));

        private static async Task<Summary> Drain<T>(IAsyncEnumerable<T> events, Func<T, long> size)
        {
            var count = 0;
            long chars = 0;
            await foreach (var e in events)
            {
                count++;
                chars += size(e);
            }
            return new Summary(count, chars);
        }

        // the "before" flow: ReadFormAsync, form as a dictionary, then string parsing
        private static async Task<IResult> Legacy(HttpRequest request, string kind, CancellationToken ct, bool lw = false)
        {
            if (!request.Headers.TryGetValue(MandrillWebHook.SignatureHeader, out var signature)) return Results.Unauthorized();

            IFormCollection form;
            try
            {
                form = await request.ReadFormAsync(ct);
            }
            catch (InvalidDataException)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var body = form["mandrill_events"].ToString();
            if (body == "[]") return Results.Accepted();

            if (!WebHookSignatureHelper.VerifyWebHookSignature(signature!, Key, SignedUrl(request),
                    form.ToDictionary(x => x.Key, x => x.Value.ToString())))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                return Results.Json(kind switch
                {
                    "message" => Summarize(MandrillMessageEvent.ParseMandrillEvents(body)),
                    "sync" => Summarize(MandrillSyncEvent.ParseSyncEvents(body)),
                    _ => Summarize(lw
                        ? MandrillInboundEvent.ParseMandrillEvents(body, LightweightOptions)
                        : MandrillInboundEvent.ParseMandrillEvents(body)),
                });
            }
            catch (JsonException)
            {
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }
        }

        // verify from the stream, rewind, then parse event by event
        private static async Task<IResult> Buffered(HttpRequest request, string kind, CancellationToken ct, bool lw = false)
        {
            if (!request.Headers.TryGetValue(MandrillWebHook.SignatureHeader, out var signature)) return Results.Unauthorized();

            request.EnableBuffering(bufferThreshold: 64 * 1024, bufferLimit: 256L * 1024 * 1024);

            var check = await MandrillWebHook.VerifySignatureAsync(request.Body, signature!, Key, SignedUrl(request), ct);
            if (check.IsEmpty) return Results.Accepted();
            if (!check.IsSignatureValid) return Results.StatusCode(StatusCodes.Status403Forbidden);

            request.Body.Position = 0;
            try
            {
                return Results.Json(kind switch
                {
                    "message" => await Drain(MandrillWebHook.StreamMessageEventsAsync(request.Body, ct), e => e.Msg?.Subject?.Length ?? 0),
                    "sync" => await Drain(MandrillWebHook.StreamSyncEventsAsync(request.Body, ct), _ => 0),
                    _ => await Drain(MandrillWebHook.StreamInboundEventsAsync(request.Body, lw ? LightweightOptions : null, ct), Size),
                });
            }
            catch (JsonException)
            {
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }
        }

        // hash and parse together, no rewind and no temp file
        private static async Task<IResult> SinglePass(HttpRequest request, string kind, CancellationToken ct, bool lw = false)
        {
            if (!request.Headers.TryGetValue(MandrillWebHook.SignatureHeader, out var signature)) return Results.Unauthorized();

            var url = SignedUrl(request);
            try
            {
                switch (kind)
                {
                    case "message":
                        var message = await MandrillWebHook.ReadMessageEventsAsync(request.Body, signature!, Key, url, ct);
                        return Respond(message.Verification, () => Summarize(message.Events));
                    case "sync":
                        var sync = await MandrillWebHook.ReadSyncEventsAsync(request.Body, signature!, Key, url, ct);
                        return Respond(sync.Verification, () => Summarize(sync.Events));
                    default:
                        var inbound = await MandrillWebHook.ReadInboundEventsAsync(request.Body, signature!, Key, url, lw ? LightweightOptions : null, ct);
                        return Respond(inbound.Verification, () => Summarize(inbound.Events));
                }
            }
            catch (JsonException)
            {
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }
        }

        private static IResult Respond(MandrillWebHookVerification check, Func<Summary> summarize)
        {
            if (check.IsEmpty) return Results.Accepted();
            if (!check.IsSignatureValid) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(summarize());
        }

        // process-wide numbers for the benchmark harness; sample from the server's own process
        private static IResult Stats()
        {
            var info = GC.GetGCMemoryInfo();
            using var process = Process.GetCurrentProcess();
            return Results.Json(new Dictionary<string, long>
            {
                ["allocatedBytes"] = GC.GetTotalAllocatedBytes(precise: false),
                ["heapSizeBytes"] = info.HeapSizeBytes,
                ["committedBytes"] = info.TotalCommittedBytes,
                ["lohSizeBytes"] = info.GenerationInfo.Length > 3 ? info.GenerationInfo[3].SizeAfterBytes : 0,
                ["gen0"] = GC.CollectionCount(0),
                ["gen1"] = GC.CollectionCount(1),
                ["gen2"] = GC.CollectionCount(2),
                ["peakWorkingSetBytes"] = process.PeakWorkingSet64,
            });
        }
    }
}
