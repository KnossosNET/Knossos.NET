using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Knossos.NET.Classes.Mods;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Knossos.NET.Classes.ModProperties;

internal static class ModShortcutIcon
{
    internal static async Task<byte[]?> CreateAsync(ModArtwork? artwork, Func<Bitmap, byte[]> encode)
    {
        if (artwork == null) return null;

        try
        {
            using var source = await artwork.OpenAsync(CancellationToken.None);
            if (source == null) return null;
            using var image = new Bitmap(source);
            return encode(image);
        }
        catch (Exception ex)
        {
            Log.Add(Log.LogSeverity.Warning, nameof(ModShortcutIcon), ex);
            return null;
        }
    }

    internal static byte[] RenderPng(Bitmap bitmap, int size)
    {
        var diameter = Math.Min(bitmap.Size.Width, bitmap.Size.Height);
        var left = (bitmap.Size.Width - diameter) / 2;
        var top = (bitmap.Size.Height - diameter) / 2;
        var crop = new Rect(left, top, diameter, diameter);
        var bounds = new Rect(0, 0, size, size);

        using var result = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var context = result.CreateDrawingContext())
        {
            using var options = context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality });
            using var clip = context.PushGeometryClip(new EllipseGeometry(bounds));
            context.DrawImage(bitmap, crop, bounds);
        }
        using var output = new MemoryStream();
        result.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    internal static byte[] EncodeIco(Bitmap bitmap)
    {
        int[] sizes = [16, 32, 48, 64, 128, 256];
        var images = sizes.Select(size => RenderPng(bitmap, size)).ToArray();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((ushort)0);
        writer.Write((ushort)1); // ICO
        writer.Write((ushort)images.Length);
        var offset = 6 + 16 * images.Length;
        for (var i = 0; i < images.Length; i++)
        {
            var size = sizes[i] == 256 ? (byte)0 : (byte)sizes[i];
            writer.Write(size);
            writer.Write(size);
            writer.Write((ushort)0); // Color count and reserved byte
            writer.Write((ushort)1); // Color planes
            writer.Write((ushort)32);
            writer.Write(images[i].Length);
            writer.Write(offset);
            offset += images[i].Length;
        }
        foreach (var image in images) writer.Write(image);
        return output.ToArray();
    }

    internal static byte[] EncodeIcns(Bitmap bitmap)
    {
        (string Type, int Size)[] entries = [("icp5", 32), ("ic07", 128), ("ic08", 256), ("ic09", 512), ("ic10", 1024)];
        var images = entries.Select(entry => RenderPng(bitmap, entry.Size)).ToArray();
        using var output = new MemoryStream();
        output.Write("icns"u8);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, 8 + images.Sum(image => 8 + image.Length));
        output.Write(length);
        for (var i = 0; i < entries.Length; i++)
        {
            output.Write(Encoding.ASCII.GetBytes(entries[i].Type));
            BinaryPrimitives.WriteInt32BigEndian(length, 8 + images[i].Length);
            output.Write(length);
            output.Write(images[i]);
        }
        return output.ToArray();
    }
}
