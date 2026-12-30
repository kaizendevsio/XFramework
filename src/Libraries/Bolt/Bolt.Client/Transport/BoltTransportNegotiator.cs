using System.Net.WebSockets;
using Bolt.Protocol.Transport;
using Microsoft.Extensions.Logging;

namespace Bolt.Client.Transport;

/// <summary>
/// Tries transports in priority order and returns the first working IBoltConnection.
/// WebTransport -> WebSocket. Each attempt has a configurable timeout.
/// QUIC is not used for RPC transport (only for media datagrams via BoltMediaStream).
/// </summary>
public sealed class BoltTransportNegotiator
{
    private readonly ILogger _logger;

    /// <summary>The transport that was used for the last successful connection.</summary>
    public BoltTransport? LastTransportUsed { get; private set; }

    public BoltTransportNegotiator(ILogger logger) => _logger = logger;

    public async Task<IBoltConnection> ConnectAsync(Uri serverUri, BoltClientOptions options, CancellationToken ct)
    {
        var endpoint = serverUri.GetLeftPart(UriPartial.Path);
        string? failure = null;
        BoltConnectFailure? failureCode = null;
        foreach (var transport in options.PreferredTransports)
        {
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(options.TransportAttemptTimeoutMs);

                IBoltConnection? conn = transport switch
                {
                    BoltTransport.WebTransport => await TryWebTransportAsync(serverUri, attemptCts.Token),
                    BoltTransport.WebSocket => await TryWebSocketAsync(serverUri, options, attemptCts.Token),
                    _ => null
                };

                if (conn is not null)
                {
                    LastTransportUsed = transport;
                    _logger.LogInformation("Bolt connected via {Transport} to {Uri}", transport, endpoint);
                    return conn;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failure = "Timeout";
                failureCode = BoltConnectFailure.UpgradeTimeout;
                _logger.LogDebug("Transport {Transport} timed out, trying next", transport);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Browser/socket exception messages can contain the one-use ticket or access token.
                failure = ex is WebSocketException socket
                    ? $"{ex.GetType().Name} ({socket.WebSocketErrorCode})"
                    : ex.GetType().Name;
                // Classified by exception type at this branch only, never by its message.
                failureCode = ex is WebSocketException
                    ? BoltConnectFailure.UpgradeSocket
                    : BoltConnectFailure.UpgradeFailed;
                _logger.LogDebug("Transport {Transport} failed ({Failure}), trying next", transport, failure);
            }
        }

        // The message text is unchanged for existing callers; the typed code is the supported contract.
        throw new BoltConnectException(
            failureCode ?? BoltConnectFailure.UpgradeUnavailable,
            $"All transports failed for {endpoint}. Tried: {string.Join(", ", options.PreferredTransports)}. Failure: {failure ?? "Unavailable"}");
    }

    private static Task<IBoltConnection?> TryWebTransportAsync(Uri serverUri, CancellationToken ct)
    {
        // WebTransport client is not available in .NET natively — only via browser APIs.
        // Skipped for .NET server-to-server. Activates in Blazor WASM via JS interop (future).
        return Task.FromResult<IBoltConnection?>(null);
    }

    private static async Task<IBoltConnection?> TryWebSocketAsync(Uri serverUri, BoltClientOptions options, CancellationToken ct)
    {
        var wsScheme = serverUri.Scheme switch
        {
            "https" or "wss" or "quic" => "wss",
            _ => "ws"
        };
        var wsUri = new UriBuilder(serverUri) { Scheme = wsScheme }.Uri;
        var accessToken = await ResolveAccessTokenAsync(options, ct);

        var ws = new ClientWebSocket();
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            if (options.SendAccessTokenAsQueryString || OperatingSystem.IsBrowser())
            {
                wsUri = AppendQueryParameter(wsUri, "access_token", accessToken);
            }
            else
            {
                ws.Options.SetRequestHeader("Authorization", $"Bearer {accessToken}");
            }
        }

