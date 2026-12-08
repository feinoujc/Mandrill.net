using System;

namespace Mandrill.Model
{
    /// <summary>
    /// Controls which parts of an inbound event are materialized when parsing.
    /// </summary>
    public sealed record MandrillInboundParseOptions
    {
        private readonly int? _maxBodyChars;

        /// <summary>Parses everything.</summary>
        public static MandrillInboundParseOptions Default { get; } = new MandrillInboundParseOptions();

        /// <summary>Leaves out the raw message, attachments and inline images.</summary>
        public static MandrillInboundParseOptions Lightweight { get; } = new MandrillInboundParseOptions
        {
            IncludeRawMsg = false,
            IncludeAttachments = false,
            IncludeImages = false
        };

        public bool IncludeRawMsg { get; init; } = true;
        public bool IncludeAttachments { get; init; } = true;
        public bool IncludeImages { get; init; } = true;

        /// <summary>Maximum length of Html and of Text, in chars. Null means no limit.</summary>
        public int? MaxBodyChars
        {
            get => _maxBodyChars;
            init => _maxBodyChars = value < 0 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
        }
    }
}
