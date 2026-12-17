using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mandrill.Model;
using Mandrill.Serialization;
using Xunit;

namespace Tests
{
    [Trait("Category", "serialization")]
    public class WebhookStreamTests
    {
        private const string Key = "secret-key";
        private const string Url = "https://example.com/api/webhooks/mandrill?a=1";

        /// <summary>Hands out at most <c>maxPerRead</c> bytes at a time, so escapes and multibyte chars straddle reads.</summary>
        private sealed class TrickleStream(byte[] data, int maxPerRead) : Stream
        {
            private int _position;
            public int BytesRead => _position;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => data.Length;
            public override long Position { get => _position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                var n = Math.Min(Math.Min(buffer.Length, maxPerRead), data.Length - _position);
                data.AsSpan(_position, n).CopyTo(buffer);
                _position += n;
                return n;
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
                => new(Read(buffer.Span));

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        private static string SignRaw(string toSign)
        {
            using var hmac = new System.Security.Cryptography.HMACSHA1(Utf8(Key));
            return Convert.ToBase64String(hmac.ComputeHash(Utf8(toSign)));
        }

        private static string Form(params (string Key, string Value)[] fields)
            => string.Join("&", fields.Select(f => WebUtility.UrlEncode(f.Key) + "=" + WebUtility.UrlEncode(f.Value)));

                [Theory]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("[{\"subject\":\"héllo \U0001F600 100% + more & \\\"quoted\\\"\"}]")]
        public async Task Verify_matches_the_string_api(string events)
        {
            var signature = SignRaw(Url + "mandrill_events" + events);
            var body = Utf8(Form(("mandrill_events", events)));

            Assert.True(WebHookSignatureHelper.VerifyWebHookSignature(signature, Key, Url, [KeyValuePair.Create("mandrill_events", events)]));

            foreach (var chunk in new[] { 1, 2, 3, 7, 4096 })
            {
                var result = await MandrillWebHook.VerifySignatureAsync(new TrickleStream(body, chunk), signature, Key, new Uri(Url));
                Assert.True(result.IsSignatureValid, $"chunk {chunk}");
            }
        }

        [Fact]
        public async Task Verify_large_multibyte_body_across_buffer_boundaries()
        {
            var events = "x" + string.Concat(Enumerable.Repeat("é€\U0001F600a %&=+", 60_000));
            var signature = SignRaw(Url + "mandrill_events" + events);
            var body = Utf8(Form(("mandrill_events", events)));

            var result = await MandrillWebHook.VerifySignatureAsync(new TrickleStream(body, 5000), signature, Key, new Uri(Url));

            Assert.True(result.IsSignatureValid);
            Assert.False(result.IsEmpty);
        }

        [Fact]
        public async Task Verify_sorted_fields_and_joins_repeated_values()
        {
            var body = Utf8("a=1&b=2&b=&b=3&mandrill_events=%5B%5D%2B");
            var signature = SignRaw(Url + "a1" + "b2,,3" + "mandrill_events" + "[]+");

            var result = await MandrillWebHook.VerifySignatureAsync(new TrickleStream(body, 3), signature, Key, new Uri(Url));

            Assert.True(result.IsSignatureValid);
        }

        [Fact]
        public async Task Verify_rejects_keys_out_of_order()
        {
            var body = Utf8("mandrill_events=%5B1%5D&a=1");
            var signature = SignRaw(Url + "a1" + "mandrill_events" + "[1]");

            var result = await MandrillWebHook.VerifySignatureAsync(new MemoryStream(body), signature, Key, new Uri(Url));

            Assert.False(result.IsSignatureValid);
        }

