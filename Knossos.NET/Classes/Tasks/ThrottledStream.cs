using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Tasks
{
    /// <summary>
    /// ThrottledStream class for Knet
    /// Applies a max download speed based on the maxBytesPerSecond defined in GlobalSettingsViewModel.cs
    /// </summary>
    public class ThrottledStream : Stream
    {
        private readonly Stream _stream;
        private long _maxBytesPerSecond;
        private long _bytes;
        private long _time;

        public ThrottledStream(Stream stream, long maxBytesPerSecond)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (maxBytesPerSecond < 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytesPerSecond));

            _maxBytesPerSecond = maxBytesPerSecond;
            _time = Environment.TickCount64;
        }

        private int GetDelayMilliseconds(int inBytes)
        {
            if (inBytes <= 0 || _maxBytesPerSecond <= 0)
                return 0;

            _bytes += inBytes;
            var timePassed = Environment.TickCount64 - _time;

            var delay = (int)Math.Clamp(_bytes * 1000L / _maxBytesPerSecond - timePassed, 0, int.MaxValue);
            if (timePassed + delay >= 1000)
            {
                _time = Environment.TickCount64 + delay;
                _bytes = 0;
            }
            return delay;
        }

        public void SetMaxBytesPerSecond(long maxBytesPerSecond)
        {
            if (maxBytesPerSecond != 0 && _maxBytesPerSecond != maxBytesPerSecond)
            {
                _maxBytesPerSecond = maxBytesPerSecond;
                _time = Environment.TickCount64;
                _bytes = 0;
            }
        }

        public override long Position
        {
            get => _stream.Position;
            set => _stream.Position = value;
        }

        public override long Length => _stream.Length;
        public override bool CanSeek => _stream.CanSeek;
        public override bool CanRead => _stream.CanRead;
        public override bool CanWrite => _stream.CanWrite;

        public override void Flush() => _stream.Flush();
        public override void SetLength(long value) => _stream.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count)
            => _stream.Write(buffer, offset, count);

        public override int Read(byte[] buffer, int offset, int count)
        {
            Thread.Sleep(GetDelayMilliseconds(count));
            return _stream.Read(buffer, offset, count);
        }

        public override long Seek(long offset, SeekOrigin origin)
            => _stream.Seek(offset, origin);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            var delay = GetDelayMilliseconds(read);
            if (delay > 0) await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _stream.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}