using System;
using System.Collections.Generic;
using System.Text.Json;
using Mandrill.Serialization;

namespace Mandrill.Model
{
    public class MandrillInboundEvent
    {
        public MandrillInboundEventType Event { get; set; }
        public MandrillInboundMessageInfo Msg { get; set; }
        public DateTime Ts { get; set; }

        public static List<MandrillInboundEvent> ParseMandrillEvents(string json)
            => MandrillSerializer<List<MandrillInboundEvent>>.Deserialize(json);

        /// <summary>
        /// Parses a batch of inbound events, leaving out or truncating the large parts of each message.
        /// </summary>
        public static List<MandrillInboundEvent> ParseMandrillEvents(string json, MandrillInboundParseOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            return JsonSerializer.Deserialize<List<MandrillInboundEvent>>(json, MandrillSerializer.ForInbound(options))!;
        }
    }
}
