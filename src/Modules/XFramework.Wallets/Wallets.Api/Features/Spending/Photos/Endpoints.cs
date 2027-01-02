using System.Buffers;
using Spending.Contracts;
using Wallets.Api.Features.Spending.Shared;
using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Wallets.Api.Features.Spending.Photos;

/// <summary>Bolt path for attaching a receipt photo (binary in MemoryPack). Browsers use the binary REST route below.</summary>
public static class AttachSpendingPhotoEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    public static Task<Result<SpendingPhoto>> Handle(AttachSpendingPhotoRequest request, SpendingPhotoService service, CancellationToken ct)
        => service.AttachAsync(request, ct);
}

public static class RemoveSpendingPhotoEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    [MapPost("/api/wallets/spending/entries/photos/remove", Tags = ["Spending"], RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update],
        Summary = "Remove a receipt photo", Description = "Unlinks one of the caller's receipt photos from their entry and deletes the private file.")]
    public static Task<Result> Handle(RemoveSpendingPhotoRequest request, SpendingPhotoService service, CancellationToken ct)
        => service.RemoveAsync(request, ct);
}

public static class GetSpendingPhotoUrlEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.View])]
    [MapPost("/api/wallets/spending/entries/photos/url", Tags = ["Spending"], RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.View],
        Summary = "Open a receipt photo", Description = "Returns a short-lived signed URL for one of the caller's receipt photos.")]
    public static Task<Result<SpendingPhotoUrl>> Handle(GetSpendingPhotoUrlRequest request, SpendingPhotoService service, CancellationToken ct)
        => service.GetUrlAsync(request, ct);
}

/// <summary>
/// <c>POST /api/wallets/spending/entries/{entryId}/photos</c> with the raw image as the body (image/jpeg, image/png,
/// image/webp or application/octet-stream), up to 10 MB. Not JSON: photos are never base64-encoded. The actor token
/// is checked like every Wallets route (signed-in actor, actor tenant, wallets:update) and the service checks entry
/// ownership; the tenant module feature gate for /api/wallets applies as well.
/// </summary>
public static class SpendingPhotoUploadEndpoint
{
    public const string Route = "/api/wallets/spending/entries/{entryId:guid}/photos";

    public static IEndpointRouteBuilder MapSpendingPhotoUploadEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, HandleAsync)
            .Accepts<byte[]>("image/jpeg", "image/png", "image/webp", "application/octet-stream")
            .WithTags("Spending")
            .WithSummary("Attach a receipt photo")
            .WithDescription("Uploads one receipt photo (JPEG, PNG or WebP, up to 10 MB) to one of the caller's entries.")
            .RequireAuthorization();
        return app;
    }

    private static async Task<IResult> HandleAsync(Guid entryId, HttpRequest http, IHttpTrustedInvocationAuthorizer authorizer,
        IActorAccessTokenScope actorAccessTokenScope, SpendingPhotoService service, CancellationToken ct)
    {
        if (!IsAllowedContentType(http.ContentType))
            return TypedResults.Problem(detail: "Send the photo as image/jpeg, image/png or image/webp.", statusCode: StatusCodes.Status415UnsupportedMediaType);
        if (http.ContentLength is > SpendingPhotoLimits.MaxBytes)
            return TypedResults.Problem(detail: "Photos can be up to 10 MB.", statusCode: StatusCodes.Status413PayloadTooLarge);

        var metadata = new RequestMetadata { RequestId = Guid.NewGuid(), OperationName = nameof(AttachSpendingPhotoRequest) };
        // Keep the actor available to the downstream Storage wrapper, like generated REST handlers do.
        var authorizationHeader = http.Headers.Authorization.ToString();
        var actorToken = authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorizationHeader[7..].Trim() : null;
        using var actorTokenLease = string.IsNullOrWhiteSpace(actorToken) ? null : actorAccessTokenScope.Push(actorToken);
        var invocation = await authorizer.AuthorizeAsync(authorizationHeader,
            http.Headers["X-XFramework-Service-Authorization"].ToString(), metadata,
            new InvocationAuthorizationPolicy
            {
                ActorRequirement = ActorRequirement.Required,
                TenantAccessMode = TenantAccessMode.ActorTenant,
                RequireServiceIdentity = false,
                RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update]
            }, ct);
        if (!invocation.IsSuccess) return TypedResults.Problem(detail: invocation.Error, statusCode: invocation.StatusCode);

        byte[] bytes;
        try { bytes = await ReadBoundedAsync(http.Body, ct); }
        catch (InvalidDataException) { return TypedResults.Problem(detail: "Photos can be up to 10 MB.", statusCode: StatusCodes.Status413PayloadTooLarge); }

        var result = await service.AttachAsync(new AttachSpendingPhotoRequest { Metadata = metadata, EntryId = entryId, Bytes = bytes }, ct);
        return result.IsSuccess
            ? Results.Json(result.Data, statusCode: StatusCodes.Status201Created)
            : TypedResults.Problem(detail: result.Message, statusCode: result.StatusCode);
    }

    private static bool IsAllowedContentType(string? contentType)
    {
        var type = contentType?.Split(';')[0].Trim().ToLowerInvariant();
        return type is "image/jpeg" or "image/png" or "image/webp" or "application/octet-stream";
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream body, CancellationToken ct)
    {
        await using var buffer = new MemoryStream();
        var rented = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            var total = 0;
            while (true)
            {
                var read = await body.ReadAsync(rented.AsMemory(0, rented.Length), ct);
                if (read == 0) return buffer.ToArray();
                total += read;
                if (total > SpendingPhotoLimits.MaxBytes) throw new InvalidDataException("Photo exceeds the limit.");
                await buffer.WriteAsync(rented.AsMemory(0, read), ct);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
