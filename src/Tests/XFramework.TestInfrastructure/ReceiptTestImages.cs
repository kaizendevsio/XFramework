using System.Buffers.Binary;
using System.Text;

namespace XFramework.TestInfrastructure;

/// <summary>
/// Small, structurally valid JPEG / PNG / WebP files (and broken variants) for receipt-photo tests. Pixel data is
/// filler: the validator checks container structure, not pixels.
/// </summary>
public static class ReceiptTestImages
{
    /// <summary>A baseline JPEG; optionally with an EXIF APP1 carrying orientation 6 (portrait, rotate 90°).</summary>
    public static byte[] Jpeg(int width = 640, int height = 480, bool portraitExif = false)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        Segment(bytes, 0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        if (portraitExif)
        {
            // Exif\0\0 + TIFF (big endian) with one IFD entry: Orientation (0x0112) SHORT 1 = 6.
            byte[] tiff = [0x4D, 0x4D, 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0];
            Segment(bytes, 0xE1, [.. "Exif\0\0"u8, .. tiff]);
        }
        Segment(bytes, 0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segment(bytes, 0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0]);
        Segment(bytes, 0xDA, [1, 1, 0, 0, 63, 0]);
        bytes.AddRange(Enumerable.Range(0, 48).Select(i => (byte)(i * 3 % 250)));
        bytes.AddRange([0xFF, 0xD9]);
        return [.. bytes];
    }

    public static byte[] Png(int width = 640, int height = 480, bool animated = false, bool badCrc = false)
    {
        var bytes = new List<byte> { 137, 80, 78, 71, 13, 10, 26, 10 };
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8; ihdr[9] = 2;
        Chunk(bytes, "IHDR", ihdr);
        if (animated) Chunk(bytes, "acTL", [0, 0, 0, 2, 0, 0, 0, 0]);
        Chunk(bytes, "IDAT", [.. Enumerable.Range(0, 40).Select(i => (byte)i)], badCrc);
        Chunk(bytes, "IEND", []);
        return [.. bytes];
    }

    /// <summary>A lossless (VP8L) still WebP.</summary>
    public static byte[] WebP(int width = 640, int height = 480)
    {
        var body = new List<byte> { 0x2F };
        var bits = (uint)(width - 1) | (uint)(height - 1) << 14;
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, bits);
        body.AddRange(b);
        body.AddRange(Enumerable.Repeat((byte)0x11, 51)); // even size
        var bytes = new List<byte>();
        bytes.AddRange("RIFF"u8.ToArray());
        bytes.AddRange(new byte[4]);
        bytes.AddRange("WEBP"u8.ToArray());
        bytes.AddRange("VP8L"u8.ToArray());
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)body.Count);
        bytes.AddRange(size);
        bytes.AddRange(body);
        var result = bytes.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    /// <summary>The first <paramref name="keep"/> bytes of a valid file: a cut-off upload.</summary>
    public static byte[] Truncated(byte[] image, int keep) => image[..keep];

    /// <summary>A JPEG whose scan never reaches EOI and ends on fill bytes (FF FF).</summary>
    public static byte[] JpegEndingOnFillBytes()
    {
        var jpeg = Jpeg();
        return [.. jpeg[..^2], 0xFF, 0xFF];
    }

    private static void Segment(List<byte> bytes, byte marker, byte[] payload)
    {
        bytes.Add(0xFF);
        bytes.Add(marker);
        var length = payload.Length + 2;
        bytes.Add((byte)(length >> 8));
        bytes.Add((byte)length);
        bytes.AddRange(payload);
    }

    private static void Chunk(List<byte> bytes, string type, byte[] data, bool badCrc = false)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        bytes.AddRange(length);
        var typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        bytes.AddRange(typeAndData);
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typeAndData) ^ (badCrc ? 1u : 0u));
        bytes.AddRange(crc);
    }

    private static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFFu;
    }
}
