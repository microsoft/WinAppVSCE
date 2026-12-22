#nullable enable

using System;
using System.Collections.Generic;
using System.Text;

namespace WinUIXamlPreview.Protocol
{
    /// <summary>
    /// Buffers raw socket chunks and yields complete newline-delimited UTF-8 lines. Base64 image
    /// payloads never contain a newline, so splitting on '\n' is a safe framing boundary. Mirrors
    /// the <c>LineDecoder</c> in <c>protocol.ts</c>.
    /// </summary>
    internal sealed class LineDecoder
    {
        private const int InitialCapacity = 64 * 1024;

        /// <summary>
        /// PR5: longest accepted line. The largest legitimate message is a base64 PNG frame; even a 4K render of a
        /// photo-heavy page is well under this, so anything longer is a protocol error and is dropped.
        /// </summary>
        public const int DefaultMaxLineBytes = 64 * 1024 * 1024;

        private readonly int _maxLineBytes;
        private List<byte> _buffer = new List<byte>(InitialCapacity);
        private bool _discarding;
        private long _discardedBytes;

        public LineDecoder(int maxLineBytes = DefaultMaxLineBytes)
        {
            _maxLineBytes = maxLineBytes;
        }

        /// <summary>Called with the byte length of each line dropped for exceeding the cap.</summary>
        public Action<long>? OversizedLine { get; set; }

        public IEnumerable<string> Push(byte[] chunk, int count)
        {
            for (int i = 0; i < count; i++)
            {
                byte b = chunk[i];
                if (b == (byte)'\n')
                {
                    if (_discarding)
                    {
                        var dropped = _discardedBytes;
                        _discarding = false;
                        _discardedBytes = 0;
                        OversizedLine?.Invoke(dropped);
                        continue;
                    }

                    yield return Flush();
                }
                else if (_discarding)
                {
                    _discardedBytes++;
                }
                else if (_buffer.Count >= _maxLineBytes)
                {
                    _discarding = true;
                    _discardedBytes = _buffer.Count + 1L;
                    Reset();
                }
                else
                {
                    _buffer.Add(b);
                }
            }
        }

        private string Flush()
        {
            // Tolerate CRLF by trimming a trailing '\r'.
            int len = _buffer.Count;
            if (len > 0 && _buffer[len - 1] == (byte)'\r')
            {
                len--;
            }

            var s = Encoding.UTF8.GetString(_buffer.ToArray(), 0, len);
            Reset();
            return s;
        }

        /// <summary>Empties the buffer, releasing the storage a large line grew it to.</summary>
        private void Reset()
        {
            if (_buffer.Capacity > InitialCapacity)
            {
                _buffer = new List<byte>(InitialCapacity);
            }
            else
            {
                _buffer.Clear();
            }
        }

        internal int BufferCapacity => _buffer.Capacity;
    }
}