        try
        {
            if (options.ConfigureWebSocket is { } configure)
            {
                if (OperatingSystem.IsBrowser()) throw new NotSupportedException("Native WebSocket configuration is unavailable in a browser.");
                await configure(ws.Options, ct);
            }
            await ws.ConnectAsync(wsUri, ct);
            return new WebSocketBoltConnection(ws);
        }
        catch
        {
            ws.Dispose();
            throw;
        }
    }

    private static async ValueTask<string?> ResolveAccessTokenAsync(BoltClientOptions options, CancellationToken ct)
    {
        if (options.AccessTokenProvider is not null)
            return await options.AccessTokenProvider(ct);

        return options.AccessToken;
    }

    private static Uri AppendQueryParameter(Uri uri, string name, string value)
    {
        var builder = new UriBuilder(uri);
        var existingQuery = builder.Query;
        var prefix = string.IsNullOrWhiteSpace(existingQuery)
            ? string.Empty
            : existingQuery.TrimStart('?') + "&";

        builder.Query = prefix + $"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}";
        return builder.Uri;
    }
}

/// <summary>
/// Closed set of Bolt connect failures, decided where each failure happens. A code carries no
/// endpoint, credential, identifier or raw error text, so callers can report it as is.
/// </summary>
public enum BoltConnectFailure
{
    /// <summary>The transport upgrade did not finish within its attempt deadline.</summary>
    UpgradeTimeout = 1,

    /// <summary>The WebSocket upgrade failed (refused, closed or rejected by the server).</summary>
    UpgradeSocket = 2,

    /// <summary>No configured transport is available on this platform.</summary>
    UpgradeUnavailable = 3,

    /// <summary>The upgrade failed for any other reason (credential provider, socket setup).</summary>
    UpgradeFailed = 4,

    /// <summary>No exact, well-formed four-byte registration acknowledgement arrived
    /// (malformed, truncated, surplus bytes, invalid flag, or the transport closed or failed first).</summary>
    AckInvalid = 5,

    /// <summary>The server acknowledged with a different Bolt wire version.</summary>
    AckVersion = 6,

    /// <summary>The server sent a well-formed negative registration acknowledgement.</summary>
    AckRejected = 7,

    /// <summary>Registration send plus acknowledgement did not finish within the acknowledgement deadline.</summary>
    AckTimeout = 8,
}

/// <summary>Implemented by every exception that carries a <see cref="BoltConnectFailure"/>.</summary>
public interface IBoltConnectFailure
{
    BoltConnectFailure Failure { get; }
}

public static class BoltConnectFailureCodes
{
    /// <summary>The fixed, identifier-free diagnostic code for a failure.</summary>
    public static string ToCode(this BoltConnectFailure failure) => failure switch
    {
        BoltConnectFailure.UpgradeTimeout => "upgrade_timeout",
        BoltConnectFailure.UpgradeSocket => "upgrade_socket",
        BoltConnectFailure.UpgradeUnavailable => "upgrade_unavailable",
        BoltConnectFailure.UpgradeFailed => "upgrade_failed",
        BoltConnectFailure.AckInvalid => "ack_invalid",
        BoltConnectFailure.AckVersion => "ack_version",
        BoltConnectFailure.AckRejected => "ack_rejected",
        BoltConnectFailure.AckTimeout => "ack_timeout",
        _ => "upgrade_failed",
    };

    /// <summary>The typed failure carried by <paramref name="exception"/>, or null when it has none.</summary>
    public static BoltConnectFailure? GetBoltConnectFailure(this Exception? exception) =>
        exception is IBoltConnectFailure typed ? typed.Failure : null;
}

/// <summary>
/// A classified upgrade or registration failure. Derives from InvalidOperationException so
/// existing callers keep working; read <see cref="Failure"/> instead of the message.
/// </summary>
public sealed class BoltConnectException : InvalidOperationException, IBoltConnectFailure
{
    public BoltConnectException(BoltConnectFailure failure, string message)
        : base(message) => Failure = failure;

    public BoltConnectFailure Failure { get; }
}

/// <summary>
/// The registration acknowledgement deadline expired (<see cref="BoltConnectFailure.AckTimeout"/>).
/// Derives from TimeoutException to keep the existing timeout semantics.
/// </summary>
public sealed class BoltConnectTimeoutException : TimeoutException, IBoltConnectFailure
{
    public BoltConnectTimeoutException(string message, Exception? innerException)
        : base(message, innerException) { }

    public BoltConnectFailure Failure => BoltConnectFailure.AckTimeout;
}
