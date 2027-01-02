using System.Buffers.Binary;
namespace Nimbus.Application.Features.Trajectory.MapImage;

/// <summary>Reads a PNG's size from its first 24 bytes (signature and IHDR chunk), without reading the image itself.</summary>
public static class PngHeader
{
    private const int Length = 24;
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Ihdr = "IHDR"u8.ToArray();

    /// <summary>The width and height in pixels, or null when the stream does not start like a PNG.</summary>
    public static async Task<(int Width, int Height)?> TryReadSizeAsync(Stream stream, CancellationToken ct = default)
    {
        var header = new byte[Length];
        var read = 0;
        while (read < Length)
        {
            var n = await stream.ReadAsync(header.AsMemory(read), ct);
            if (n == 0) return null;
            read += n;
        }
        return TryReadSize(header);
    }

    /// <summary>The same for bytes already in hand.</summary>
    public static (int Width, int Height)? TryReadSize(ReadOnlySpan<byte> header)
    {
        if (header.Length < Length || !header[..8].SequenceEqual(Signature) || !header[12..16].SequenceEqual(Ihdr)) return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
        var height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
        return width > 0 && height > 0 ? (width, height) : null;
    }
}
