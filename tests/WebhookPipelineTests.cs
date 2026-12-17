using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Tests
{
    public sealed class WebhookHostFixture : IAsyncLifetime
    {
        public WebhookTestHost Host { get; private set; }

        // ASP.NET's default form options, so the legacy flow hits its 4 MB value limit
        public async ValueTask InitializeAsync() => Host = await WebhookTestHost.StartAsync(raiseFormLimit: false);

        public async ValueTask DisposeAsync() => await Host.DisposeAsync();
    }

    /// <summary>Runs the README endpoints through a real Kestrel pipeline.</summary>
    [Trait("Category", "aspnet")]
    public class WebhookPipelineTests(WebhookHostFixture fixture) : IClassFixture<WebhookHostFixture>
    {
        private WebhookTestHost Host => fixture.Host;

        public static TheoryData<string, string> StreamFlows()
        {
            var data = new TheoryData<string, string>();
            foreach (var flow in new[] { "buffered", "single" })
                foreach (var kind in new[] { "message", "inbound", "sync" })
                    data.Add(flow, kind);
            return data;
        }

        private static byte[] Json(string kind, int count = 5) => kind switch
        {
            "message" => WebhookPayloads.MessageEventsJson(count),
            "sync" => WebhookPayloads.SyncEventsJson(count),
            _ => WebhookPayloads.InboundJson(20_000, count),
        };

        private static async Task<WebhookTestHost.Summary> ReadSummary(HttpResponseMessage response)
            => JsonSerializer.Deserialize<WebhookTestHost.Summary>(
                await response.Content.ReadAsStringAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        private Task<HttpResponseMessage> Post(string flow, string kind, byte[] json, string signature = null, bool omitSignature = false, int chunkSize = 0)
            => WebhookPayloads.PostAsync(Host.Client, Host.Url(flow, kind), WebhookTestHost.Key, json, signature, omitSignature, chunkSize);

        [Theory]
        [MemberData(nameof(StreamFlows))]
        public async Task Valid_post_is_accepted_and_matches_the_legacy_flow(string flow, string kind)
        {
            var json = Json(kind);

            var response = await Post(flow, kind, json);
            var legacy = await Post("legacy", kind, json);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
            var summary = await ReadSummary(response);
            Assert.Equal(5, summary.Count);
            Assert.Equal(await ReadSummary(legacy), summary);
        }

        [Theory]
        [InlineData("buffered")]
        [InlineData("single")]
        public async Task Lightweight_inbound_is_smaller_than_the_default(string flow)
        {
            var json = WebhookPayloads.InboundJson(200_000, events: 2);

            var full = await ReadSummary(await WebhookPayloads.PostAsync(Host.Client, Host.Url(flow, "inbound"), WebhookTestHost.Key, json));
            var light = await ReadSummary(await WebhookPayloads.PostAsync(Host.Client, Host.Url(flow, "inbound", lightweight: true), WebhookTestHost.Key, json));

            Assert.Equal(2, light.Count);
            Assert.True(light.Chars < full.Chars / 4, $"{light.Chars} vs {full.Chars}");
        }

        [Theory]
        [MemberData(nameof(StreamFlows))]
        public async Task Tampered_body_is_forbidden(string flow, string kind)
        {
            var signature = WebhookPayloads.Sign(WebhookTestHost.Key, new Uri(Host.Url(flow, kind)).ToString(), Json(kind, 5));

            var response = await Post(flow, kind, Json(kind, 6), signature);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(StreamFlows))]
        public async Task Missing_signature_header_is_unauthorized(string flow, string kind)
        {
            var response = await Post(flow, kind, Json(kind), omitSignature: true);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(StreamFlows))]
        public async Task Unsigned_empty_test_request_is_accepted(string flow, string kind)
        {
            var response = await Post(flow, kind, Encoding.UTF8.GetBytes("[]"), signature: "not-a-real-signature");

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(StreamFlows))]
        public async Task Malformed_json_is_forbidden_when_unsigned_and_a_bad_request_when_signed(string flow, string kind)
        {
            var malformed = Encoding.UTF8.GetBytes("[{\"event\":");

            Assert.Equal(HttpStatusCode.Forbidden, (await Post(flow, kind, malformed, signature: "AAAA")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Post(flow, kind, malformed)).StatusCode);
        }

        [Theory]
        [MemberData(nameof(StreamFlows))]
        public async Task Chunked_upload_without_content_length_is_handled(string flow, string kind)
        {
            var response = await Post(flow, kind, Json(kind), chunkSize: 3);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(5, (await ReadSummary(response)).Count);
        }

        [Theory]
        [InlineData("buffered")]
        [InlineData("single")]
        public async Task Large_inbound_over_the_form_value_limit_works_on_the_stream_apis(string flow)
        {
            var json = WebhookPayloads.InboundJson(30_000_000, events: 6);

            var response = await Post(flow, "inbound", json);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(6, (await ReadSummary(response)).Count);
        }

        [Fact]
        public async Task Large_inbound_over_the_form_value_limit_fails_on_the_legacy_flow()
        {
            var json = WebhookPayloads.InboundJson(30_000_000, events: 6);

            var response = await Post("legacy", "inbound", json);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
    }
}