        [Fact]
        public async Task Verify_rejects_tampered_body_and_wrong_key_and_url()
        {
            var signature = SignRaw(Url + "mandrill_events[1]");
            var body = Utf8(Form(("mandrill_events", "[2]")));

            Assert.False((await MandrillWebHook.VerifySignatureAsync(new MemoryStream(body), signature, Key, new Uri(Url))).IsSignatureValid);

            var good = Utf8(Form(("mandrill_events", "[1]")));
            Assert.True((await MandrillWebHook.VerifySignatureAsync(new MemoryStream(good), signature, Key, new Uri(Url))).IsSignatureValid);
            Assert.False((await MandrillWebHook.VerifySignatureAsync(new MemoryStream(good), signature, "other", new Uri(Url))).IsSignatureValid);
            Assert.False((await MandrillWebHook.VerifySignatureAsync(new MemoryStream(good), signature, Key, new Uri("https://example.com/other"))).IsSignatureValid);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not base64!")]
        [InlineData("AAAA")]
        public async Task Verify_rejects_malformed_signature(string signature)
        {
            var body = Utf8(Form(("mandrill_events", "[]")));

            Assert.False((await MandrillWebHook.VerifySignatureAsync(new MemoryStream(body), signature, Key, new Uri(Url))).IsSignatureValid);
        }

        [Theory]
        [InlineData("mandrill_events=%5B%5D", true)]
        [InlineData("mandrill_events=%20%5B%20%5D%0A", true)]
        [InlineData("mandrill_events=", true)]
        [InlineData("other=1", true)]
        [InlineData("mandrill_events=%5B1%5D", false)]
        public async Task Verify_reports_empty_test_requests(string body, bool isEmpty)
        {
            var result = await MandrillWebHook.VerifySignatureAsync(new MemoryStream(Utf8(body)), "x", Key, new Uri(Url));

            Assert.Equal(isEmpty, result.IsEmpty);
        }

        [Theory]
        [InlineData("mandrill_events=%5B%5D%", "[]%")]
        [InlineData("mandrill_events=%5B%5D%4", "[]%4")]
        [InlineData("mandrill_events=%zz%5B", "%zz[")]
        public async Task Malformed_escapes_are_kept_as_typed(string body, string decoded)
        {
            var signature = SignRaw(Url + "mandrill_events" + decoded);

            var result = await MandrillWebHook.VerifySignatureAsync(new TrickleStream(Utf8(body), 1), signature, Key, new Uri(Url));

            Assert.True(result.IsSignatureValid);
        }

        [Fact]
        public async Task Parse_matches_the_string_apis_for_message_events()
        {
            var json = TestData.mandrill_webhook_example;
            var body = Utf8(Form(("mandrill_events", json)));

            var streamed = await MandrillWebHook.ParseMessageEventsAsync(new TrickleStream(body, 100));
            var expected = MandrillMessageEvent.ParseMandrillEvents(json);

            Assert.Equal(14, streamed.Count);
            Assert.Equal(
                MandrillSerializer<List<MandrillMessageEvent>>.Serialize(expected),
                MandrillSerializer<List<MandrillMessageEvent>>.Serialize(streamed));

            var yielded = new List<MandrillMessageEvent>();
            await foreach (var e in MandrillWebHook.StreamMessageEventsAsync(new TrickleStream(body, 100)))
            {
                yielded.Add(e);
            }
            Assert.Equal(14, yielded.Count);
        }

        [Fact]
        public async Task Parse_matches_the_string_apis_for_sync_events()
        {
            var json = TestData.sample_sync_event;
            var body = Utf8(Form(("mandrill_events", json)));

            var streamed = await MandrillWebHook.ParseSyncEventsAsync(new MemoryStream(body));

            Assert.Equal(
                MandrillSerializer<List<MandrillSyncEvent>>.Serialize(MandrillSyncEvent.ParseSyncEvents(json)),
                MandrillSerializer<List<MandrillSyncEvent>>.Serialize(streamed));
            Assert.Single(await MandrillWebHook.StreamSyncEventsAsync(new MemoryStream(body)).ToListAsync());
        }

        [Fact]
        public async Task Parse_inbound_honours_the_parse_options()
        {
            var json = Encoding.UTF8.GetString(WebhookPayloads.InboundJson(200_000, events: 2));
            var body = WebhookPayloads.FormBody(Utf8(json));
            var options = MandrillInboundParseOptions.Lightweight with { MaxBodyChars = 50 };

            var streamed = await MandrillWebHook.ParseInboundEventsAsync(new TrickleStream(body, 999), options);
            var expected = MandrillInboundEvent.ParseMandrillEvents(json, options);

            Assert.Equal(2, streamed.Count);
            Assert.Null(streamed[0].Msg.RawMsg);
            Assert.Empty(streamed[0].Msg.Attachments);
            Assert.Equal(50, streamed[0].Msg.Html.Length);
            Assert.Equal(
                MandrillSerializer<List<MandrillInboundEvent>>.Serialize(expected),
                MandrillSerializer<List<MandrillInboundEvent>>.Serialize(streamed));

            var full = await MandrillWebHook.ParseInboundEventsAsync(new MemoryStream(body));
            Assert.NotNull(full[0].Msg.RawMsg);
            Assert.Single(full[0].Msg.Attachments);
        }

        [Fact]
        public async Task Stream_yields_events_before_the_body_is_fully_read()
        {
            var body = WebhookPayloads.FormBody(WebhookPayloads.MessageEventsJson(2000));
            var source = new TrickleStream(body, 1 << 20);

            var count = 0;
            long readAtFirst = 0;
            await foreach (var _ in MandrillWebHook.StreamMessageEventsAsync(source))
            {
                if (count++ == 0) readAtFirst = source.BytesRead;
            }

            Assert.Equal(2000, count);
            Assert.True(readAtFirst < body.Length / 4, $"read {readAtFirst} of {body.Length} bytes before the first event");
        }

        [Fact]
        public async Task Verify_then_rewind_then_parse()
        {
            var json = Encoding.UTF8.GetString(WebhookPayloads.MessageEventsJson(10));
            var signature = SignRaw(Url + "mandrill_events" + json);
            using var body = new MemoryStream(Utf8(Form(("mandrill_events", json))));

            var check = await MandrillWebHook.VerifySignatureAsync(body, signature, Key, new Uri(Url));
            Assert.True(check.IsSignatureValid);

            body.Position = 0;
            Assert.Equal(10, (await MandrillWebHook.ParseMessageEventsAsync(body)).Count);
        }

        [Fact]
        public async Task Single_pass_returns_events_only_for_a_valid_signature()
        {
            var json = Encoding.UTF8.GetString(WebhookPayloads.MessageEventsJson(10));
            var body = Utf8(Form(("mandrill_events", json)));
            var signature = SignRaw(Url + "mandrill_events" + json);

            var ok = await MandrillWebHook.ReadMessageEventsAsync(new TrickleStream(body, 33), signature, Key, new Uri(Url));
            Assert.True(ok.IsSignatureValid);
            Assert.Equal(10, ok.Events.Count);

            var bad = await MandrillWebHook.ReadMessageEventsAsync(new MemoryStream(body), "AAAA", Key, new Uri(Url));
            Assert.False(bad.IsSignatureValid);
            Assert.Empty(bad.Events);
        }

        [Fact]
        public async Task Single_pass_hides_parse_errors_from_unsigned_requests_but_not_from_signed_ones()
        {
            const string malformed = "[{\"event\":";
            var body = Utf8(Form(("mandrill_events", malformed)));

            var unsigned = await MandrillWebHook.ReadInboundEventsAsync(new MemoryStream(body), "AAAA", Key, new Uri(Url));
            Assert.False(unsigned.IsSignatureValid);
            Assert.Empty(unsigned.Events);

            var signature = SignRaw(Url + "mandrill_events" + malformed);
            await Assert.ThrowsAnyAsync<JsonException>(
                () => MandrillWebHook.ReadInboundEventsAsync(new MemoryStream(body), signature, Key, new Uri(Url)));
        }

        [Fact]
        public async Task Single_pass_reports_the_unsigned_empty_test_request()
        {
            var body = Utf8("mandrill_events=%5B%5D");

            var result = await MandrillWebHook.ReadSyncEventsAsync(new MemoryStream(body), "AAAA", Key, new Uri(Url));

            Assert.True(result.IsEmpty);
            Assert.Empty(result.Events);
        }

        [Fact]
        public async Task Large_inbound_is_never_materialized_as_a_whole()
        {
            var json = WebhookPayloads.InboundJson(20_000_000, events: 50);
            var body = WebhookPayloads.FormBody(json);
            var url = new Uri(Url);
            var signature = WebhookPayloads.Sign(Key, url.ToString(), json);
            var options = MandrillInboundParseOptions.Lightweight with { MaxBodyChars = 1000 };

            // warm up pools and JIT so only steady-state allocations are measured
            await RunAsync();

            var before = GC.GetAllocatedBytesForCurrentThread();
            var count = await RunAsync();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(50, count);
            Assert.True(allocated < json.Length / 4, $"allocated {allocated:N0} bytes for a {json.Length:N0} byte payload");

            async Task<int> RunAsync()
            {
                var stream = new MemoryStream(body);
                var check = await MandrillWebHook.VerifySignatureAsync(stream, signature, Key, url);
                Assert.True(check.IsSignatureValid);
                stream.Position = 0;
                var n = 0;
                await foreach (var _ in MandrillWebHook.StreamInboundEventsAsync(stream, options)) n++;
                return n;
            }
        }
    }

    internal static class AsyncEnumerableExtensions
    {
        public static async Task<List<T>> ToListAsync<T>(this IAsyncEnumerable<T> source)
        {
            var list = new List<T>();
            await foreach (var item in source) list.Add(item);
            return list;
        }
    }
}
