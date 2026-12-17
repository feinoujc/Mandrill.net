using System;
using System.Net;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Tests;

namespace Benchmarks
{
    /// <summary>
    /// One request through a real Kestrel server (in this process) per invocation. Allocated is server and client together;
    /// the client side is identical for every method, so the differences are the server.
    /// </summary>
    [MemoryDiagnoser]
    [SimpleJob(warmupCount: 3, iterationCount: 10)]
    public class WebhookBenchmarks
    {
        private WebhookTestHost _host;
        private Scenario _scenario;
        private byte[] _formBody;

        [Params("inbound-100KB", "inbound-5MB", "inbound-25MB", "inbound-25MB-lightweight", "message-1000", "message-20000")]
        public string ScenarioName { get; set; }

        [GlobalSetup]
        public async Task Setup()
        {
            _host = await WebhookTestHost.StartAsync(raiseFormLimit: true);
            _scenario = Scenario.Create(ScenarioName);
            _formBody = WebhookPayloads.FormBody(_scenario.Json);
        }

        [GlobalCleanup]
        public Task Cleanup() => _host.DisposeAsync().AsTask();

        private async Task Post(string flow)
        {
            var url = _scenario.Url(_host, flow);
            using var response = await WebhookPayloads.PostAsync(_host.Client, url, WebhookTestHost.Key, _scenario.Json, formBody: _formBody);
            if (response.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"{flow}: {(int)response.StatusCode}");
        }

        [Benchmark(Baseline = true, Description = "legacy: ReadFormAsync + strings")]
        public Task Legacy() => Post("legacy");

        [Benchmark(Description = "stream: verify, rewind, parse")]
        public Task Buffered() => Post("buffered");

        [Benchmark(Description = "stream: single pass")]
        public Task SinglePass() => Post("single");
    }
}
