using System;
using System.Collections.Generic;
using Mandrill.Model;
using Mandrill.Serialization;
using Xunit;

namespace Tests
{
    [Trait("Category", "serialization")]
    public class InboundParseTests
    {
        private static string Payload(string html = "<b>hi there</b>", string text = "hi there", int size = 10)
            => MandrillSerializer<List<MandrillInboundEvent>>.Serialize(
            [
                new MandrillInboundEvent
                {
                    Msg = new MandrillInboundMessageInfo
                    {
                        RawMsg = new string('r', size),
                        Attachments = new() { ["a.pdf"] = new() { Name = "a.pdf", Content = new string('a', size), Base64 = true } },
                        Images = new() { ["i.png"] = new() { Name = "i.png", Content = new byte[size] } },
                        Headers = new() { ["Message-Id"] = new MandrillHeaderValue("<abc123@mail.test>") },
                        Subject = "Greetings",
                        Html = html,
                        Text = text,
                        To = [["recipient@mail.test", "Recipient"]],
                    }
                }
            ]);

        [Fact]
        public void Lightweight_leaves_out_large_parts_and_keeps_the_rest()
        {
            var msg = Assert.Single(MandrillInboundEvent.ParseMandrillEvents(Payload(), MandrillInboundParseOptions.Lightweight)).Msg;

            Assert.Null(msg.RawMsg);
            Assert.Empty(msg.Attachments);
            Assert.Empty(msg.Images);
            Assert.Equal("<abc123@mail.test>", msg.Headers["message-id"].Value);
            Assert.Equal("Greetings", msg.Subject);
            Assert.Equal("<b>hi there</b>", msg.Html);
            Assert.Equal("hi there", msg.Text);
            Assert.Equal("recipient@mail.test", msg.To[0][0]);
        }

        [Fact]
        public void Default_options_match_the_original_overload()
        {
            var json = Payload();

            Assert.Equal(
                MandrillSerializer<List<MandrillInboundEvent>>.Serialize(MandrillInboundEvent.ParseMandrillEvents(json)),
                MandrillSerializer<List<MandrillInboundEvent>>.Serialize(MandrillInboundEvent.ParseMandrillEvents(json, MandrillInboundParseOptions.Default)));
        }

        [Fact]
        public void Options_do_not_affect_the_original_overload()
        {
            var json = Payload();
            MandrillInboundEvent.ParseMandrillEvents(json, MandrillInboundParseOptions.Lightweight with { MaxBodyChars = 1 });

            var msg = MandrillInboundEvent.ParseMandrillEvents(json)[0].Msg;

            Assert.Equal(10, msg.RawMsg.Length);
            Assert.Single(msg.Attachments);
            Assert.Single(msg.Images);
            Assert.Equal("hi there", msg.Text);
        }

        [Theory]
        [InlineData("hi there", 4, "hi t")]
        [InlineData("hi there", 8, "hi there")]
        [InlineData("hi there", 0, "")]
        [InlineData("a\"\n\\b", 3, "a\"\n")]
        [InlineData("éééé", 4, "éééé")]
        [InlineData("\U0001F600\U0001F600\U0001F600", 3, "\U0001F600")]
        [InlineData(null, 3, null)]
        public void MaxBodyChars_truncates_html_and_text(string body, int max, string expected)
        {
            var options = new MandrillInboundParseOptions { MaxBodyChars = max };

            var msg = MandrillInboundEvent.ParseMandrillEvents(Payload(body, body), options)[0].Msg;

            Assert.Equal(expected, msg.Html);
            Assert.Equal(expected, msg.Text);
        }

        [Fact]
        public void MaxBodyChars_cannot_be_negative()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new MandrillInboundParseOptions { MaxBodyChars = -1 });
        }

        [Fact]
        public void Lightweight_allocates_much_less()
        {
            var json = Payload(size: 1_000_000);
            // warm up serializer metadata so only the parse is measured
            Allocated(json, MandrillInboundParseOptions.Default);
            Allocated(json, MandrillInboundParseOptions.Lightweight);

            var full = Allocated(json, MandrillInboundParseOptions.Default);
            var lightweight = Allocated(json, MandrillInboundParseOptions.Lightweight);

            TestContext.Current.TestOutputHelper.WriteLine($"payload {json.Length:N0} chars, full {full:N0} bytes, lightweight {lightweight:N0} bytes");
            Assert.True(lightweight < full / 2, $"full {full:N0}, lightweight {lightweight:N0}");
        }

        private static long Allocated(string json, MandrillInboundParseOptions options)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            MandrillInboundEvent.ParseMandrillEvents(json, options);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
}
