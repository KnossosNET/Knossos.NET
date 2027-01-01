using IonKiwi.lz4;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.LibraryTransfer;

internal static class LibraryLz4Stream
{
    private static ReadOnlySpan<byte> FrameMagic => [0x04, 0x22, 0x4D, 0x18];

    internal static bool HasSignature(ReadOnlySpan<byte> prefix) => prefix.StartsWith(FrameMagic);

    internal static LZ4Stream OpenEncoder(Stream output, CancellationToken token) =>
        LZ4Stream.CreateCompressor(new FrameStream(output, token), LZ4StreamMode.Write, highCompressionLevel: 3,
            blockSize: LZ4FrameBlockSize.Max256KB, checksumMode: LZ4FrameChecksumMode.Block | LZ4FrameChecksumMode.Content);

    internal static LZ4Stream OpenDecoder(Stream input, CancellationToken token)
    {
        var decoder = LZ4Stream.CreateDecompressor(new FrameStream(input, token), LZ4StreamMode.Read);
        decoder.ReadSingleFrame = true;
        return decoder;
    }

    // IonKiwi expects complete reads of frame fields and blocks. It omits the caller's token
    // when accessing the underlying stream, including while writing the final block and checksum.
    private sealed class FrameStream(Stream stream, CancellationToken token) : Stream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => stream.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => stream.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => stream.FlushAsync(token);

        public override int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            return stream.ReadAtLeast(buffer.AsSpan(offset, count), count, false);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            stream.ReadAtLeastAsync(buffer.AsMemory(offset, count), count, false, token).AsTask();

        public override void Write(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            stream.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            stream.WriteAsync(buffer.AsMemory(offset, count), token).AsTask();
    }
}
