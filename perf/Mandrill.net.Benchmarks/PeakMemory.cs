using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Tests;

namespace Benchmarks
{
    /// <summary>
    /// Runs each scenario against a fresh server process, so its peak working set and allocation counters are its own,
    /// and the client's payload buffers never count.
    /// </summary>
    public static class PeakMemory
    {
        public sealed record Row(string Scenario, string Flow, double PayloadMb, int Requests, double MeanMs,
            double AllocatedMbPerRequest, double PeakWorkingSetMb, double BaselineWorkingSetMb, long Gen0, long Gen1, long Gen2);

        public static async Task ServeAsync()
        {
            await using var host = await WebhookTestHost.StartAsync(raiseFormLimit: true);
            Console.Out.WriteLine("LISTENING " + host.Address);
            Console.Out.Flush();
            await Console.In.ReadToEndAsync(); // the parent closes stdin, or kills us
        }

        public static async Task<Row> RunAsync(Scenario scenario, string flow, int requests)
        {
            var self = typeof(PeakMemory).Assembly.Location;
            var isDotnetHost = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet";
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            if (isDotnetHost) psi.ArgumentList.Add(self);
            psi.ArgumentList.Add("serve");
            psi.Environment["DOTNET_gcServer"] = "0";
            psi.Environment["DOTNET_gcConcurrent"] = "0";

            using var child = Process.Start(psi)!;
            try
            {
                var line = await child.StandardOutput.ReadLineAsync() ?? throw new InvalidOperationException("server did not start");
                var address = line["LISTENING ".Length..];
                using var client = new System.Net.Http.HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(5) };

                var url = scenario.Kind == "inbound" && scenario.Lightweight
                    ? $"{address}/{flow}/{scenario.Kind}?lw=true"
                    : $"{address}/{flow}/{scenario.Kind}";
                var formBody = WebhookPayloads.FormBody(scenario.Json);
                var signature = WebhookPayloads.Sign(WebhookTestHost.Key, new Uri(url).ToString(), scenario.Json);

                async Task Send()
                {
                    using var response = await WebhookPayloads.PostAsync(client, url, WebhookTestHost.Key, scenario.Json, signature, formBody: formBody);
                    if (response.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"{scenario.Name}/{flow}: {(int)response.StatusCode}");
                }

                for (var i = 0; i < 3; i++) await Send(); // JIT, pools

                var before = await client.GetFromJsonAsync<Dictionary<string, long>>("/stats");
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < requests; i++) await Send();
                watch.Stop();
                var after = await client.GetFromJsonAsync<Dictionary<string, long>>("/stats");

                const double Mb = 1024.0 * 1024.0;
                return new Row(
                    scenario.Name, flow, formBody.Length / Mb, requests, watch.Elapsed.TotalMilliseconds / requests,
                    (after!["allocatedBytes"] - before!["allocatedBytes"]) / Mb / requests,
                    after["peakWorkingSetBytes"] / Mb, before["peakWorkingSetBytes"] / Mb,
                    after["gen0"] - before["gen0"], after["gen1"] - before["gen1"], after["gen2"] - before["gen2"]);
            }
            finally
            {
                try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            }
        }

        public static async Task RunAllAsync(int largeRequests, string[] names)
        {
            var rows = new List<Row>();
            foreach (var name in names)
            {
                var scenario = Scenario.Create(name);
                foreach (var flow in new[] { "legacy", "buffered", "single" })
                {
                    var requests = name == "inbound-100KB" ? largeRequests * 5 : largeRequests;
                    Console.Error.WriteLine($"{name} / {flow} ...");
                    rows.Add(await RunAsync(scenario, flow, requests));
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine("| Scenario | Flow | Body (MB) | Mean (ms) | Allocated / request (MB) | Peak working set (MB) | Gen0 | Gen1 | Gen2 |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|");
            foreach (var r in rows)
            {
                sb.AppendLine($"| {r.Scenario} | {r.Flow} | {r.PayloadMb:F1} | {r.MeanMs:F1} | {r.AllocatedMbPerRequest:F2} | {r.PeakWorkingSetMb:F0} | {r.Gen0} | {r.Gen1} | {r.Gen2} |");
            }
            Console.Out.Write(sb.ToString());
        }
    }
}
