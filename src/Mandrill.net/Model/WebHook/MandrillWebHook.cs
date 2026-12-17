using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mandrill.Serialization;

namespace Mandrill.Model
{
    /// <summary>
    /// Verifies and parses Mandrill webhook posts straight from the raw request body
    /// (<c>application/x-www-form-urlencoded</c>), so the form and the <c>mandrill_events</c> JSON are never built as strings.
    /// </summary>
    /// <remarks>
    /// Pass the unread request body (<c>HttpRequest.Body</c>); do not call <c>ReadFormAsync</c> first.
    /// Two ways to use it:
    /// <list type="bullet">
    /// <item>Verify first, then parse: <see cref="VerifySignatureAsync"/>, rewind the stream (ASP.NET Core's
    /// <c>EnableBuffering()</c> spills big bodies to a temp file), then <c>Parse*Async</c> or <c>Stream*Async</c>.
    /// Unsigned input is never parsed.</item>
    /// <item>One pass: <c>Read*Async</c> hashes and parses together, and only returns events when the signature matches.
    /// It needs no seekable stream, but an unsigned body is parsed before it is rejected.</item>
    /// </list>
    /// Mandrill's unsigned test request carries <c>[]</c>; check <see cref="MandrillWebHookVerification.IsEmpty"/> first.
    /// </remarks>
    public static class MandrillWebHook
    {
        public const string SignatureHeader = "X-Mandrill-Signature";

        /// <summary>Reads the whole body once, hashing as it goes. Uses a few KB of memory whatever the size.</summary>
        public static async Task<MandrillWebHookVerification> VerifySignatureAsync(
            Stream formBody, string signature, string key, Uri absoluteUri, CancellationToken cancellationToken = default)
        {
            Validate(formBody, signature, key, absoluteUri);

            using var hmac = CreateHmac(key);
            using var decoder = new MandrillFormBodyStream(formBody, hmac, absoluteUri.ToString());
            await decoder.DrainAsync(cancellationToken).ConfigureAwait(false);
            return new MandrillWebHookVerification(decoder.IsSignatureValid(signature), decoder.IsEmpty);
        }

        // ---- parse (no signature check; call after VerifySignatureAsync) ----

        public static Task<List<MandrillMessageEvent>> ParseMessageEventsAsync(Stream formBody, CancellationToken cancellationToken = default)
            => ParseAsync<MandrillMessageEvent>(formBody, MandrillSerializer.Instance, cancellationToken);

        public static IAsyncEnumerable<MandrillMessageEvent> StreamMessageEventsAsync(Stream formBody, CancellationToken cancellationToken = default)
            => StreamAsync<MandrillMessageEvent>(formBody, MandrillSerializer.Instance, cancellationToken);

        public static Task<List<MandrillSyncEvent>> ParseSyncEventsAsync(Stream formBody, CancellationToken cancellationToken = default)
            => ParseAsync<MandrillSyncEvent>(formBody, MandrillSerializer.Instance, cancellationToken);

        public static IAsyncEnumerable<MandrillSyncEvent> StreamSyncEventsAsync(Stream formBody, CancellationToken cancellationToken = default)
            => StreamAsync<MandrillSyncEvent>(formBody, MandrillSerializer.Instance, cancellationToken);

        public static Task<List<MandrillInboundEvent>> ParseInboundEventsAsync(
            Stream formBody, MandrillInboundParseOptions options = null, CancellationToken cancellationToken = default)
            => ParseAsync<MandrillInboundEvent>(formBody, MandrillSerializer.ForInbound(options ?? MandrillInboundParseOptions.Default), cancellationToken);

        /// <summary>Yields each event as soon as it has been read, so a batch is never held whole.</summary>
        public static IAsyncEnumerable<MandrillInboundEvent> StreamInboundEventsAsync(
            Stream formBody, MandrillInboundParseOptions options = null, CancellationToken cancellationToken = default)
            => StreamAsync<MandrillInboundEvent>(formBody, MandrillSerializer.ForInbound(options ?? MandrillInboundParseOptions.Default), cancellationToken);

        // ---- verify and parse in one pass ----

        public static Task<MandrillWebHookResult<MandrillMessageEvent>> ReadMessageEventsAsync(
            Stream formBody, string signature, string key, Uri absoluteUri, CancellationToken cancellationToken = default)
            => ReadAsync<MandrillMessageEvent>(formBody, signature, key, absoluteUri, MandrillSerializer.Instance, cancellationToken);

