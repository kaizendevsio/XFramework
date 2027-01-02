namespace XFramework.Domain.Shared.Contracts;

public static class StorageUploadPurposes
{
    public const string ChatAttachment = "communications.chat";

    /// <summary>Receipt photo bound to one Spending entry (Identifier = ledger entry ID) and its uploader. Wallets-only.</summary>
    public const string SpendingReceipt = "wallets.spending.receipt";
}
