using System;
using System.Collections.Generic;
using Tests;

namespace Benchmarks
{
    /// <summary>A webhook payload to post: what kind of events, how big, and whether inbound parsing is lightweight.</summary>
    public sealed record Scenario(string Name, string Kind, byte[] Json, bool Lightweight)
    {
        public static readonly string[] Names =
        [
            "inbound-100KB", "inbound-5MB", "inbound-25MB", "inbound-25MB-lightweight", "message-1000", "message-20000",
        ];

        public static Scenario Create(string name) => name switch
        {
            "inbound-100KB" => new(name, "inbound", WebhookPayloads.InboundJson(100_000), false),
            "inbound-5MB" => new(name, "inbound", WebhookPayloads.InboundJson(5_000_000), false),
            "inbound-25MB" => new(name, "inbound", WebhookPayloads.InboundJson(25_000_000), false),
            "inbound-25MB-lightweight" => new(name, "inbound", WebhookPayloads.InboundJson(25_000_000), true),
            "message-1000" => new(name, "message", WebhookPayloads.MessageEventsJson(1000), false),
            "message-20000" => new(name, "message", WebhookPayloads.MessageEventsJson(20000), false),
            _ => throw new ArgumentException("unknown scenario " + name),
        };

        public string Url(WebhookTestHost host, string flow) => host.Url(flow, Kind, Lightweight);
    }
}
