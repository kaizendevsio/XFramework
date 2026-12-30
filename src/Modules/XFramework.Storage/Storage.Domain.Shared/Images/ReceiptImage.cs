using System.Buffers.Binary;

namespace Storage.Domain.Shared.Images;

/// <summary>What a valid receipt image is: its content type, file extension and pixel size.</summary>
public sealed record ReceiptImageInfo(string ContentType, string Extension, int Width, int Height);

/// <summary>
/// Bounded structural validation for receipt photos (JPEG, PNG, WebP). It walks the container structure end to end
/// (JPEG marker segment lengths up to the scan and a final EOI; PNG chunk lengths and CRCs from IHDR through IEND;
/// RIFF and chunk sizes for WebP), requires real dimensions and image data, and rejects truncated, malformed,
/// animated or oversized files. It never decodes pixels and never rewrites the file: the validated original bytes
/// are stored as they are, so EXIF orientation keeps portrait receipts upright. Every malformed input returns false;
/// nothing here throws for bad data.
/// </summary>
public static class ReceiptImage
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MinBytes = 64;
    public const int MaxDimension = 12_000;
    public const long MaxPixels = 50_000_000;

    private const string NotAnImage = "Choose a JPEG, PNG or WebP photo. This file isn't a complete image.";
    private const string Animated = "Animated images can't be used as receipt photos.";
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static bool TryInspect(ReadOnlySpan<byte> data, out ReceiptImageInfo? info, out string error)
    {
        info = null;
        error = NotAnImage;
        if (data.Length < MinBytes) { error = "The photo file is empty or too small."; return false; }
        if (data.Length > MaxBytes) { error = "Photos can be up to 10 MB."; return false; }
        try
        {
            if (data[0] == 0xFF && data[1] == 0xD8) return Jpeg(data, out info, ref error);
            if (data[..8].SequenceEqual(PngSignature)) return Png(data, out info, ref error);
            if (data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return WebP(data, out info, ref error);
            return false;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException)
        {
            // Defence in depth: the parsers check bounds explicitly, but a read past a boundary must still be a "no".
            info = null;
            error = NotAnImage;
            return false;
        }
    }

    private static bool Dimensions(long width, long height, ref string error)
    {
        if (width <= 0 || height <= 0) { error = NotAnImage; return false; }
        if (width > MaxDimension || height > MaxDimension || width * height > MaxPixels)
        {
            error = "This photo is too large in pixels. Choose a smaller image.";
            return false;
        }
        return true;
    }

    // ── JPEG: SOI, marker segments with in-bounds lengths, a frame header (SOF), a scan (SOS), scan data, EOI ──
    private static bool Jpeg(ReadOnlySpan<byte> data, out ReceiptImageInfo? info, ref string error)
    {
        info = null;
        var pos = 2;
        long width = 0, height = 0;
        var sawFrame = false;
        while (true)
        {
            if (pos >= data.Length || data[pos] != 0xFF) return false;
            while (pos < data.Length && data[pos] == 0xFF) pos++; // fill bytes
            if (pos >= data.Length) return false;
            var marker = data[pos++];
            if (marker is 0x00 or 0x01 or 0xD8 or 0xD9 or (>= 0xD0 and <= 0xD7)) return false; // nothing standalone before the scan
            if (pos + 2 > data.Length) return false;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
            if (length < 2 || pos + length > data.Length) return false;
            if (marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF))
            {
                if (length < 8) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 5, 2));
                sawFrame = true;
            }
            pos += length;
            if (marker == 0xDA) break; // start of scan: entropy-coded data follows
        }
        if (!sawFrame) return false;
        if (!Dimensions(width, height, ref error)) return false;
        // Scan data must be present and the file must end with EOI (trailing zero padding is tolerated).
        var end = data.Length;
        while (end > pos && data[end - 1] == 0x00) end--;
        if (end - pos < 4 || data[end - 2] != 0xFF || data[end - 1] != 0xD9) return false;
        info = new ReceiptImageInfo("image/jpeg", "jpg", (int)width, (int)height);
        return true;
    }

    // ── PNG: signature, IHDR first, every chunk in bounds with a correct CRC, at least one IDAT, IEND last ──
    private static bool Png(ReadOnlySpan<byte> data, out ReceiptImageInfo? info, ref string error)
    {
        info = null;
        var pos = 8;
        long width = 0, height = 0;
        bool first = true, sawData = false;
        while (true)
        {
            if (pos + 12 > data.Length) return false;
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, 4));
            if (length > (uint)(data.Length - pos - 12)) return false;
            var size = (int)length;
            var type = data.Slice(pos + 4, 4);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 8 + size, 4));
            if (Crc32(data.Slice(pos + 4, 4 + size)) != crc) return false;
            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || size != 13) return false;
                width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 8, 4));
                height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 12, 4));
                if (!Dimensions(width, height, ref error)) return false;
                first = false;
            }
            if (type.SequenceEqual("acTL"u8)) { error = Animated; return false; }
            if (type.SequenceEqual("IDAT"u8)) sawData = true;
            pos += 12 + size;
            if (type.SequenceEqual("IEND"u8)) break;
        }
        if (!sawData) return false;
        info = new ReceiptImageInfo("image/png", "png", (int)width, (int)height);
        return true;
    }

    // ── WebP: RIFF size matches the file, chunk sizes stay in bounds, one still image (VP8 / VP8L), no animation ──
    private static bool WebP(ReadOnlySpan<byte> data, out ReceiptImageInfo? info, ref string error)
    {
        info = null;
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        if (riffSize + 8L != data.Length && riffSize + 9L != data.Length) return false; // tolerate one pad byte
        var pos = 12;
        long width = 0, height = 0;
        bool extended = false, sawImage = false;
        while (pos + 8 <= data.Length)
        {
            var name = data.Slice(pos, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4));
            if (size > (uint)(data.Length - pos - 8)) return false;
            var body = data.Slice(pos + 8, (int)size);
            if (name.SequenceEqual("VP8X"u8))
            {
                if (body.Length < 10) return false;
                if ((body[0] & 0x02) != 0) { error = Animated; return false; }
                width = 1 + (body[4] | body[5] << 8 | body[6] << 16);
                height = 1 + (body[7] | body[8] << 8 | body[9] << 16);
                extended = true;
            }
            else if (name.SequenceEqual("VP8 "u8))
            {
                if (body.Length < 10 || body[3] != 0x9D || body[4] != 0x01 || body[5] != 0x2A) return false;
                if (!extended)
                {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2)) & 0x3FFF;
                    height = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2)) & 0x3FFF;
                }
                sawImage = true;
            }
            else if (name.SequenceEqual("VP8L"u8))
            {
                if (body.Length < 5 || body[0] != 0x2F) return false;
                if (!extended)
                {
                    var bits = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
                    width = (bits & 0x3FFF) + 1;
                    height = ((bits >> 14) & 0x3FFF) + 1;
                }
                sawImage = true;
            }
            else if (name.SequenceEqual("ANIM"u8) || name.SequenceEqual("ANMF"u8))
            {
                error = Animated;
                return false;
            }
            pos += 8 + (int)size + (int)(size & 1);
        }
        if (!sawImage) return false;
        if (!Dimensions(width, height, ref error)) return false;
        info = new ReceiptImageInfo("image/webp", "webp", (int)width, (int)height);
        return true;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>PNG chunk CRC (ISO 3309 / ITU-T V.42).</summary>
    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in bytes) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
