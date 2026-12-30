using Spending.Contracts;
using Storage.Domain.Shared.Contracts.Requests;
using Storage.Domain.Shared.Images;
using Storage.Integration.Drivers;
using Wallets.Api.Services;
using XFramework.Core.Patterns;
using XFramework.Domain.Shared.Contracts.Requests;

namespace Wallets.Api.Features.Spending.Shared;

/// <summary>
/// Receipt photos on Spending entries. Wallets owns the entry↔photo link and checks that the signed-in actor owns the
/// entry (own wallet, trusted tenant) before every upload, view or removal. Storage keeps the file private and binds
/// it to the same actor, entry and receipt purpose. Photos are metadata: no ledger entry, amount or balance changes.
/// </summary>
public sealed class SpendingPhotoService(DbContext db, IWalletRequestContextResolver resolver,
    IWalletFeatureGateService features, IStorageServiceWrapper storage, ILogger<SpendingPhotoService> logger)
{
    private async Task<Result<WalletRequestContext>> OwnerAsync(RequestBase request, CancellationToken ct)
    {
        var result = resolver.Resolve(request);
        if (!result.IsSuccess) return result;
        if (result.Data!.ActorCredentialId is not { } owner || owner == Guid.Empty)
            return Result<WalletRequestContext>.Forbidden("A signed-in owner is required.");
        var feature = await features.EnsureEnabledAsync(result.Data.TenantId, TenantModuleFeatureKeys.Wallets, ct);
        return feature.IsSuccess ? result : Result<WalletRequestContext>.Failure(feature.Message!, feature.StatusCode);
    }

    /// <summary>Same ownership rule as entry annotations: an available-bucket ledger line on the actor's own, live wallet.</summary>
    private Task<bool> OwnsEntryAsync(WalletRequestContext c, Guid entryId, CancellationToken ct) =>
        db.Set<WalletLedgerEntry>().AnyAsync(x => x.Id == entryId && x.TenantId == c.TenantId && !x.IsDeleted &&
            x.Wallet != null && x.Wallet.TenantId == c.TenantId && x.Wallet.CredentialId == c.ActorCredentialId && !x.Wallet.IsDeleted &&
            x.Operation.TenantId == c.TenantId && !x.Operation.IsDeleted && x.BalanceBucket == WalletBalanceBucket.Available, ct);

    public async Task<Result<SpendingPhoto>> AttachAsync(AttachSpendingPhotoRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result<SpendingPhoto>.Failure(owner.Message!, owner.StatusCode);
        var c = owner.Data!;
        if (request.EntryId == Guid.Empty) return Result<SpendingPhoto>.Failure("Choose an entry.", 400);
        // Reject bad files before any Storage call; Storage validates again on its side.
        if (!ReceiptImage.TryInspect(request.Bytes, out var image, out var error)) return Result<SpendingPhoto>.Failure(error, 400);
        if (!await OwnsEntryAsync(c, request.EntryId, ct)) return Result<SpendingPhoto>.NotFound("Entry not found.");
        var count = await db.Set<SpendingPhotoAttachment>().CountAsync(x =>
            x.TenantId == c.TenantId && x.OwnerId == c.ActorCredentialId && x.EntryId == request.EntryId, ct);
        if (count >= SpendingPhotoLimits.MaxPerEntry)
            return Result<SpendingPhoto>.Failure($"An entry can have up to {SpendingPhotoLimits.MaxPerEntry} photos. Remove one first.", 409);

        // 1. Store the file. Storage creates it unclaimed (with a deadline): if anything after this fails, or the
        //    response never arrives, Storage maintenance removes the file. A retry simply uploads a new file.
        var upload = await storage.UploadSpendingReceiptFile(new UploadSpendingReceiptFileRequest
        {
            Metadata = request.Metadata, EntryId = request.EntryId, Bytes = request.Bytes
        }, ct);
        if (!upload.IsSuccess || upload.Response is not { } file)
            return Result<SpendingPhoto>.Failure(upload.Message ?? "The photo couldn't be stored. Try again.", StatusOf(upload.HttpStatusCode, 502));

        // 2. Link it, serialised per owner+entry so concurrent uploads can't pass the per-entry limit.
        var row = new SpendingPhotoAttachment
        {
            Id = Guid.NewGuid(), TenantId = c.TenantId, OwnerId = c.ActorCredentialId!.Value, EntryId = request.EntryId,
            StorageFileId = file.Id, ContentType = image!.ContentType, SizeBytes = request.Bytes.Length,
            Width = image.Width, Height = image.Height, CreatedAt = DateTime.UtcNow
        };
        var linked = await LinkAsync(c, row, ct);
        if (!linked.IsSuccess)
        {
            await TryDeleteFileAsync(request.Metadata, request.EntryId, file.Id);
            return Result<SpendingPhoto>.Failure(linked.Message!, linked.StatusCode);
        }

        // 3. Claim it so maintenance keeps it. If the claim can't be confirmed, unlink and delete rather than keep a
        //    link to a file that maintenance would later remove.
        if (!await ClaimAsync(request.Metadata, request.EntryId, file.Id))
        {
            await UnlinkAsync(row.Id, ct);
            await TryDeleteFileAsync(request.Metadata, request.EntryId, file.Id);
            return Result<SpendingPhoto>.Failure("The photo couldn't be saved. Try again.", 502);
        }
        return Result<SpendingPhoto>.Success(ToContract(row));
    }

    private async Task<Result> LinkAsync(WalletRequestContext c, SpendingPhotoAttachment row, CancellationToken ct)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var lockKey = $"wallets:spending-photos:{c.TenantId:D}:{row.OwnerId:D}:{row.EntryId:D}";
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
            if (!await OwnsEntryAsync(c, row.EntryId, ct))
                return Result.NotFound("Entry not found.");
            var count = await db.Set<SpendingPhotoAttachment>().CountAsync(x =>
                x.TenantId == c.TenantId && x.OwnerId == row.OwnerId && x.EntryId == row.EntryId, ct);
            if (count >= SpendingPhotoLimits.MaxPerEntry)
                return Result.Failure($"An entry can have up to {SpendingPhotoLimits.MaxPerEntry} photos. Remove one first.", 409);
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Success();
        }
        catch (DbUpdateException ex)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "Receipt photo link could not be saved for entry {EntryId}", row.EntryId);
            return Result.Failure("The photo couldn't be attached. Try again.", 409);
        }
    }

    private async Task<bool> ClaimAsync(XFramework.Domain.Shared.BusinessObjects.RequestMetadata metadata, Guid entryId, Guid fileId)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var claim = await storage.ClaimSpendingReceiptFile(new ClaimSpendingReceiptFileRequest
                {
                    Metadata = metadata, EntryId = entryId, StorageFileId = fileId
                }, cts.Token);
                if (claim.IsSuccess) return true;
                logger.LogWarning("Receipt file {FileId} claim attempt {Attempt} failed: {Message}", fileId, attempt + 1, claim.Message);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Receipt file {FileId} claim attempt {Attempt} failed", fileId, attempt + 1);
            }
        }
        return false;
    }

    private async Task UnlinkAsync(Guid rowId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await db.Set<SpendingPhotoAttachment>().Where(x => x.Id == rowId).ExecuteDeleteAsync(CancellationToken.None);
    }

    public async Task<Result> RemoveAsync(RemoveSpendingPhotoRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result.Failure(owner.Message!, owner.StatusCode);
        var c = owner.Data!;
        // The link must be the actor's and the entry must still be on the actor's own live wallet.
        if (!await OwnsEntryAsync(c, request.EntryId, ct)) return Result.NotFound("Photo not found.");
        var row = await db.Set<SpendingPhotoAttachment>().AsTracking().SingleOrDefaultAsync(x =>
            x.Id == request.PhotoId && x.EntryId == request.EntryId && x.TenantId == c.TenantId && x.OwnerId == c.ActorCredentialId, ct);
        if (row is null) return Result.NotFound("Photo not found.");
        // Delete the file first, then unlink: if Storage can't delete right now the link stays, the photo still shows,
        // and removing again retries. A file Storage no longer has (404) is already gone, so the link can go too.
        var deleted = await storage.DeleteSpendingReceiptFile(new DeleteSpendingReceiptFileRequest
        {
            Metadata = request.Metadata, EntryId = row.EntryId, StorageFileId = row.StorageFileId
        }, ct);
        if (!deleted.IsSuccess && deleted.HttpStatusCode != System.Net.HttpStatusCode.NotFound)
            return Result.Failure(deleted.Message ?? "The photo couldn't be removed right now. Try again.", StatusOf(deleted.HttpStatusCode, 502));
        db.Remove(row);
        await db.SaveChangesAsync(ct);
        return Result.Success("Photo removed");
    }

    public async Task<Result<SpendingPhotoUrl>> GetUrlAsync(GetSpendingPhotoUrlRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result<SpendingPhotoUrl>.Failure(owner.Message!, owner.StatusCode);
        var c = owner.Data!;
        if (!await OwnsEntryAsync(c, request.EntryId, ct)) return Result<SpendingPhotoUrl>.NotFound("Photo not found.");
        var row = await db.Set<SpendingPhotoAttachment>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.PhotoId && x.EntryId == request.EntryId && x.TenantId == c.TenantId && x.OwnerId == c.ActorCredentialId, ct);
        if (row is null) return Result<SpendingPhotoUrl>.NotFound("Photo not found.");
        var url = await storage.GetSpendingReceiptDownloadUrl(new GetSpendingReceiptDownloadUrlRequest
        {
            Metadata = request.Metadata, EntryId = row.EntryId, StorageFileId = row.StorageFileId
        }, ct);
        if (!url.IsSuccess || url.Response is not { } signed || string.IsNullOrEmpty(signed.Url))
            return Result<SpendingPhotoUrl>.Failure(url.Message ?? "The photo can't be opened right now.", StatusOf(url.HttpStatusCode, 502));
        return Result<SpendingPhotoUrl>.Success(new SpendingPhotoUrl { PhotoId = row.Id, Url = signed.Url, ExpiresAt = signed.ExpiresAt });
    }

    /// <summary>Photos for a page of activity lines, one query, owner-scoped.</summary>
    public static async Task<Dictionary<Guid, List<SpendingPhoto>>> ForEntriesAsync(DbContext db, Guid tenantId, Guid ownerId,
        IReadOnlyCollection<Guid> entryIds, CancellationToken ct)
    {
        if (entryIds.Count == 0) return [];
        var rows = await db.Set<SpendingPhotoAttachment>().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OwnerId == ownerId && entryIds.Contains(x.EntryId))
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        return rows.GroupBy(x => x.EntryId).ToDictionary(g => g.Key, g => g.Select(ToContract).ToList());
    }

    private static SpendingPhoto ToContract(SpendingPhotoAttachment x) => new()
    {
        Id = x.Id, EntryId = x.EntryId, ContentType = x.ContentType, SizeBytes = x.SizeBytes,
        Width = x.Width, Height = x.Height, CreatedAt = x.CreatedAt
    };

    private async Task TryDeleteFileAsync(XFramework.Domain.Shared.BusinessObjects.RequestMetadata metadata, Guid entryId, Guid fileId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var deleted = await storage.DeleteSpendingReceiptFile(new DeleteSpendingReceiptFileRequest
            {
                Metadata = metadata, EntryId = entryId, StorageFileId = fileId
            }, cts.Token);
            if (!deleted.IsSuccess) logger.LogWarning("Receipt file {FileId} was unlinked but not deleted: {Message}", fileId, deleted.Message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Receipt file {FileId} was unlinked but not deleted", fileId);
        }
    }

    private static int StatusOf(System.Net.HttpStatusCode? code, int fallback) =>
        code is { } c && (int)c >= 400 ? (int)c : fallback;
}
