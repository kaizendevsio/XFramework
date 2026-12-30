using Spending.Contracts;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>
/// The data source behind the Spending UI. <see cref="LiveSpendingBackend"/> talks to the configured
/// XFramework services; <see cref="DemoSpendingBackend"/> is an in-memory sample used only when the
/// person explicitly chooses "Explore demo". The UI never switches between them on its own.
/// </summary>
public interface ISpendingBackend
{
    Task<(List<SpendingWallet> Wallets, List<WalletOption> Options)> GetWalletsAsync(CancellationToken ct = default);
    Task<List<SpendingEntry>> GetActivityAsync(DateTime month, IReadOnlyList<SpendingWallet> wallets, CancellationToken ct = default);
    Task CreateWalletAsync(Guid typeId, CancellationToken ct = default);
    /// <summary>Records an entry and returns its ID (empty if the backend didn't report one).</summary>
    Task<Guid> RecordAsync(EntryCommand command, SpendingWallet wallet, CancellationToken ct = default);
    Task TransferAsync(TransferCommand command, SpendingWallet source, SpendingWallet target, CancellationToken ct = default);

    /// <summary>The owner's categories, labels, wallet presentation, budgets and preferences.</summary>
    Task<SpendingCustomization> GetCustomizationAsync(CancellationToken ct = default);

    /// <summary>Saves the whole profile. <see cref="SpendingCustomization.Version"/> must match the stored one; returns the saved profile.</summary>
    Task<SpendingCustomization> SaveCustomizationAsync(SpendingCustomization profile, CancellationToken ct = default);

    /// <summary>Changes an entry's category, labels, note or effective date (never its amount or wallet). Returns the saved annotation.</summary>
    Task<SpendingEntryAnnotation> AnnotateEntryAsync(SpendingEntryAnnotation annotation, CancellationToken ct = default);

    /// <summary>Attaches a receipt photo (JPEG, PNG or WebP bytes) to one of the user's entries. Amounts never change.</summary>
    Task<SpendingPhoto> AttachPhotoAsync(Guid entryId, byte[] bytes, string contentType, CancellationToken ct = default);

    Task RemovePhotoAsync(Guid entryId, Guid photoId, CancellationToken ct = default);

    /// <summary>A URL the app can show the photo from: short-lived and signed when live; an in-memory data URL in the demo.</summary>
    Task<SpendingPhotoUrl> GetPhotoUrlAsync(Guid entryId, Guid photoId, CancellationToken ct = default);
}

/// <summary>Live backend: a thin pass-through to <see cref="SpendingApiClient"/>.</summary>
public sealed class LiveSpendingBackend(SpendingApiClient api) : ISpendingBackend
{
    public Task<(List<SpendingWallet> Wallets, List<WalletOption> Options)> GetWalletsAsync(CancellationToken ct = default)
        => api.GetWalletsAsync(ct);

    public Task<List<SpendingEntry>> GetActivityAsync(DateTime month, IReadOnlyList<SpendingWallet> wallets, CancellationToken ct = default)
        => api.GetActivityAsync(month, wallets, ct);

    public Task CreateWalletAsync(Guid typeId, CancellationToken ct = default) => api.CreateWalletAsync(typeId, ct);

    public Task<Guid> RecordAsync(EntryCommand command, SpendingWallet wallet, CancellationToken ct = default)
        => api.RecordAsync(command, wallet, ct);

    public Task<SpendingPhoto> AttachPhotoAsync(Guid entryId, byte[] bytes, string contentType, CancellationToken ct = default)
        => api.AttachPhotoAsync(entryId, bytes, contentType, ct);

    public Task RemovePhotoAsync(Guid entryId, Guid photoId, CancellationToken ct = default) => api.RemovePhotoAsync(entryId, photoId, ct);

    public Task<SpendingPhotoUrl> GetPhotoUrlAsync(Guid entryId, Guid photoId, CancellationToken ct = default)
        => api.GetPhotoUrlAsync(entryId, photoId, ct);

    public Task TransferAsync(TransferCommand command, SpendingWallet source, SpendingWallet target, CancellationToken ct = default)
        => api.TransferAsync(command, source, target, ct);

    public Task<SpendingCustomization> GetCustomizationAsync(CancellationToken ct = default) => api.GetCustomizationAsync(ct);

    public Task<SpendingCustomization> SaveCustomizationAsync(SpendingCustomization profile, CancellationToken ct = default)
        => api.SaveCustomizationAsync(profile, ct);

    public Task<SpendingEntryAnnotation> AnnotateEntryAsync(SpendingEntryAnnotation annotation, CancellationToken ct = default)
        => api.AnnotateEntryAsync(annotation, ct);
}
