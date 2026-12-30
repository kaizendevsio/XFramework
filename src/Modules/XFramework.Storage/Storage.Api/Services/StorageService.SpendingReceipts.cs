using System.Security.Cryptography;
using Storage.Domain.Shared.Images;
using XFramework.Core.Patterns;
using XFramework.Domain.Shared.BusinessObjects;

namespace Storage.Api.Services;

/// <summary>
/// Receipt photos for Spending entries. Wallets owns the entry and checks that the signed-in actor owns it. Storage
/// additionally binds every file to that actor (UploadedByCredentialId), the entry (Identifier) and the receipt
/// purpose, keeps it private, and only serves or deletes it for the same Wallets caller and actor. Generic download
/// URLs refuse receipt-purpose files, so no tenant-wide path can reach them.
/// </summary>
public sealed partial class StorageService
{
    private const int ReceiptUrlMinutes = 10;

    public async Task<Result<StorageFileResponse>> UploadSpendingReceiptFileAsync(
        UploadSpendingReceiptFileRequest request, CancellationToken ct = default)
    {
        if (!IsWalletsCaller() || trustedInvocationContextAccessor.Current?.Actor is not { CredentialId: var owner } || owner == Guid.Empty)
            return Result<StorageFileResponse>.Forbidden("Receipt photos require a Wallets actor invocation");
        if (request.EntryId == Guid.Empty)
            return Result<StorageFileResponse>.Failure("Entry ID is required", 400);
        if (!ReceiptImage.TryInspect(request.Bytes, out var image, out var error))
            return Result<StorageFileResponse>.Failure(error, 400);
        var bytes = request.Bytes; // stored exactly as validated; never re-encoded

        var metadata = await EnsureUploadMetadataAsync(new()
        {
            Metadata = request.Metadata, ContentType = image!.ContentType,
            IdentifierGroupName = "Wallets", IdentifierName = "Spending receipts"
        }, ct);
        if (!metadata.IsSuccess) return Result<StorageFileResponse>.Failure(metadata.Message, metadata.StatusCode);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var session = await CreateUploadSessionCoreAsync(new()
        {
            Metadata = request.Metadata, FileName = $"receipt.{image.Extension}", ContentType = image.ContentType,
            TypeId = metadata.Data!.TypeId, StorageFileIdentifierId = metadata.Data.StorageFileIdentifierId,
            Identifier = request.EntryId, TotalSizeBytes = bytes.Length, ChunkSizeBytes = bytes.Length,
            ExpectedSha256Hash = hash, Visibility = StorageFileVisibility.Private,
            // Unclaimed until Wallets has linked it: a failed or uncertain link is cleaned up by maintenance.
            RequireClaim = true
        }, owner, StorageUploadPurposes.SpendingReceipt, ct);
        if (!session.IsSuccess) return Result<StorageFileResponse>.Failure(session.Message, session.StatusCode);
        var completed = false;
        try
        {
            var part = await UploadPartAsync(new()
            {
                Metadata = request.Metadata, UploadSessionId = session.Data!.Id,
                PartNumber = 1, OffsetBytes = 0, ChunkBytes = bytes, PartSha256Hash = hash
            }, ct);
            if (!part.IsSuccess) return Result<StorageFileResponse>.Failure(part.Message, part.StatusCode);
            var result = await CompleteUploadAsync(new()
            {
                Metadata = request.Metadata, UploadSessionId = session.Data!.Id, ExpectedSha256Hash = hash
            }, ct);
            completed = result.IsSuccess;
            return result;
        }
        finally
        {
            if (!completed)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await AbortUploadAsync(new() { Metadata = request.Metadata, UploadSessionId = session.Data!.Id }, cleanup.Token); }
                catch (Exception ex) { logger.LogWarning(ex, "Could not abort failed receipt upload {SessionId}", session.Data!.Id); }
            }
        }
    }

    public async Task<Result<StorageDownloadUrlResponse>> GetSpendingReceiptDownloadUrlAsync(
        GetSpendingReceiptDownloadUrlRequest request, CancellationToken ct = default)
    {
        var file = await FindReceiptFileAsync(request.StorageFileId, request.EntryId, request.Metadata, tracking: false, ct);
        if (file is null) return Result<StorageDownloadUrlResponse>.NotFound("Receipt photo not found");
        return await GetDownloadUrlCoreAsync(new GetStorageDownloadUrlRequest
        {
            Metadata = request.Metadata, StorageFileId = file.Id, ExpirationMinutes = ReceiptUrlMinutes
        }, true, ct);
    }

    public async Task<Result<StorageFileResponse>> ClaimSpendingReceiptFileAsync(
        ClaimSpendingReceiptFileRequest request, CancellationToken ct = default)
    {
        var file = await FindReceiptFileAsync(request.StorageFileId, request.EntryId, request.Metadata, tracking: false, ct);
        if (file is null) return Result<StorageFileResponse>.NotFound("Receipt photo not found");
        return await ClaimFileAsync(new ClaimStorageFileRequest { Metadata = request.Metadata, StorageFileId = file.Id }, ct);
    }

    public async Task<Result> DeleteSpendingReceiptFileAsync(
        DeleteSpendingReceiptFileRequest request, CancellationToken ct = default)
    {
        var file = await FindReceiptFileAsync(request.StorageFileId, request.EntryId, request.Metadata, tracking: true, ct);
        if (file is null) return Result.NotFound("Receipt photo not found");
        var now = DateTime.UtcNow;
        file.Status = StorageFileStatus.Deleted;
        file.RetentionUntil = now.AddDays(Math.Max(1, storageOptions.RetentionDays));
        file.ModifiedAt = now;
        db.Set<StorageFile>().Remove(file); // soft delete; physical removal happens in retention cleanup
        await db.SaveChangesAsync(ct);
        return Result.Success("Receipt photo removed");
    }

    /// <summary>The receipt file, only for the Wallets caller acting as the uploader, in the trusted tenant, for this entry.</summary>
    private async Task<StorageFile?> FindReceiptFileAsync(Guid storageFileId, Guid entryId, RequestMetadata metadata, bool tracking, CancellationToken ct)
    {
        if (!IsWalletsCaller() || trustedInvocationContextAccessor.Current?.Actor?.CredentialId is not { } actor ||
            actor == Guid.Empty || storageFileId == Guid.Empty || entryId == Guid.Empty)
            return null;
        var tenant = await ResolveTenantIdAsync(metadata, ct);
        if (!tenant.IsSuccess) return null;
        var query = tracking ? db.Set<StorageFile>().AsTracking() : db.Set<StorageFile>().AsNoTracking();
        return await query.FirstOrDefaultAsync(file =>
            file.Id == storageFileId && file.TenantId == tenant.Data && file.Identifier == entryId &&
            file.UploadPurpose == StorageUploadPurposes.SpendingReceipt && file.UploadedByCredentialId == actor &&
            !file.IsDeleted && file.IsEnabled, ct);
    }

    private bool IsWalletsCaller() => string.Equals(
        trustedInvocationContextAccessor.Current?.Service?.ClientId,
        XFrameworkServiceNames.Wallets, StringComparison.Ordinal);
}
