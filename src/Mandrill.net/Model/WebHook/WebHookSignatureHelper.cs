using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
namespace Mandrill.Model
{
    public static class WebHookSignatureHelper
    {
        private const int BufferSize = 16 * 1024;

        /// <remarks>
        /// This needs the form as strings. For large payloads, <see cref="MandrillWebHook.VerifySignatureAsync"/> verifies
        /// straight from the request body stream.
        /// </remarks>
        public static bool VerifyWebHookSignature(string signature, string key, string absoluteUri, IEnumerable<KeyValuePair<string, string>> formPost)
        {
            if (signature == null) throw new ArgumentNullException(nameof(signature));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (absoluteUri == null) throw new ArgumentNullException(nameof(absoluteUri));
            if (formPost == null) throw new ArgumentNullException(nameof(formPost));

            using (var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, Encoding.UTF8.GetBytes(key)))
            {
                // Inbound payloads can be many MB, so hash in chunks rather than building the signed string.
                var encoder = Encoding.UTF8.GetEncoder();
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    Append(hmac, encoder, buffer, absoluteUri);
                    foreach (var group in formPost.GroupBy(x => x.Key).OrderBy(g => g.Key))
                    {
                        Append(hmac, encoder, buffer, group.Key);
                        var separator = string.Empty;
                        foreach (var pair in group)
                        {
                            Append(hmac, encoder, buffer, separator);
                            Append(hmac, encoder, buffer, pair.Value);
                            separator = ",";
                        }
                    }

                    Append(hmac, encoder, buffer, string.Empty, flush: true);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                }

                var hash = Convert.ToBase64String(hmac.GetHashAndReset());

                return SignatureEquals(signature, hash);
            }
        }

        internal static bool SignatureEquals(string signature, string expectedBase64)
            => CryptographicOperations.FixedTimeEquals(
                MemoryMarshal.AsBytes(signature.AsSpan()),
                MemoryMarshal.AsBytes(expectedBase64.AsSpan()));

        private static void Append(IncrementalHash hmac, Encoder encoder, byte[] buffer, string value, bool flush = false)
        {
            var chars = value.AsSpan();
            bool completed;
            do
            {
                encoder.Convert(chars, buffer, flush, out var charsUsed, out var bytesUsed, out completed);
                hmac.AppendData(buffer, 0, bytesUsed);
                chars = chars.Slice(charsUsed);
            } while (!chars.IsEmpty || !completed);
        }

        public static bool VerifyWebHookSignature(string signature, string key, Uri absoluteUri, IEnumerable<KeyValuePair<string, string>> formPost)
        {
            if (absoluteUri == null) throw new ArgumentNullException(nameof(absoluteUri));
            if (!absoluteUri.IsAbsoluteUri) throw new ArgumentException("uri must be an absolute uri", nameof(absoluteUri));

            return VerifyWebHookSignature(signature, key, absoluteUri.ToString(), formPost);
        }
    }
}
