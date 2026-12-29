using System;
using System.IO;
using System.Threading;

namespace GameTracker.Services
{
    /// <summary>
    /// Carries mic audio to the speech recognizer, in memory only. Reading waits for sound to
    /// arrive (the recognizer takes a short read as the end), and if the recognizer falls behind,
    /// the oldest sound is dropped rather than piling up.
    /// </summary>
    internal sealed class PcmPipe : Stream
    {
        private readonly object _gate = new();
        private readonly byte[] _ring;
        private int _start, _count;
        private long _read;
        private bool _closed;

        public PcmPipe(int capacityBytes) => _ring = new byte[capacityBytes & ~1];   // whole 16-bit samples

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_gate)
            {
                if (_closed) return;
                if (count > _ring.Length) { offset += count - _ring.Length; count = _ring.Length; }
                int over = _count + count - _ring.Length;
                if (over > 0) { over += over & 1; over = Math.Min(over, _count); _start = (_start + over) % _ring.Length; _count -= over; }
                int at = (_start + _count) % _ring.Length, first = Math.Min(count, _ring.Length - at);
                Buffer.BlockCopy(buffer, offset, _ring, at, first);
                Buffer.BlockCopy(buffer, offset + first, _ring, 0, count - first);
                _count += count;
                Monitor.PulseAll(_gate);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int done = 0;
            lock (_gate)
            {
                while (done < count)
                {
                    while (_count == 0 && !_closed) Monitor.Wait(_gate);
                    if (_closed) break;
                    int n = Math.Min(Math.Min(count - done, _count), _ring.Length - _start);
                    Buffer.BlockCopy(_ring, _start, buffer, offset + done, n);
                    _start = (_start + n) % _ring.Length;
                    _count -= n;
                    done += n;
                }
                _read += done;
            }
            return done;
        }

        /// <summary>Ends the stream: a waiting read returns at once.</summary>
        public override void Close()
        {
            lock (_gate) { _closed = true; _count = 0; Monitor.PulseAll(_gate); }
            base.Close();
        }

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => long.MaxValue;
        public override long Position { get { lock (_gate) return _read; } set { } }
        public override long Seek(long offset, SeekOrigin origin) => Position;
        public override void SetLength(long value) { }
        public override void Flush() { }
    }
}
