using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Mandrill.Model;
using Xunit;

namespace Tests
{
    [Trait("Category", "serialization")]
    public class WebhookSignatureTests
    {
        private const string Key = "secret-key";
        private const string Url = "https://example.com/api/webhooks/mandrill?a=1";

        private static string Sign(string toSign)
        {
            using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(Key));
            return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(toSign)));
        }

        private static KeyValuePair<string, string>[] Form(string events)
            => [KeyValuePair.Create("mandrill_events", events)];

        [Theory]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("[{\"subject\":\"héllo \U0001F600\"}]")]
        public void Accepts_valid_signature(string events)
        {
            var signature = Sign(Url + "mandrill_events" + events);

            Assert.True(WebHookSignatureHelper.VerifyWebHookSignature(signature, Key, Url, Form(events)));
        }

        [Fact]
        public void Accepts_valid_signature_for_large_multibyte_body()
        {
            // odd offset so surrogate pairs and multibyte chars straddle internal buffer boundaries
            var events = "x" + string.Concat(Enumerable.Repeat("é€\U0001F600a", 100_000));
            var signature = Sign(Url + "mandrill_events" + events);

            Assert.True(WebHookSignatureHelper.VerifyWebHookSignature(signature, Key, Url, Form(events)));
        }

        [Fact]
        public void Sorts_keys_and_joins_repeated_values()
        {
            var form = new[]
            {
                KeyValuePair.Create("b", "2"),
                KeyValuePair.Create("a", "1"),
                KeyValuePair.Create("b", (string)null),
                KeyValuePair.Create("b", "3"),
            };

            Assert.True(WebHookSignatureHelper.VerifyWebHookSignature(Sign(Url + "a1b2,,3"), Key, Url, form));
        }

        [Fact]
        public void Rejects_tampered_body()
        {
            var signature = Sign(Url + "mandrill_events[1]");

            Assert.False(WebHookSignatureHelper.VerifyWebHookSignature(signature, Key, Url, Form("[2]")));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not base64!")]
        [InlineData("AAAA")]
        public void Rejects_malformed_signature(string signature)
        {
            Assert.False(WebHookSignatureHelper.VerifyWebHookSignature(signature, Key, Url, Form("[]")));
        }
    }
}
