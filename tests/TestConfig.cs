using Microsoft.Extensions.Configuration;

namespace Tests
{
    /// <summary>
    /// Single source of test settings. Values come from user secrets first,
    /// then environment variables, so local dev can use secrets and CI can use env vars.
    /// Each setting is read from a secrets key (e.g. "Mandrill:SendingDomain")
    /// or the equivalent environment variable (e.g. "MANDRILL_SENDING_DOMAIN").
    /// </summary>
    public static class TestConfig
    {
        private const string DefaultWebhook = "https://httpbin.org/status/200";
        private const string DefaultSendingDomain = "test.mandrillapp.com";

        private static readonly IConfiguration Config = new ConfigurationBuilder()
            .AddUserSecrets(typeof(TestConfig).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        public static string ApiKey => Get("Mandrill:ApiKey", "MANDRILL_API_KEY");

        public static string SendingDomain =>
            Get("Mandrill:SendingDomain", "MANDRILL_SENDING_DOMAIN") ?? DefaultSendingDomain;

        public static string FromEmail => "mandrill.net@" + SendingDomain;

        public static string Recipient(string name) => name + "@" + SendingDomain;

        public static string InboundWebhook =>
            Get("Mandrill:InboundWebhook", "MANDRILL_INBOUND_WEBHOOK") ?? DefaultWebhook;

        public static string OutboundWebhook =>
            Get("Mandrill:OutboundWebhook", "MANDRILL_OUTBOUND_WEBHOOK") ?? DefaultWebhook;

        private static string Get(string secretKey, string envKey)
        {
            var value = Config[secretKey];
            return string.IsNullOrEmpty(value) ? Config[envKey] : value;
        }
    }
}
