using System;
using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mandrill.Serialization
{
    internal sealed class TruncatingStringConverter : JsonConverter<string>
    {
        private readonly int _maxChars;

        public TruncatingStringConverter(int maxChars) => _maxChars = maxChars;

        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Expected a string but found {reader.TokenType}.");
            }

            // a string never has more chars than it has encoded bytes
            var byteLength = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
            if (byteLength <= _maxChars)
            {
                return reader.GetString();
            }

            var buffer = ArrayPool<char>.Shared.Rent(byteLength);
            try
            {
                var length = reader.CopyString(buffer);
                if (length > _maxChars)
                {
                    length = _maxChars;

                    // keep surrogate pairs whole
                    if (length > 0 && char.IsHighSurrogate(buffer[length - 1]))
                    {
                        length--;
                    }
                }

                return new string(buffer, 0, length);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer, clearArray: true);
            }
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }
}
