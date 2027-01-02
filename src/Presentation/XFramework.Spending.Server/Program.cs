using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("api", client => client.Timeout = TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1_048_576);
var app = builder.Build();

// This host serves the standalone WASM client and forwards its user-authenticated calls.
// No service credentials or privileged registration endpoint are exposed to the browser.
var identity = builder.Configuration["Upstreams:Identity"] ?? "http://127.0.0.1:18261/";
var wallets = builder.Configuration["Upstreams:Wallets"] ?? "http://xeon-dev:9696/";
if (!app.Environment.IsDevelopment() && (!identity.StartsWith("https://") || !wallets.StartsWith("https://")))
    throw new InvalidOperationException("Production API upstreams must use HTTPS.");

MapApi("/identity-api/{**path}", identity, path => path is "api/auth/authenticate" or "api/auth/refresh" or "api/auth/logout");
MapApi("/wallets-api/{**path}", wallets, path => path.StartsWith("api/wallets/", StringComparison.Ordinal) || path is "api/wallets" or "api/wallet-types/" or "api/currencies/");
app.UseBlazorFrameworkFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");
app.Run();

void MapApi(string pattern, string upstream, Func<string, bool> allowed)
{
    app.MapMethods(pattern, ["GET", "POST"], async (HttpContext context, IHttpClientFactory factory, string? path) =>
    {
        if (path is null || !allowed(path) || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
        { context.Response.StatusCode = 404; return; }
        using var message = new HttpRequestMessage(new HttpMethod(context.Request.Method),
            new Uri(new Uri(upstream), path + context.Request.QueryString));
        foreach (var name in new[] { "Authorization", "X-Tenant-Id" })
            if (context.Request.Headers.TryGetValue(name, out var value)) message.Headers.TryAddWithoutValidation(name, value.ToString());
        if (context.Request.Method == "POST")
        {
            // Every call is JSON within the 1 MiB default, except receipt photo uploads: one exact Wallets route,
            // raw image bytes (never base64), up to 10 MB. Wallets re-checks owner, type, structure and size.
            var photoUpload = upstream == wallets && ReceiptUploadPath().IsMatch(path);
            string contentType = "application/json";
            if (photoUpload)
            {
                contentType = context.Request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
                if (contentType is not ("image/jpeg" or "image/png" or "image/webp"))
                { context.Response.StatusCode = 415; return; }
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = ReceiptUploadLimit;
            }
            message.Content = new StreamContent(context.Request.Body);
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            using var response = await factory.CreateClient("api").SendAsync(message, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
            if (response.Headers.RetryAfter is { } retry) context.Response.Headers.RetryAfter = retry.ToString();
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
        catch (HttpRequestException)
        { context.Response.StatusCode = 503; await context.Response.WriteAsJsonAsync(new { title = "The development API is unavailable." }); }
    });
}

partial class Program
{
    private const long ReceiptUploadLimit = 10L * 1024 * 1024 + 1;

    [GeneratedRegex("^api/wallets/spending/entries/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/photos$")]
    private static partial Regex ReceiptUploadPath();
}
