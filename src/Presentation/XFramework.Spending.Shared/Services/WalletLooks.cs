using Spending.Contracts;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>Wallet presentation edits on a profile. Wallets without a saved presentation get one when first edited.</summary>
public static class WalletLooks
{
    public const string DefaultColor = "#898781";

    public static WalletPresentation For(SpendingCustomization profile, SpendingWallet wallet, int order)
        => profile.Wallets.FirstOrDefault(w => w.WalletId == wallet.Id)
           ?? new WalletPresentation { WalletId = wallet.Id, Name = wallet.Name, Color = DefaultColor, Icon = "Wallet", Order = order };

    /// <summary>Every wallet in <paramref name="order"/> gets its position; other saved presentations are kept after them.</summary>
    public static List<WalletPresentation> Reordered(SpendingCustomization profile, IReadOnlyList<SpendingWallet> order)
    {
        var list = order.Select((w, i) => For(profile, w, i) with { Order = i }).ToList();
        list.AddRange(profile.Wallets.Where(p => order.All(w => w.Id != p.WalletId)).Select((p, i) => p with { Order = order.Count + i }));
        return list;
    }

    public static List<WalletPresentation> Upsert(SpendingCustomization profile, WalletPresentation presentation)
    {
        var list = profile.Wallets.ToList();
        var index = list.FindIndex(w => w.WalletId == presentation.WalletId);
        if (index >= 0) list[index] = presentation;
        else list.Add(presentation);
        return list;
    }
}
