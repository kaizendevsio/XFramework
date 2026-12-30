using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Spending.Contracts;
using Wallets.Domain.Shared.Contracts;
using Wallets.Domain.Shared.Contracts.Requests;
using XFramework.TestInfrastructure;

namespace Wallets.IntegrationTests.Tests;

/// <summary>
/// Receipt photos: owner- and tenant-scoped links to private Storage files. Attaching or removing a photo never changes
/// the ledger or the balance; invalid files never reach Storage; the per-entry limit holds under concurrency; failed
/// links and claims don't leave files behind.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class SpendingPhotoTests : WalletsTestBase
{
    [Test]
    public async Task Owner_AttachesViewsAndRemoves_WithoutChangingLedgerOrBalance()
    {
        var owner = await SeedCredential();
        var (wallet, entryId) = await SeedEntryAsync(owner.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        var before = await LedgerSnapshotAsync(wallet.Id);
        var portrait = ReceiptTestImages.Jpeg(3024, 4032, portraitExif: true);

        var attached = await WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
            { Metadata = CreateMetadata(), EntryId = entryId, Bytes = portrait });
        attached.IsSuccess.Should().BeTrue(attached.Message);
        var photo = attached.Response!;
        photo.ContentType.Should().Be("image/jpeg");
        (photo.Width, photo.Height).Should().Be((3024, 4032));
        var stored = FakeReceiptStorage.Files.Values.Single(f => f.EntryId == entryId);
        stored.Bytes.Should().Equal(portrait, "the original (with its EXIF orientation) is what gets stored");
        stored.Claimed.Should().BeTrue();

        var activity = await ActivityAsync();
        activity.Single(x => x.Id == entryId).Photos.Should().ContainSingle(p => p.Id == photo.Id);
        var url = await WalletsTestFixture.ServiceWrapper.GetSpendingPhotoUrl(new GetSpendingPhotoUrlRequest
            { Metadata = CreateMetadata(), EntryId = entryId, PhotoId = photo.Id });
        url.IsSuccess.Should().BeTrue(url.Message);
        url.Response!.Url.Should().StartWith("https://storage.test/receipts/");
        url.Response.ExpiresAt.Should().BeAfter(DateTime.UtcNow);

        var removed = await WalletsTestFixture.ServiceWrapper.RemoveSpendingPhoto(new RemoveSpendingPhotoRequest
            { Metadata = CreateMetadata(), EntryId = entryId, PhotoId = photo.Id });
        removed.IsSuccess.Should().BeTrue(removed.Message);
        stored.Deleted.Should().BeTrue();
        (await ActivityAsync()).Single(x => x.Id == entryId).Photos.Should().BeEmpty();
        (await WalletsTestFixture.ServiceWrapper.GetSpendingPhotoUrl(new GetSpendingPhotoUrlRequest
            { Metadata = CreateMetadata(), EntryId = entryId, PhotoId = photo.Id })).HttpStatusCode.Should().Be(HttpStatusCode.NotFound);

        (await LedgerSnapshotAsync(wallet.Id)).Should().Be(before, "photos are metadata; amounts and balances never change");
    }

    [Test]
    public async Task OtherOwner_OrSpoofedTenant_CannotAttachViewOrRemove()
    {
        var owner = await SeedCredential();
        var other = await SeedCredential();
        var (_, entryId) = await SeedEntryAsync(owner.Id);
        Guid photoId;
        using (WalletsTestFixture.PushActor(owner.Id))
        {
            var attached = await WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
                { Metadata = CreateMetadata(), EntryId = entryId, Bytes = ReceiptTestImages.Png() });
            attached.IsSuccess.Should().BeTrue(attached.Message);
            photoId = attached.Response!.Id;
            var spoof = CreateMetadata(); spoof.RequestedTenantId = Guid.NewGuid();
            (await WalletsTestFixture.ServiceWrapper.GetSpendingPhotoUrl(new GetSpendingPhotoUrlRequest
                { Metadata = spoof, EntryId = entryId, PhotoId = photoId })).HttpStatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        using (WalletsTestFixture.PushActor(other.Id))
        {
            var filesBefore = FakeReceiptStorage.Files.Count;
            (await WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
                { Metadata = CreateMetadata(), EntryId = entryId, Bytes = ReceiptTestImages.Png() })).HttpStatusCode.Should().Be(HttpStatusCode.NotFound);
            FakeReceiptStorage.Files.Count.Should().Be(filesBefore, "ownership is checked before anything is stored");
            (await WalletsTestFixture.ServiceWrapper.GetSpendingPhotoUrl(new GetSpendingPhotoUrlRequest
                { Metadata = CreateMetadata(), EntryId = entryId, PhotoId = photoId })).HttpStatusCode.Should().Be(HttpStatusCode.NotFound);
            (await WalletsTestFixture.ServiceWrapper.RemoveSpendingPhoto(new RemoveSpendingPhotoRequest
                { Metadata = CreateMetadata(), EntryId = entryId, PhotoId = photoId })).HttpStatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        await using var db = CreateDbContext();
        (await db.Set<SpendingPhotoAttachment>().CountAsync(x => x.Id == photoId)).Should().Be(1);
    }

    [Test]
    public async Task DeletedWallet_LosesAccessToItsPhotos()
    {
        var owner = await SeedCredential();
        var (wallet, entryId) = await SeedEntryAsync(owner.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        var photo = (await WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
            { Metadata = CreateMetadata(), EntryId = entryId, Bytes = ReceiptTestImages.WebP() })).Response!;
        await using (var db = CreateDbContext())
            await db.Set<Wallet>().Where(x => x.Id == wallet.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        (await WalletsTestFixture.ServiceWrapper.GetSpendingPhotoUrl(new GetSpendingPhotoUrlRequest
            { Metadata = CreateMetadata(), EntryId = entryId, PhotoId = photo.Id })).HttpStatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task InvalidFiles_AreRejected_BeforeStorage()
    {
        var owner = await SeedCredential();
        var (_, entryId) = await SeedEntryAsync(owner.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        var filesBefore = FakeReceiptStorage.Files.Count;
        byte[][] bad =
        [
            "%PDF-1.7 definitely not an image but long enough to pass the minimum length check..."u8.ToArray(),
            ReceiptTestImages.Truncated(ReceiptTestImages.Jpeg(), 100),
            ReceiptTestImages.JpegEndingOnFillBytes(),
            ReceiptTestImages.Png(badCrc: true),
            ReceiptTestImages.Png(animated: true),
            new byte[SpendingPhotoLimits.MaxBytes + 1]
        ];
        foreach (var bytes in bad)
        {
            var result = await WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
                { Metadata = CreateMetadata(), EntryId = entryId, Bytes = bytes });
            result.HttpStatusCode.Should().Be(HttpStatusCode.BadRequest, result.Message);
        }
        FakeReceiptStorage.Files.Count.Should().Be(filesBefore);
    }

    [Test]
    public async Task PerEntryLimit_HoldsUnderConcurrentUploads_AndRejectedFilesAreRemoved()
    {
        var owner = await SeedCredential();
        var (_, entryId) = await SeedEntryAsync(owner.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        var attempts = Enumerable.Range(0, SpendingPhotoLimits.MaxPerEntry + 3).Select(_ =>
            WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
                { Metadata = CreateMetadata(), EntryId = entryId, Bytes = ReceiptTestImages.Jpeg() })).ToList();
        var results = await Task.WhenAll(attempts);
        results.Count(r => r.IsSuccess).Should().Be(SpendingPhotoLimits.MaxPerEntry);
        results.Where(r => !r.IsSuccess).Should().OnlyContain(r => r.HttpStatusCode == HttpStatusCode.Conflict);
        await using var db = CreateDbContext();
        (await db.Set<SpendingPhotoAttachment>().CountAsync(x => x.EntryId == entryId)).Should().Be(SpendingPhotoLimits.MaxPerEntry);
        var files = FakeReceiptStorage.Files.Values.Where(f => f.EntryId == entryId).ToList();
        files.Count(f => !f.Deleted).Should().Be(SpendingPhotoLimits.MaxPerEntry, "files that lost the race are deleted, not leaked");
        files.Where(f => !f.Deleted).Should().OnlyContain(f => f.Claimed);
    }

    [Test]
    public async Task FailedClaim_UnlinksAndDeletesTheFile()
    {
        var owner = await SeedCredential();
        var (_, entryId) = await SeedEntryAsync(owner.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        FakeReceiptStorage.FailClaims = true;
        try
        {
            var result = await WalletsTestFixture.ServiceWrapper.AttachSpendingPhoto(new AttachSpendingPhotoRequest
                { Metadata = CreateMetadata(), EntryId = entryId, Bytes = ReceiptTestImages.Jpeg() });
            result.IsSuccess.Should().BeFalse();
        }
        finally { FakeReceiptStorage.FailClaims = false; }
        await using var db = CreateDbContext();
        (await db.Set<SpendingPhotoAttachment>().CountAsync(x => x.EntryId == entryId)).Should().Be(0);
        FakeReceiptStorage.Files.Values.Where(f => f.EntryId == entryId).Should().OnlyContain(f => f.Deleted);
    }

    [Test]
    public async Task Http_BinaryUpload_AcceptsImages_RejectsJsonAndMissingCapability()
    {
        var owner = await SeedCredential();
        var (_, entryId) = await SeedEntryAsync(owner.Id);
        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-CredentialId", owner.Id.ToString());
        var route = $"/api/wallets/spending/entries/{entryId}/photos";

        using var json = new StringContent("{\"bytes\":\"AAAA\"}", System.Text.Encoding.UTF8, "application/json");
        (await HttpClient.PostAsync(route, json)).StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);

        using var image = new ByteArrayContent(ReceiptTestImages.Jpeg());
        image.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        var ok = await HttpClient.PostAsync(route, image);
        ok.StatusCode.Should().Be(HttpStatusCode.Created, await ok.Content.ReadAsStringAsync());
        FakeReceiptStorage.Files.Values.Single(x => x.EntryId == entryId).HasForwardedActorToken.Should().BeTrue(
            "the real Storage service requires the signed-in actor in the downstream Bolt envelope");

        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-No-Role", "true");
        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-Capabilities", WalletAuthorizationCapabilities.View);
        using var again = new ByteArrayContent(ReceiptTestImages.Jpeg());
        again.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        (await HttpClient.PostAsync(route, again)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task<(Wallet Wallet, Guid EntryId)> SeedEntryAsync(Guid ownerId)
    {
        var wallet = await SeedWallet(ownerId, 0m);
        using var actor = WalletsTestFixture.PushActor(ownerId);
        var added = await WalletsTestFixture.ServiceWrapper.IncrementWallet(new()
        {
            CredentialId = ownerId, WalletId = wallet.Id, Amount = 42.50m,
            Remarks = "Spending | Salary | Receipt test", IdempotencyKey = Guid.NewGuid().ToString(), Metadata = CreateMetadata()
        });
        added.IsSuccess.Should().BeTrue(added.Message);
        var entry = (await ActivityAsync()).Single(x => x.WalletId == wallet.Id);
        return (wallet, entry.Id);
    }

    private static async Task<List<Wallets.Domain.Shared.Contracts.Responses.WalletSpendingActivityLine>> ActivityAsync()
    {
        var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var result = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(new()
            { From = month, To = month.AddMonths(1), PageSize = 100, Metadata = CreateMetadata() });
        result.IsSuccess.Should().BeTrue(result.Message);
        return result.Response!.Items;
    }

    private async Task<string> LedgerSnapshotAsync(Guid walletId)
    {
        await using var db = CreateDbContext();
        var balance = await db.Set<Wallet>().Where(x => x.Id == walletId).Select(x => x.Balance).SingleAsync();
        var lines = await db.Set<WalletLedgerEntry>().Where(x => x.WalletId == walletId)
            .OrderBy(x => x.Id).Select(x => x.Id + ":" + x.Amount + ":" + x.BalanceBucket).ToListAsync();
        return $"{balance}|{string.Join(",", lines)}";
    }
}
