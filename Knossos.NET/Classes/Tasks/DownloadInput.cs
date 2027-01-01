using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.Tasks
{
    internal sealed class DownloadInput(Func<Memory<byte>, CancellationToken, ValueTask<int>> readNetwork,
        CancellationToken downloadToken) : Stream
    {
        private static ReadOnlySpan<byte> XzMagic => [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];
        private readonly byte[] prefix = new byte[XzMagic.Length];
        private int prefixLength;
        private int prefixRead;

        internal static bool IsXzSignature(ReadOnlySpan<byte> bytes) => bytes.StartsWith(XzMagic);

        internal async Task<bool> HasXzSignatureAsync() => IsXzSignature((await PeekPrefixAsync().ConfigureAwait(false)).Span);

        internal async Task<ReadOnlyMemory<byte>> PeekPrefixAsync()
        {
            while (prefixLength < prefix.Length)
            {
                var count = await readNetwork(prefix.AsMemory(prefixLength), downloadToken).ConfigureAwait(false);
                if (count == 0) break;
                prefixLength += count;
            }
            return prefix.AsMemory(0, prefixLength);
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

        // The synchronous decoder runs on the download worker and uses that attempt's cancellation token.
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), downloadToken).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return ValueTask.FromResult(0);
            if (prefixRead == prefixLength) return readNetwork(buffer, cancellationToken);

            var count = Math.Min(buffer.Length, prefixLength - prefixRead);
            prefix.AsMemory(prefixRead, count).CopyTo(buffer);
            prefixRead += count;
            return ValueTask.FromResult(count);
        }
    }
}
