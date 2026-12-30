using MemoryPack;

namespace Spending.Contracts;

/// <summary>Limits for receipt photos on one entry. The server enforces them; clients use them to explain.</summary>
public static class SpendingPhotoLimits
{
    public const int MaxPerEntry = 5;
    public const int MaxBytes = 10 * 1024 * 1024;
}

/// <summary>
/// A receipt photo attached to a Spending entry. The file itself lives privately in Storage; this is the owner's
/// link to it. Photos never change amounts or balances.
/// </summary>
[MemoryPackable]
public partial record SpendingPhoto
{
    public Guid Id { get; init; }
    public Guid EntryId { get; init; }
    public string ContentType { get; init; } = "image/jpeg";
    public long SizeBytes { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public DateTime CreatedAt { get; init; }
}

/// <summary>A short-lived, signed, private URL for viewing one photo. Never a public link.</summary>
[MemoryPackable]
public partial record SpendingPhotoUrl
{
    public Guid PhotoId { get; init; }
    public string Url { get; init; } = "";
    public DateTime ExpiresAt { get; init; }
}
