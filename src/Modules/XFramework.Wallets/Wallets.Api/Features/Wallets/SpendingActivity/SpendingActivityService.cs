using Wallets.Api.Services;
using Wallets.Domain.Shared.Contracts;
using Wallets.Domain.Shared.Contracts.Responses;
using XFramework.Core.Patterns;

namespace Wallets.Api.Features.Wallets.SpendingActivity;

public sealed class SpendingActivityService(DbContext dbContext, IWalletRequestContextResolver resolver,
    IWalletFeatureGateService features)
{
    public async Task<Result<WalletSpendingActivityResponse>> GetAsync(WalletSpendingActivityRequest request, CancellationToken ct = default)
    {
        var validation = await new WalletSpendingActivityValidator().ValidateAsync(request, ct);
        if (!validation.IsValid)
            return Result<WalletSpendingActivityResponse>.Failure("Invalid spending activity period or page.", 400);

        var resolved = resolver.Resolve(request);
        if (!resolved.IsSuccess)
            return Result<WalletSpendingActivityResponse>.Failure(resolved.Message!, resolved.StatusCode);
        var context = resolved.Data!;
        if (context.ActorCredentialId is not { } owner || owner == Guid.Empty)
            return Result<WalletSpendingActivityResponse>.Forbidden("A signed-in wallet owner is required.");
        var feature = await features.EnsureEnabledAsync(context.TenantId, TenantModuleFeatureKeys.Wallets, ct);
        if (!feature.IsSuccess)
            return Result<WalletSpendingActivityResponse>.Failure(feature.Message!, feature.StatusCode);

        // Even administrators see only their own wallets here. All joins stay in the trusted tenant.
        var ledger = dbContext.Set<WalletLedgerEntry>().AsNoTracking()
            .Where(x => x.TenantId == context.TenantId && !x.IsDeleted && x.Wallet != null &&
                x.Wallet.TenantId == context.TenantId && !x.Wallet.IsDeleted && x.Wallet.CredentialId == owner &&
                x.Operation.TenantId == context.TenantId && !x.Operation.IsDeleted &&
                x.BalanceBucket == WalletBalanceBucket.Available);
        var annotated = from line in ledger
            join annotation in dbContext.Set<SpendingAnnotation>().Where(x => x.TenantId == context.TenantId && x.OwnerId == owner)
                on line.Id equals annotation.EntryId into annotations
            from annotation in annotations.DefaultIfEmpty()
            select new { Line = line, Annotation = annotation, Date = annotation == null ? line.CreatedAt : annotation.EffectiveAt };
        var rows = await annotated.Where(x => x.Date >= request.From && x.Date < request.To)
            .OrderByDescending(x => x.Date).ThenBy(x => x.Line.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize + 1)
            .Select(x => new WalletSpendingActivityLine
            {
                Id = x.Line.Id, OperationId = x.Line.OperationId, WalletId = x.Line.WalletId!.Value,
                CreatedAt = x.Line.CreatedAt, OperationType = (int)x.Line.Operation.OperationType,
                Amount = x.Line.Amount, Note = x.Annotation == null ? x.Line.Operation.Reason ?? x.Line.Description : x.Annotation.Note,
                EffectiveAt = x.Date, CategoryId = x.Annotation == null ? null : x.Annotation.CategoryId,
                LabelIds = x.Annotation == null ? new List<Guid>() : x.Annotation.LabelIds.ToList(),
                AnnotationVersion = x.Annotation == null ? 0 : x.Annotation.Version
            }).ToListAsync(ct);

        var page = rows.Take(request.PageSize).ToList();
        var photos = await Spending.Shared.SpendingPhotoService.ForEntriesAsync(dbContext, context.TenantId, owner,
            page.Select(x => x.Id).ToList(), ct);
        return Result<WalletSpendingActivityResponse>.Success(new()
        {
            Items = page.Select(x => photos.TryGetValue(x.Id, out var list) ? x with { Photos = list } : x).ToList(),
            HasMore = rows.Count > request.PageSize
        });
    }
}
