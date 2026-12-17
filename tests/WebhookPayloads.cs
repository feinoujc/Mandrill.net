using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mandrill.Model;
using Mandrill.Serialization;

namespace Tests
{
    /// <summary>Builds webhook payloads and signed form posts. Shared with the benchmark project.</summary>
    public static class WebhookPayloads
    {
        private const string Text = "The quick brown fox \"jumps\" over the lazy dog é€\r\n";
        private const string Base64Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

        private static string Filler(int chars, string pattern)
        {
            if (chars <= 0) return string.Empty;
            return string.Create(chars, pattern, static (span, p) =>
            {
                for (var i = 0; i < span.Length; i++) span[i] = p[i % p.Length];
            });
        }

        /// <summary>Inbound events totalling roughly <paramref name="approxBytes"/> of JSON: mostly raw message and attachment.</summary>
        public static byte[] InboundJson(int approxBytes, int events = 1)
        {
            var perEvent = Math.Max(approxBytes / events, 1000);
            var list = new List<MandrillInboundEvent>(events);
            for (var i = 0; i < events; i++)
            {
                list.Add(new MandrillInboundEvent
                {
                    Event = MandrillInboundEventType.Inbound,
                    Ts = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Msg = new MandrillInboundMessageInfo
                    {
                        Email = "inbox@mail.test",
                        FromEmail = "sender@mail.test",
                        FromName = "Sender",
                        Subject = "Quarterly report",
                        RawMsg = Filler(perEvent * 45 / 100, Text),
                        Html = Filler(perEvent * 5 / 100, "<p>" + Text + "</p>"),
                        Text = Filler(perEvent * 5 / 100, Text),
                        Headers = new() { ["Message-Id"] = new MandrillHeaderValue("<abc" + i + "@mail.test>") },
                        To = [["inbox@mail.test", "Inbox"]],
                        Attachments = new()
                        {
                            ["report.pdf"] = new MandrillInboundAttachment
                            {
                                Name = "report.pdf",
                                Type = "application/pdf",
                                Content = Filler(perEvent * 45 / 100, Base64Alphabet),
                                Base64 = true,
                            }
                        },
                    }
                });
            }

            return JsonSerializer.SerializeToUtf8Bytes(list, MandrillSerializer.Instance);
        }

        public static byte[] MessageEventsJson(int count)
        {
            var list = new List<MandrillMessageEvent>(count);
            for (var i = 0; i < count; i++)
            {
                list.Add(new MandrillMessageEvent
                {
                    Event = MandrillMessageEventType.Delivered,
                    Ts = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Id = "id" + i,
                    Msg = new MandrillMessageEventInfo
                    {
                        Id = "msg" + i,
                        Email = "user" + i + "@mail.test",
                        Sender = "sender@mail.test",
                        Subject = "Your order #" + i,
                        State = MandrillMessageState.Sent,
                        Tags = ["order", "receipt"],
                        Metadata = new() { ["website"] = "www.example.com" },
                    }
                });
            }

            return JsonSerializer.SerializeToUtf8Bytes(list, MandrillSerializer.Instance);
        }

        public static byte[] SyncEventsJson(int count)
        {
            var list = new List<MandrillSyncEvent>(count);
            for (var i = 0; i < count; i++)
            {
                list.Add(new MandrillSyncEvent
                {
                    Ts = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Type = MandrillSyncType.Blacklist,
                    Action = MandrillSyncAction.Add,
                    Reject = new MandrillSyncEventReject
                    {
                        Reason = "custom",
                        Email = "blocked" + i + "@mail.test",
                        CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    }
                });
            }

            return JsonSerializer.SerializeToUtf8Bytes(list, MandrillSerializer.Instance);
        }

        /// <summary>The raw <c>application/x-www-form-urlencoded</c> body for a single mandrill_events field.</summary>
        public static byte[] FormBody(ReadOnlySpan<byte> jsonUtf8)
        {
            var prefix = "mandrill_events="u8;
            var encoded = WebUtility.UrlEncodeToBytes(jsonUtf8.ToArray(), 0, jsonUtf8.Length);
            var body = new byte[prefix.Length + encoded.Length];
            prefix.CopyTo(body);
            encoded.CopyTo(body, prefix.Length);
            return body;
        }

        /// <summary>What Mandrill signs for a one-field post: url + "mandrill_events" + value.</summary>
        public static string Sign(string key, string url, ReadOnlySpan<byte> jsonUtf8)
        {
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, Encoding.UTF8.GetBytes(key));
            hmac.AppendData(Encoding.UTF8.GetBytes(url + "mandrill_events"));
            hmac.AppendData(jsonUtf8);
            return Convert.ToBase64String(hmac.GetHashAndReset());
        }

        /// <summary>Posts <paramref name="jsonUtf8"/> as a signed Mandrill form. Pass <paramref name="chunkSize"/> to drip it in small chunks (no Content-Length).</summary>
        public static async Task<HttpResponseMessage> PostAsync(
            HttpClient client, string url, string key, byte[] jsonUtf8,
            string signature = null, bool omitSignature = false, int chunkSize = 0, byte[] formBody = null)
        {
            // the server signs with the url as System.Uri prints it
            var signedUrl = new Uri(url).ToString();
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new RawFormContent(formBody ?? FormBody(jsonUtf8), chunkSize)
            };
            if (!omitSignature)
            {
                request.Headers.Add(MandrillWebHook.SignatureHeader, signature ?? Sign(key, signedUrl, jsonUtf8));
            }

            return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
        }

        private sealed class RawFormContent : HttpContent
        {
            private readonly byte[] _body;
            private readonly int _chunkSize;

            public RawFormContent(byte[] body, int chunkSize)
            {
                _body = body;
                _chunkSize = chunkSize;
                Headers.ContentType = new("application/x-www-form-urlencoded");
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                if (_chunkSize <= 0)
                {
                    await stream.WriteAsync(_body).ConfigureAwait(false);
                    return;
                }

                for (var offset = 0; offset < _body.Length; offset += _chunkSize)
                {
                    await stream.WriteAsync(_body.AsMemory(offset, Math.Min(_chunkSize, _body.Length - offset))).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _body.Length;
                return _chunkSize <= 0;
            }
        }
    }
}
