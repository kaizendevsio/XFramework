using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Storage.Api.Features.SpendingReceipts;

// Bolt-only, Wallets-only. Wallets has already checked that the actor owns the entry, so ordinary Spending users need
// no Storage capability (and never get storage:manage). Storage still binds each file to the actor, the entry and the
// receipt purpose, keeps it private, and serves or deletes it only for the same actor through Wallets.

public static class UploadSpendingReceiptFileEndpoint
{
    [BoltHandler(RequiredServiceScopes = [XFrameworkServiceScopes.StorageWrite],
        RequiredActorCapabilities = [],
        AllowedServiceCallers = [XFrameworkServiceNames.Wallets])]
    public static Task<Result<StorageFileResponse>> Handle(
        UploadSpendingReceiptFileRequest request, StorageService storage, CancellationToken ct) =>
        storage.UploadSpendingReceiptFileAsync(request, ct);
}

public static class GetSpendingReceiptDownloadUrlEndpoint
{
    [BoltHandler(RequiredServiceScopes = [XFrameworkServiceScopes.StorageRead],
        RequiredActorCapabilities = [],
        AllowedServiceCallers = [XFrameworkServiceNames.Wallets])]
    public static Task<Result<StorageDownloadUrlResponse>> Handle(
        GetSpendingReceiptDownloadUrlRequest request, StorageService storage, CancellationToken ct) =>
        storage.GetSpendingReceiptDownloadUrlAsync(request, ct);
}

public static class DeleteSpendingReceiptFileEndpoint
{
    [BoltHandler(RequiredServiceScopes = [XFrameworkServiceScopes.StorageWrite],
        RequiredActorCapabilities = [],
        AllowedServiceCallers = [XFrameworkServiceNames.Wallets])]
    public static Task<Result> Handle(
        DeleteSpendingReceiptFileRequest request, StorageService storage, CancellationToken ct) =>
        storage.DeleteSpendingReceiptFileAsync(request, ct);
}

public static class ClaimSpendingReceiptFileEndpoint
{
    [BoltHandler(RequiredServiceScopes = [XFrameworkServiceScopes.StorageWrite],
        RequiredActorCapabilities = [],
        AllowedServiceCallers = [XFrameworkServiceNames.Wallets])]
    public static Task<Result<StorageFileResponse>> Handle(
        ClaimSpendingReceiptFileRequest request, StorageService storage, CancellationToken ct) =>
        storage.ClaimSpendingReceiptFileAsync(request, ct);
}