        public static Task<MandrillWebHookResult<MandrillSyncEvent>> ReadSyncEventsAsync(
            Stream formBody, string signature, string key, Uri absoluteUri, CancellationToken cancellationToken = default)
            => ReadAsync<MandrillSyncEvent>(formBody, signature, key, absoluteUri, MandrillSerializer.Instance, cancellationToken);

        public static Task<MandrillWebHookResult<MandrillInboundEvent>> ReadInboundEventsAsync(
            Stream formBody, string signature, string key, Uri absoluteUri, MandrillInboundParseOptions options = null, CancellationToken cancellationToken = default)
            => ReadAsync<MandrillInboundEvent>(formBody, signature, key, absoluteUri, MandrillSerializer.ForInbound(options ?? MandrillInboundParseOptions.Default), cancellationToken);

        private static async Task<List<T>> ParseAsync<T>(Stream formBody, JsonSerializerOptions options, CancellationToken cancellationToken)
        {
            if (formBody == null) throw new ArgumentNullException(nameof(formBody));

            using var decoder = new MandrillFormBodyStream(formBody);
            return await JsonSerializer.DeserializeAsync<List<T>>(decoder, options, cancellationToken).ConfigureAwait(false);
        }

        private static async IAsyncEnumerable<T> StreamAsync<T>(
            Stream formBody, JsonSerializerOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (formBody == null) throw new ArgumentNullException(nameof(formBody));

            using var decoder = new MandrillFormBodyStream(formBody);
            await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable<T>(decoder, options, cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }

        private static async Task<MandrillWebHookResult<T>> ReadAsync<T>(
            Stream formBody, string signature, string key, Uri absoluteUri, JsonSerializerOptions options, CancellationToken cancellationToken)
        {
            Validate(formBody, signature, key, absoluteUri);

            using var hmac = CreateHmac(key);
            using var decoder = new MandrillFormBodyStream(formBody, hmac, absoluteUri.ToString());

            List<T> events = null;
            JsonException failure = null;
            try
            {
                events = await JsonSerializer.DeserializeAsync<List<T>>(decoder, options, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                failure = ex;
            }

            // the whole body must be hashed, even when parsing stopped early
            await decoder.DrainAsync(cancellationToken).ConfigureAwait(false);

            var verification = new MandrillWebHookVerification(decoder.IsSignatureValid(signature), decoder.IsEmpty);
            if (!verification.IsSignatureValid)
            {
                return new MandrillWebHookResult<T>(verification, Array.Empty<T>());
            }

            if (failure != null)
            {
                // a blank value is not malformed, there is just nothing in it
                if (verification.IsEmpty) return new MandrillWebHookResult<T>(verification, Array.Empty<T>());
                throw failure;
            }

            return new MandrillWebHookResult<T>(verification, events ?? new List<T>());
        }

        private static IncrementalHash CreateHmac(string key)
            => IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, Encoding.UTF8.GetBytes(key));

        private static void Validate(Stream formBody, string signature, string key, Uri absoluteUri)
        {
            if (formBody == null) throw new ArgumentNullException(nameof(formBody));
            if (signature == null) throw new ArgumentNullException(nameof(signature));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (absoluteUri == null) throw new ArgumentNullException(nameof(absoluteUri));
            if (!absoluteUri.IsAbsoluteUri) throw new ArgumentException("uri must be an absolute uri", nameof(absoluteUri));
        }
    }

    /// <param name="IsSignatureValid">The signature matches the body, url and key.</param>
    /// <param name="IsEmpty">The <c>mandrill_events</c> value is blank or <c>[]</c>, which Mandrill sends unsigned as a test.</param>
    public readonly record struct MandrillWebHookVerification(bool IsSignatureValid, bool IsEmpty);

    public sealed class MandrillWebHookResult<T>
    {
        public MandrillWebHookResult(MandrillWebHookVerification verification, IReadOnlyList<T> events)
        {
            Verification = verification;
            Events = events;
        }

        public MandrillWebHookVerification Verification { get; }

        public bool IsSignatureValid => Verification.IsSignatureValid;

        public bool IsEmpty => Verification.IsEmpty;

        /// <summary>Empty unless the signature is valid.</summary>
        public IReadOnlyList<T> Events { get; }
    }
}
