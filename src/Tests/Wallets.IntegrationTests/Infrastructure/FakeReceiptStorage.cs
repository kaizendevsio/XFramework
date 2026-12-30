using System.Collections.Concurrent;
using System.Net;
using Storage.Domain.Shared.Contracts.Requests;
using Storage.Domain.Shared.Contracts.Responses;
using Storage.Domain.Shared.Images;
using Storage.Integration.Drivers;
using XFramework.Domain.Shared.BusinessObjects;
using XFramework.Integration.Security;

namespace Wallets.IntegrationTests;

/// <summary>
/// In-memory stand-in for Storage's Wallets-only receipt operations. Like Storage, it binds each file to the calling
/// actor, tenant and entry, validates the image, keeps files unclaimed until claimed, and refuses other actors.
/// Other Storage operations are not used by Wallets and throw.
/// </summary>
public sealed class FakeReceiptStorage(ITrustedInvocationContextAccessor trusted, IActorAccessTokenProvider actorTokens) : IStorageServiceWrapper
{
    public sealed record StoredFile(Guid Id, Guid TenantId, Guid OwnerId, Guid EntryId, byte[] Bytes)
    {
        public bool Claimed { get; set; }
        public bool Deleted { get; set; }
        public bool HasForwardedActorToken { get; init; }
    }

    public static readonly ConcurrentDictionary<Guid, StoredFile> Files = new();

    /// <summary>When set, claims fail (to exercise unlink-and-delete).</summary>
    public static volatile bool FailClaims;

    private (Guid Tenant, Guid Actor)? Caller() =>
        trusted.Current is { Actor.CredentialId: var actor, EffectiveTenantId: { } tenant } ? (tenant, actor) : null;

    private StoredFile? Find(Guid fileId, Guid entryId) =>
        Caller() is { } c && Files.TryGetValue(fileId, out var f) && !f.Deleted && f.TenantId == c.Tenant && f.OwnerId == c.Actor && f.EntryId == entryId ? f : null;

    public async Task<QueryResponse<StorageFileResponse>> UploadSpendingReceiptFile(UploadSpendingReceiptFileRequest request, CancellationToken ct = default)
    {
        if (Caller() is not { } c) return new QueryResponse<StorageFileResponse> { HttpStatusCode = HttpStatusCode.Forbidden, Message = "No actor" };
        if (!ReceiptImage.TryInspect(request.Bytes, out var info, out var error))
            return new QueryResponse<StorageFileResponse> { HttpStatusCode = HttpStatusCode.BadRequest, Message = error };
        var file = new StoredFile(Guid.NewGuid(), c.Tenant, c.Actor, request.EntryId, request.Bytes.ToArray())
        { HasForwardedActorToken = !string.IsNullOrWhiteSpace(await actorTokens.GetTokenAsync(ct)) };
        Files[file.Id] = file;
        return new QueryResponse<StorageFileResponse>
        {
            HttpStatusCode = HttpStatusCode.Created,
            Response = new StorageFileResponse { Id = file.Id, TenantId = c.Tenant, Identifier = request.EntryId, ContentType = info!.ContentType }
        };
    }

    public Task<QueryResponse<StorageDownloadUrlResponse>> GetSpendingReceiptDownloadUrl(GetSpendingReceiptDownloadUrlRequest request, CancellationToken ct = default) =>
        Task.FromResult(Find(request.StorageFileId, request.EntryId) is { } f
            ? new QueryResponse<StorageDownloadUrlResponse> { HttpStatusCode = HttpStatusCode.OK, Response = new() { StorageFileId = f.Id, Url = $"https://storage.test/receipts/{f.Id:N}?signature=test", ExpiresAt = DateTime.UtcNow.AddMinutes(10) } }
            : new QueryResponse<StorageDownloadUrlResponse> { HttpStatusCode = HttpStatusCode.NotFound, Message = "Receipt photo not found" });

