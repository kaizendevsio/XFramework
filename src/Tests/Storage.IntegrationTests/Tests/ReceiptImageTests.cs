using FluentAssertions;
using NUnit.Framework;
using Storage.Domain.Shared.Images;
using XFramework.TestInfrastructure;

// Pure validator tests: deliberately outside the Storage.IntegrationTests namespace so they don't start the
// PostgreSQL/Bolt fixture and run anywhere.
namespace Storage.ReceiptImageTests;

[TestFixture]
[Category(TestCategories.Storage)]
public sealed class ReceiptImageTests
{
    [Test]
    public void ValidJpegPngWebP_AreAccepted_WithTheirSize()
    {
        Inspect(ReceiptTestImages.Jpeg(800, 600)).Should().Be(("image/jpeg", 800, 600));
        Inspect(ReceiptTestImages.Png(320, 200)).Should().Be(("image/png", 320, 200));
        Inspect(ReceiptTestImages.WebP(1024, 768)).Should().Be(("image/webp", 1024, 768));
    }

    [TestCase("receipt.jpg", "image/jpeg")]
    [TestCase("receipt.png", "image/png")]
    [TestCase("receipt.webp", "image/webp")]
    public void RealEncodedReceipts_AreAccepted_AndEveryTruncationIsRejected(string file, string type)
    {
        // Encoded by a real browser (Chrome canvas.toBlob, 600x900 portrait receipt), not hand-built filler.
        var bytes = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Receipts", file));
        Inspect(bytes).Should().Be((type, 600, 900));
        for (var keep = 0; keep < bytes.Length; keep += Math.Max(1, bytes.Length / 400))
            ReceiptImage.TryInspect(bytes.AsSpan(0, keep), out _, out _).Should().BeFalse($"{file} cut to {keep} bytes");
    }

    [Test]
    public void PortraitExifJpeg_IsAccepted_AndInspectionNeverChangesTheBytes()
    {
        var jpeg = ReceiptTestImages.Jpeg(3024, 4032, portraitExif: true);
        var copy = jpeg.ToArray();
        ReceiptImage.TryInspect(jpeg, out var info, out var error).Should().BeTrue(error);
        info!.ContentType.Should().Be("image/jpeg");
        jpeg.Should().Equal(copy, "orientation metadata must survive: stored bytes are the validated original");
    }

    [TestCase("jpeg")]
    [TestCase("png")]
    [TestCase("webp")]
    public void EveryTruncation_IsRejected_WithoutThrowing(string format)
    {
        var image = format switch { "jpeg" => ReceiptTestImages.Jpeg(), "png" => ReceiptTestImages.Png(), _ => ReceiptTestImages.WebP() };
        for (var keep = 0; keep < image.Length; keep++)
        {
            var cut = ReceiptTestImages.Truncated(image, keep);
            var act = () => ReceiptImage.TryInspect(cut, out _, out _);
            act.Should().NotThrow($"{format} cut to {keep} bytes");
            ReceiptImage.TryInspect(cut, out _, out var error).Should().BeFalse($"{format} cut to {keep} bytes");
            error.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Test]
    public void JpegEndingOnFillBytes_IsRejected_WithoutThrowing()
    {
        var jpeg = ReceiptTestImages.JpegEndingOnFillBytes();
        var act = () => ReceiptImage.TryInspect(jpeg, out _, out _);
        act.Should().NotThrow();
        ReceiptImage.TryInspect(jpeg, out _, out _).Should().BeFalse();
        ReceiptImage.TryInspect([0xFF, 0xD8, .. Enumerable.Repeat((byte)0xFF, 100)], out _, out _).Should().BeFalse();
    }

    [Test]
    public void BrokenPngCrc_AndAnimatedImages_AreRejected()
    {
        ReceiptImage.TryInspect(ReceiptTestImages.Png(badCrc: true), out _, out _).Should().BeFalse();
        ReceiptImage.TryInspect(ReceiptTestImages.Png(animated: true), out _, out var error).Should().BeFalse();
        error.Should().Contain("Animated");
    }

    [Test]
    public void SizeAndPixelLimits_AreEnforced()
    {
        ReceiptImage.TryInspect(new byte[10], out _, out var tiny).Should().BeFalse();
        tiny.Should().Contain("too small");
        var huge = new byte[ReceiptImage.MaxBytes + 1];
        ReceiptTestImages.Jpeg().CopyTo(huge, 0);
        ReceiptImage.TryInspect(huge, out _, out var big).Should().BeFalse();
        big.Should().Contain("10 MB");
        ReceiptImage.TryInspect(ReceiptTestImages.Png(13_000, 10), out _, out var wide).Should().BeFalse();
        wide.Should().Contain("too large in pixels");
        ReceiptImage.TryInspect(ReceiptTestImages.Png(8_000, 8_000), out _, out _).Should().BeFalse("64 MP is over the 50 MP cap");
    }

    [Test]
    public void NonImages_AndRandomBytesBehindRealSignatures_NeverThrow()
    {
        ReceiptImage.TryInspect("%PDF-1.7 not an image, padded to be long enough to pass the minimum size check....."u8, out _, out _)
            .Should().BeFalse();
        var random = new Random(1234);
        byte[][] prefixes = [[0xFF, 0xD8], [137, 80, 78, 71, 13, 10, 26, 10], [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8]];
        for (var i = 0; i < 3000; i++)
        {
            var prefix = prefixes[i % prefixes.Length];
            var data = new byte[64 + random.Next(400)];
            random.NextBytes(data);
            prefix.CopyTo(data, 0);
            var act = () => ReceiptImage.TryInspect(data, out _, out _);
            act.Should().NotThrow();
        }
    }

    private static (string, int, int) Inspect(byte[] bytes)
    {
        ReceiptImage.TryInspect(bytes, out var info, out var error).Should().BeTrue(error);
        return (info!.ContentType, info.Width, info.Height);
    }
}
