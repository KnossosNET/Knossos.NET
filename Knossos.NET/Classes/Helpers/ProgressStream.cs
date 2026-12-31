using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Helpers
{
    /// <summary>
    /// Small Class that allows to track the progress of how much % of file stream has been read
    /// </summary>
    public class ProgressStream : Stream
    {
        private readonly Stream _stream;
        private readonly Action<int>? _progressCallback;

        public ProgressStream(Stream stream, Action<int>? progressCallback)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _progressCallback = progressCallback;
        }

        public override bool CanRead => _stream.CanRead;
        public override bool CanSeek => _stream.CanSeek;
        public override bool CanWrite => _stream.CanWrite;
        public override long Length => _stream.Length;
        public override long Position
        {
            get => _stream.Position;
            set => _stream.Position = value;
        }

        public override void Flush() => _stream.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = _stream.Read(buffer, offset, count);
            ReportProgress();
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            ReportProgress();
            return count;
        }

        private void ReportProgress()
        {
            if (_progressCallback == null) return;
            var length = _stream.Length;
            _progressCallback(length == 0 ? 100 : (int)Math.Min(100, 100.0 * _stream.Position / length));
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _stream.Seek(offset, origin);
            return Position;
        }

        public override void SetLength(long value) => _stream.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
            => _stream.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _stream.Dispose();
            }
            base.Dispose(disposing);
        }

        public override void Close()
        {
            _stream.Close();
            base.Close();
        }
    }
}
