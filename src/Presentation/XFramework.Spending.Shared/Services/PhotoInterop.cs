using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace XFramework.Spending.Shared.Services;

/// <summary>A photo chosen on this device, prepared in the browser and held there until it is sent or released.</summary>
public sealed record PickedPhoto(string Token, string ContentType, long Size, int Width, int Height, string Preview);

/// <summary>
/// Reads, prepares and hands over receipt photos through <c>spending.js</c>: orientation applied, metadata removed,
/// scaled to at most <see cref="MaxDimension"/> px, sent to .NET as bytes (never base64).
/// </summary>
public sealed class PhotoInterop(IJSRuntime js) : IAsyncDisposable
{
    public const int MaxDimension = 2000;
    private const double Quality = 0.85;
    private IJSObjectReference? _module;

    private async Task<IJSObjectReference> ModuleAsync() =>
        _module ??= await js.InvokeAsync<IJSObjectReference>("import", "./_content/XFramework.Spending.Shared/spending.js");

    /// <summary>The photo chosen in <paramref name="input"/>, or null if none; throws a readable error for unusable files.</summary>
    public async Task<PickedPhoto?> ReadAsync(ElementReference input)
    {
        var module = await ModuleAsync();
        var result = await module.InvokeAsync<ReadResult?>("readPhoto", input, MaxDimension, Quality);
        if (result is null) return null;
        if (!string.IsNullOrEmpty(result.Error)) throw new XFramework.Spending.Core.SpendingException(result.Error);
        return new PickedPhoto(result.Token!, result.Type ?? "image/jpeg", result.Size, result.Width, result.Height, result.Preview!);
    }

    /// <summary>The photo's bytes. Any browser-side failure becomes a readable <see cref="Core.SpendingException"/>.</summary>
    public async Task<byte[]> TakeBytesAsync(PickedPhoto photo)
    {
        try
        {
            var module = await ModuleAsync();
            return await module.InvokeAsync<byte[]?>("takePhotoBytes", photo.Token)
                ?? throw new XFramework.Spending.Core.SpendingException("Choose the photo again.");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException or InvalidOperationException)
        {
            throw new XFramework.Spending.Core.SpendingException("This photo couldn't be read. Choose it again.");
        }
    }

    /// <summary>Frees the browser copy. Never throws: a leftover preview is harmless, a failed save flow isn't.</summary>
    public async Task ReleaseAsync(PickedPhoto photo)
    {
        try { await (await ModuleAsync()).InvokeVoidAsync("releasePhoto", photo.Token); }
        catch (Exception) { /* nothing to recover */ }
    }

    public async ValueTask DisposeAsync()
    {
        try { if (_module is not null) await _module.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }

    private sealed record ReadResult(string? Token, string? Type, long Size, int Width, int Height, string? Preview, string? Error);
}
