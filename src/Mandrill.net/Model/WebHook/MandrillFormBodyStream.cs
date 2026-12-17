using System;
using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mandrill.Model
{
    /// <summary>
    /// Reads a raw <c>application/x-www-form-urlencoded</c> request body and exposes the URL-decoded UTF-8 bytes of
    /// the <c>mandrill_events</c> field as a forward-only stream, without ever building a string for it.
    /// Optionally feeds everything Mandrill signs (url, keys, decoded values) into an HMAC as the bytes go by.
    /// </summary>
    /// <remarks>
    /// Signing needs the fields sorted by key. Fields can only be hashed in arrival order, so the keys must arrive in
    /// ordinal order with repeated keys adjacent, otherwise <see cref="IsSignatureValid"/> is false.
    /// Mandrill posts a single field, so this always holds for real requests.
    /// </remarks>
    internal sealed class MandrillFormBodyStream : Stream
    {
        private const string TargetKey = "mandrill_events";
        private const int RawSize = 16 * 1024;
        private const int MaxKeyBytes = 2048;

        private static readonly byte[] TargetKeyBytes = Encoding.UTF8.GetBytes(TargetKey);

        private enum State { Key, Value, Percent1, Percent2 }

        private readonly Stream _inner;
        private readonly IncrementalHash _hmac;

        private byte[] _raw;
        private byte[] _decoded;   // decoded bytes of the target field waiting for the caller
        private byte[] _hash;      // bytes waiting to go into the hmac, in signing order
        private readonly byte[] _key = new byte[MaxKeyBytes];
        private readonly byte[] _prevKey = new byte[MaxKeyBytes];

        private int _rawPos, _rawLen;
        private int _decodedPos, _decodedLen;
        private int _hashLen;
        private int _keyLen, _prevKeyLen;
        private bool _hasPrevKey;

        private State _state = State.Key;
        private byte _percentHigh;
        private bool _fieldIsTarget;
        private bool _orderValid = true;
        private bool _done;

        private int _nonWhitespace;
        private byte _first, _second;

        public MandrillFormBodyStream(Stream inner, IncrementalHash hmac = null, string signedUrl = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _hmac = hmac;
            _raw = ArrayPool<byte>.Shared.Rent(RawSize);
            _decoded = ArrayPool<byte>.Shared.Rent(RawSize + 2);
            if (hmac != null)
            {
                _hash = ArrayPool<byte>.Shared.Rent(RawSize + 2);
                if (signedUrl != null)
                {
                    hmac.AppendData(Encoding.UTF8.GetBytes(signedUrl));
                }
            }
        }

        /// <summary>True once the body has been read to the end and the field order was valid.</summary>
        public bool OrderValid => _orderValid;

        /// <summary>True when the decoded <c>mandrill_events</c> value is blank or an empty JSON array.</summary>
        public bool IsEmpty => _nonWhitespace == 0 || (_nonWhitespace == 2 && _first == '[' && _second == ']');

        public bool IsSignatureValid(string signature)
        {
            if (!_done) throw new InvalidOperationException("The body has not been read to the end.");
            FlushHash();
            var expected = Convert.ToBase64String(_hmac.GetHashAndReset());
            return _orderValid && WebHookSignatureHelper.SignatureEquals(signature, expected);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> destination)
        {
            if (destination.IsEmpty) return 0;
            while (true)
            {
                if (TryServe(destination, out var served)) return served;
                if (_done) return 0;
                if (_rawPos == _rawLen)
                {
                    _rawLen = _inner.Read(_raw, 0, RawSize);
                    _rawPos = 0;
                    if (_rawLen == 0)
                    {
                        Finish();
                        continue;
                    }
                }
                DecodeChunk();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            if (destination.IsEmpty) return 0;
            while (true)
            {
                if (TryServe(destination.Span, out var served)) return served;
                if (_done) return 0;
                if (_rawPos == _rawLen)
                {
                    _rawLen = await _inner.ReadAsync(_raw.AsMemory(0, RawSize), cancellationToken).ConfigureAwait(false);
                    _rawPos = 0;
                    if (_rawLen == 0)
                    {
                        Finish();
                        continue;
                    }
                }
                DecodeChunk();
            }
        }

        /// <summary>Reads (and discards) whatever is left, so the whole body is hashed.</summary>
        public async Task DrainAsync(CancellationToken cancellationToken)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(RawSize);
            try
            {
                while (await ReadAsync(buffer.AsMemory(0, RawSize), cancellationToken).ConfigureAwait(false) > 0)
                {
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private bool TryServe(Span<byte> destination, out int served)
        {
            var available = _decodedLen - _decodedPos;
            if (available == 0)
            {
                served = 0;
                return false;
            }

            served = Math.Min(available, destination.Length);
            _decoded.AsSpan(_decodedPos, served).CopyTo(destination);
            _decodedPos += served;
            if (_decodedPos == _decodedLen)
            {
                _decodedPos = _decodedLen = 0;
            }
            return true;
        }

        // decodes every raw byte currently buffered; decoded bytes never outnumber raw bytes (plus 2 pending), so _decoded can't overflow
        private void DecodeChunk()
        {
            var raw = _raw;
            while (_rawPos < _rawLen)
            {
                var b = raw[_rawPos++];
                switch (_state)
                {
                    case State.Key:
                        if (b == '=')
                        {
                            CompleteKey();
                            _state = State.Value;
                        }
                        else if (b == '&')
                        {
                            if (_keyLen > 0)
                            {
                                CompleteKey();
                                EndField();
                            }
                        }
                        else if (b == '%')
                        {
                            _state = State.Percent1;
                        }
                        else
                        {
                            AppendKey(b == '+' ? (byte)' ' : b);
                        }
                        break;

                    case State.Value:
                        if (b == '&')
                        {
                            EndField();
                        }
                        else if (b == '%')
                        {
                            _state = State.Percent1;
                        }
                        else
                        {
                            AppendValue(b == '+' ? (byte)' ' : b);
                        }
                        break;

                    case State.Percent1:
                        if (IsHex(b))
                        {
                            _percentHigh = b;
                            _state = State.Percent2;
                        }
                        else
                        {
                            EmitLiteral('%');
                            _rawPos--; // reprocess this byte normally
                        }
                        break;

                    case State.Percent2:
                        if (IsHex(b))
                        {
                            Emit((byte)((HexValue(_percentHigh) << 4) | HexValue(b)));
                            RestoreStateAfterPercent();
                        }
                        else
                        {
                            EmitLiteral('%');
                            Emit(_percentHigh);
                            _rawPos--;
                        }
                        break;
                }
            }

            FlushHash();
        }

        // a malformed escape is kept as typed, like ASP.NET does
        private void EmitLiteral(char c)
        {
            Emit((byte)c);
            RestoreStateAfterPercent();
        }

        private bool _inValue;

        private void RestoreStateAfterPercent() => _state = _inValue ? State.Value : State.Key;

        private void Emit(byte decoded)
        {
            if (_inValue) AppendValue(decoded);
            else AppendKey(decoded);
        }

        private void AppendKey(byte b)
        {
            if (_keyLen == MaxKeyBytes) throw new InvalidDataException("Form key length limit exceeded.");
            _key[_keyLen++] = b;
        }

        private void AppendValue(byte b)
        {
            if (_hmac != null) HashByte(b);
            if (!_fieldIsTarget) return;

            _decoded[_decodedLen++] = b;
            if (_nonWhitespace < 3 && b != ' ' && b != '\t' && b != '\n' && b != '\r')
            {
                if (_nonWhitespace == 0) _first = b;
                else if (_nonWhitespace == 1) _second = b;
                _nonWhitespace++;
            }
        }

        private void CompleteKey()
        {
            _inValue = true;
            var key = _key.AsSpan(0, _keyLen);
            _fieldIsTarget = key.SequenceEqual(TargetKeyBytes);

            if (_hmac == null) return;

            if (_hasPrevKey && key.SequenceEqual(_prevKey.AsSpan(0, _prevKeyLen)))
            {
                HashByte((byte)',');
                return;
            }

            if (_hasPrevKey && key.SequenceCompareTo(_prevKey.AsSpan(0, _prevKeyLen)) < 0)
            {
                _orderValid = false;
            }

            for (var i = 0; i < key.Length; i++) HashByte(key[i]);
            key.CopyTo(_prevKey);
            _prevKeyLen = _keyLen;
            _hasPrevKey = true;
        }

        private void EndField()
        {
            _inValue = false;
            _fieldIsTarget = false;
            _keyLen = 0;
            _state = State.Key;
        }

        private void Finish()
        {
            if (_state == State.Percent2)
            {
                EmitLiteral('%');
                Emit(_percentHigh);
            }
            else if (_state == State.Percent1)
            {
                EmitLiteral('%');
            }

            // a trailing key with no '=' is a field with an empty value
            if (!_inValue && _keyLen > 0)
            {
                CompleteKey();
            }

            FlushHash();
            _done = true;
        }

        private void HashByte(byte b)
        {
            if (_hashLen == _hash.Length) FlushHash();
            _hash[_hashLen++] = b;
        }

        private void FlushHash()
        {
            if (_hmac == null || _hashLen == 0) return;
            _hmac.AppendData(_hash, 0, _hashLen);
            _hashLen = 0;
        }

        private static bool IsHex(byte b) => (b >= '0' && b <= '9') || (b >= 'a' && b <= 'f') || (b >= 'A' && b <= 'F');

        private static int HexValue(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Return(ref _raw);
                Return(ref _decoded);
                Return(ref _hash);
                Array.Clear(_key);
                Array.Clear(_prevKey);
            }
            base.Dispose(disposing);
        }

        private static void Return(ref byte[] buffer)
        {
            if (buffer == null) return;
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            buffer = null;
        }
    }
}