    public Task<QueryResponse<StorageFileResponse>> ClaimSpendingReceiptFile(ClaimSpendingReceiptFileRequest request, CancellationToken ct = default)
    {
        if (FailClaims) return Task.FromResult(new QueryResponse<StorageFileResponse> { HttpStatusCode = HttpStatusCode.ServiceUnavailable, Message = "Storage unavailable" });
        if (Find(request.StorageFileId, request.EntryId) is not { } f) return Task.FromResult(new QueryResponse<StorageFileResponse> { HttpStatusCode = HttpStatusCode.NotFound });
        f.Claimed = true;
        return Task.FromResult(new QueryResponse<StorageFileResponse> { HttpStatusCode = HttpStatusCode.OK, Response = new StorageFileResponse { Id = f.Id } });
    }

    public Task<CmdResponse> DeleteSpendingReceiptFile(DeleteSpendingReceiptFileRequest request, CancellationToken ct = default)
    {
        if (Find(request.StorageFileId, request.EntryId) is not { } f) return Task.FromResult(new CmdResponse { HttpStatusCode = HttpStatusCode.NotFound });
        f.Deleted = true;
        return Task.FromResult(new CmdResponse { HttpStatusCode = HttpStatusCode.OK });
    }

    // ── Not used by Wallets ──
    private static NotSupportedException Unused() => new("Not used by Wallets.");
    public IStorageFileCrudService StorageFile { get; init; } = null!;
    public IStorageFileTypeCrudService StorageFileType { get; init; } = null!;
    public Task<QueryResponse<StorageFileResponse>> UploadOwnAvatarFile(UploadOwnAvatarFileRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageUploadSessionResponse>> CreateChatStorageUploadSession(CreateChatStorageUploadSessionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageUploadPartResponse>> UploadChatStorageFilePart(UploadChatStorageFilePartRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileResponse>> CompleteChatStorageUploadSession(CompleteChatStorageUploadSessionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<CmdResponse> AbortChatStorageUploadSession(AbortChatStorageUploadSessionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileValidationResponse>> ValidateChatStorageFileReference(ValidateChatStorageFileReferenceRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageDownloadUrlResponse>> GetChatStorageDownloadUrl(GetChatStorageDownloadUrlRequest request, CancellationToken ct = default) => throw Unused();
    public Task<byte[]> ExecuteQueryAsync(byte[] queryDescriptorBytes, CancellationToken ct = default) => throw Unused();
    public Task<byte[]> ExecuteChangesAsync(byte[] saveChangesRequestBytes, CancellationToken ct = default) => throw Unused();
    public IAsyncEnumerable<byte[]> ExecuteQueryStreamAsync(byte[] queryDescriptorBytes, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageUploadMetadataResponse>> EnsureStorageUploadMetadata(EnsureStorageUploadMetadataRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageUploadSessionResponse>> CreateStorageUploadSession(CreateStorageUploadSessionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageUploadPartResponse>> UploadStorageFilePart(UploadStorageFilePartRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageUploadPartListResponse>> ListStorageUploadParts(ListStorageUploadPartsRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileResponse>> CompleteStorageUploadSession(CompleteStorageUploadSessionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileResponse>> ClaimStorageFile(ClaimStorageFileRequest request, CancellationToken ct = default) => throw Unused();
    public Task<CmdResponse> AbortStorageUploadSession(AbortStorageUploadSessionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileResponse>> GetStorageFile(GetStorageFileRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileListResponse>> GetStorageFiles(GetStorageFilesRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageDownloadUrlResponse>> GetStorageDownloadUrl(GetStorageDownloadUrlRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StoragePublicUrlResponse>> GetStoragePublicUrl(GetStoragePublicUrlRequest request, CancellationToken ct = default) => throw Unused();
    public Task<CmdResponse> DeleteStorageFile(DeleteStorageFileRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileResponse>> RestoreStorageFile(RestoreStorageFileRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageRetentionCleanupResponse>> CleanupStorageRetention(CleanupStorageRetentionRequest request, CancellationToken ct = default) => throw Unused();
    public Task<QueryResponse<StorageFileValidationResponse>> ValidateStorageFileReference(ValidateStorageFileReferenceRequest request, CancellationToken ct = default) => throw Unused();
}
