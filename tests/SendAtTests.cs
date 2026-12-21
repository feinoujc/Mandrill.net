using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mandrill;
using Mandrill.Model;
using Xunit;

namespace Tests
{
    [Trait("Category", "api")]
    public class SendAtTests
    {
        private static readonly DateTime SendAt = new(2026, 12, 20, 13, 14, 15, DateTimeKind.Utc);

        [Theory]
        [InlineData("th-TH")] // Buddhist calendar
        [InlineData("ar-SA")] // Hijri calendar
        [InlineData("custom")] // non-colon time separator
        public async Task Send_at_does_not_depend_on_current_culture(string cultureName)
        {
            var culture = cultureName == "custom"
                ? new CultureInfo("en-US") { DateTimeFormat = { TimeSeparator = "." } }
                : new CultureInfo(cultureName);
            var handler = new CapturingHandler();
            using var api = new MandrillApi("key", new HttpClient(handler));
            var message = new MandrillMessage();
            var token = TestContext.Current.CancellationToken;
            var calls = new Func<Task>[]
            {
                () => api.Messages.SendAsync(message, sendAtUtc: SendAt, cancellationToken: token),
                () => api.Messages.SendTemplateAsync(message, "t", sendAtUtc: SendAt, cancellationToken: token),
                () => api.Messages.SendRawAsync("raw", sendAtUtc: SendAt, cancellationToken: token),
                () => api.Messages.SendMcTemplateAsync(message, 1, sendAtUtc: SendAt, cancellationToken: token),
                () => api.Messages.RescheduleAsync("id", SendAt, token),
            };

            var original = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = culture;
                foreach (var call in calls)
                {
                    // the stub's empty object doesn't match list responses; only the request matters here
                    handler.Body = null;
                    await Record.ExceptionAsync(call);
                    Assert.Contains("\"send_at\":\"2026-12-20 13:14:15\"", handler.Body);
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = original;
            }
        }

        [Theory]
        [InlineData(DateTimeKind.Local)]
        [InlineData(DateTimeKind.Unspecified)]
        public async Task SendRaw_rejects_non_utc_send_at(DateTimeKind kind)
        {
            using var api = new MandrillApi("key", new HttpClient(new CapturingHandler()));
            var sendAt = DateTime.SpecifyKind(SendAt, kind);

            await Assert.ThrowsAsync<ArgumentException>(() =>
                api.Messages.SendRawAsync("raw", sendAtUtc: sendAt, cancellationToken: TestContext.Current.CancellationToken));
        }

        private sealed class CapturingHandler : HttpMessageHandler
        {
            public string Body { get; set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Body = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
