using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Storage.Api.Services;
using Storage.Domain.Shared.Contracts.Requests;
using Storage.IntegrationTests.Infrastructure;
using XFramework.Domain.Shared.Contracts;
using XFramework.Domain.Shared.ServiceIdentity;
using XFramework.Integration.Security;
using XFramework.TestInfrastructure;

namespace Storage.IntegrationTests;

/// <summary>
/// Receipt photos: only the Wallets service may call, the file is private and bound to the uploading actor, the entry
/// and the receipt purpose, and only that actor (through Wallets) can open, claim or delete it. Generic signed URLs
/// refuse receipt files.
/// </summary>
[TestFixture]
public sealed class SpendingReceiptStorageTests : StorageIntegrationTestBase
{
    [Test]
    public async Task WalletsCaller_StoresPrivateUnclaimedReceipt_BoundToActorAndEntry_BytesUnchanged()
    {
        var owner = Guid.NewGuid();
        var entry = Guid.NewGuid();
        var portrait = ReceiptTestImages.Jpeg(3024, 4032, portraitExif: true);
        await using var db = CreateDbContext();
        var result = await Service(db, owner).UploadSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, Bytes = portrait });
        result.IsSuccess.Should().BeTrue(result.Message);
        result.Data!.Visibility.Should().Be(StorageFileVisibility.Private);
        result.Data.Identifier.Should().Be(entry);
        result.Data.Status.Should().Be(StorageFileStatus.Available);
        result.Data.ContentType.Should().Be("image/jpeg");
        var stored = await db.Set<StorageFile>().AsNoTracking().SingleAsync(f => f.Id == result.Data.Id);
        stored.UploadPurpose.Should().Be(StorageUploadPurposes.SpendingReceipt);
        stored.UploadedByCredentialId.Should().Be(owner);
        stored.UnclaimedUntil.Should().NotBeNull("an unlinked receipt must be cleaned up by maintenance");
        stored.ContentLengthBytes.Should().Be(portrait.Length, "the validated original is stored as is, so EXIF orientation survives");

        var claim = await Service(db, owner).ClaimSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = stored.Id });
        claim.IsSuccess.Should().BeTrue(claim.Message);
        (await db.Set<StorageFile>().AsNoTracking().SingleAsync(f => f.Id == stored.Id)).UnclaimedUntil.Should().BeNull();
    }

    [Test]
    public async Task GenericMutations_ReceiptFile_RejectClaimDeleteAndRestore()
    {
        var owner = Guid.NewGuid();
        var entry = Guid.NewGuid();
        await using var db = CreateDbContext();
        var wallets = Service(db, owner);
        var portal = Service(db, owner, caller: XFrameworkServiceNames.Portal);
        var upload = await wallets.UploadSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, Bytes = ReceiptTestImages.Png() });
        upload.IsSuccess.Should().BeTrue(upload.Message);
        var id = upload.Data!.Id;

        (await portal.ClaimFileAsync(new() { Metadata = CreateMetadata(), StorageFileId = id })).StatusCode.Should().Be(403);
        (await portal.DeleteFileAsync(new() { Metadata = CreateMetadata(), StorageFileId = id })).StatusCode.Should().Be(403);
        (await db.Set<StorageFile>().AsNoTracking().SingleAsync(f => f.Id == id)).UnclaimedUntil.Should().NotBeNull();

        (await wallets.DeleteSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = id })).IsSuccess.Should().BeTrue();
        (await portal.RestoreFileAsync(new() { Metadata = CreateMetadata(), StorageFileId = id })).StatusCode.Should().Be(403);
        (await db.Set<StorageFile>().AnyAsync(f => f.Id == id)).Should().BeFalse();
    }

    [Test]
    public async Task OtherActor_OrWrongEntry_CannotOpenClaimOrDelete_AndGenericUrlRefusesReceipts()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var entry = Guid.NewGuid();
        await using var db = CreateDbContext();
        var file = (await Service(db, owner).UploadSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, Bytes = ReceiptTestImages.Png() })).Data!;

        (await Service(db, other).GetSpendingReceiptDownloadUrlAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id })).StatusCode.Should().Be(404);
        (await Service(db, other).ClaimSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id })).StatusCode.Should().Be(404);
        (await Service(db, other).DeleteSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id })).StatusCode.Should().Be(404);
        (await Service(db, owner).GetSpendingReceiptDownloadUrlAsync(new() { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), StorageFileId = file.Id })).StatusCode.Should().Be(404);
        (await Service(db, owner, tenant: Guid.NewGuid()).GetSpendingReceiptDownloadUrlAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id })).IsSuccess.Should().BeFalse();
        (await Service(db, owner, caller: XFrameworkServiceNames.Portal).GetDownloadUrlAsync(new() { Metadata = CreateMetadata(), StorageFileId = file.Id }))
            .StatusCode.Should().Be(403, "receipt files are only served through Wallets");

        var url = await Service(db, owner).GetSpendingReceiptDownloadUrlAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id });
        url.IsSuccess.Should().BeTrue(url.Message);
        url.Data!.IsPublic.Should().BeFalse();
        url.Data.ExpiresAt.Should().BeBefore(DateTime.UtcNow.AddMinutes(11));

        (await Service(db, owner).DeleteSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id })).IsSuccess.Should().BeTrue();
        (await Service(db, owner).GetSpendingReceiptDownloadUrlAsync(new() { Metadata = CreateMetadata(), EntryId = entry, StorageFileId = file.Id })).StatusCode.Should().Be(404);
    }

    [Test]
    public async Task InvalidOrTruncatedImages_AndNonWalletsCallers_AreRejected()
    {
        await using var db = CreateDbContext();
        var service = Service(db, Guid.NewGuid());
        foreach (var bad in new[] { new byte[200], ReceiptTestImages.Truncated(ReceiptTestImages.Jpeg(), 120), ReceiptTestImages.JpegEndingOnFillBytes(), ReceiptTestImages.Png(badCrc: true) })
            (await service.UploadSpendingReceiptFileAsync(new() { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), Bytes = bad })).StatusCode.Should().Be(400);
        (await Service(db, Guid.NewGuid(), caller: XFrameworkServiceNames.Communications).UploadSpendingReceiptFileAsync(new()
            { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), Bytes = ReceiptTestImages.Jpeg() })).StatusCode.Should().Be(403);
    }

    [Test]
    public async Task Wrapper_NonWalletsServiceCaller_IsRejectedForEveryReceiptOperation()
    {
        using var actor = TestInvocationActorTokenScope.Push(TestInvocationIdentityExtensions.CreateTestActorToken(
            StorageIntegrationTestFixture.TestTenantId, StorageIntegrationTestFixture.TestCredentialId, Guid.NewGuid(), Guid.NewGuid(), [], []));
        var upload = await ServiceWrapper.UploadSpendingReceiptFile(new UploadSpendingReceiptFileRequest
            { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), Bytes = ReceiptTestImages.Jpeg() });
        upload.IsSuccess.Should().BeFalse();
        upload.HttpStatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ServiceWrapper.GetSpendingReceiptDownloadUrl(new GetSpendingReceiptDownloadUrlRequest
            { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), StorageFileId = Guid.NewGuid() })).IsSuccess.Should().BeFalse();
        (await ServiceWrapper.ClaimSpendingReceiptFile(new ClaimSpendingReceiptFileRequest
            { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), StorageFileId = Guid.NewGuid() })).IsSuccess.Should().BeFalse();
        (await ServiceWrapper.DeleteSpendingReceiptFile(new DeleteSpendingReceiptFileRequest
            { Metadata = CreateMetadata(), EntryId = Guid.NewGuid(), StorageFileId = Guid.NewGuid() })).IsSuccess.Should().BeFalse();
    }

    private static StorageService Service(XFramework.Domain.Contexts.AppDbContext db, Guid owner, Guid? tenant = null,
        string caller = XFrameworkServiceNames.Wallets) =>
        new(db, new IntegrationStorageProviderFactory(StorageIntegrationTestFixture.Provider),
            Options.Create(new StorageOptions
            {
                EnforceProviderLimits = false, ProviderProfileName = "integration", BucketPrefix = "xframework-test",
                S3 = new() { Endpoint = "http://storage-provider.integration", Region = "us-east-1",
                    PublicBaseUrl = "https://public.storage.integration" }
            }),
            new ContextAccessor(new TrustedInvocationContext(
                // An ordinary Spending user: no Storage capabilities at all.
                new TrustedActorIdentity(owner, Guid.NewGuid(), tenant ?? StorageIntegrationTestFixture.TestTenantId,
                    Guid.NewGuid(), new HashSet<string>(), new HashSet<string>(), "test", DateTimeOffset.UtcNow.AddMinutes(5)),
                new TrustedServiceIdentity(caller, XFrameworkServiceNames.Storage,
                    new HashSet<string> { XFrameworkServiceScopes.StorageRead, XFrameworkServiceScopes.StorageWrite }, "test"),
                tenant ?? StorageIntegrationTestFixture.TestTenantId, null, Guid.NewGuid())),
            NullLogger<StorageService>.Instance, new StorageMaintenanceSignal());

    private sealed class ContextAccessor(TrustedInvocationContext context) : ITrustedInvocationContextAccessor
    {
        public TrustedInvocationContext? Current => context;
    }
}
