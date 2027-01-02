using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Bolt.Protocol;
using Bolt.Protocol.Transport;
using Bolt.Server;
using Communications.Integration.Clients;
using Microsoft.AspNetCore.Connections.Features;
using Communications.Integration.Drivers;
using XFramework.Integration.Security;
using Yap.Contracts;

namespace Yap.Services;

/// <summary>Authenticated Yap voice admission and media relay; encrypted groups forward client-encrypted SFrame audio.</summary>
public sealed partial class YapCallGateway : IBoltCallAuthorizer, IBoltGroupCallAuthorizer, IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, ActiveInvite> invites = [];
    private readonly Dictionary<string, Ticket> tickets = new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid Tenant, Guid User), List<Action<YapCallEvent>>> listeners = [];
    private readonly IServiceScopeFactory scopes;
    private readonly ILogger pushLogger;
    private readonly Timer cleanup;
    private readonly Timer holds;
    private readonly int relaySocketUnsentBytes;
    /// <summary>SO_SNDBUF cap on call sockets (see <see cref="BoltSocketTuning.TryLimitSendBuffer"/>); 0 keeps kernel autotuning.</summary>
    internal int RelaySocketSendBufferBytes { get; }

    /// <summary>How long a participant whose connection dropped keeps their seat while they resume.</summary>
    internal TimeSpan ReconnectGrace { get; }
    /// <summary>Extra time a resumed connection gets to finish rejoining (and rekey, if the roster changed meanwhile).</summary>
    internal static readonly TimeSpan ResumeWindow = TimeSpan.FromSeconds(30);
    /// <summary>Longest call. A backstop against abandoned rooms, not an authorization bound: that is the 5 s re-check.</summary>
    internal TimeSpan MaxCallDuration { get; }
    /// <summary>Server-side dead-peer detection on call sockets (WebSocket ping/pong); zero disables it.</summary>
    private readonly TimeSpan keepAliveTimeout;

    /// <summary>How long a ringing invite stays valid; push TTLs are matched to it.</summary>
    internal static readonly TimeSpan InviteLifetime = TimeSpan.FromSeconds(60);
    public bool Enabled { get; }
    public bool EncryptedGroupsEnabled => Enabled && groupLifecycleEnabled;
    /// <summary>Encrypted camera streams ride the same epoch key as the audio, so they follow the same gate.</summary>
    public bool VideoEnabled => EncryptedGroupsEnabled && videoEnabled;
    public BoltServer Server { get; }

    public YapCallGateway(IConfiguration configuration, IServiceScopeFactory scopes, ILogger<BoltServer> logger, YapCallTransport? transport = null)
        : this(configuration, scopes, logger, configuration.GetValue<bool>("Yap:Calls:EncryptedGroups"), transport?.Options) { }

    // Kept explicit for disposable fixtures; production uses the default-false configuration gate.
    internal YapCallGateway(IConfiguration configuration, IServiceScopeFactory scopes, ILogger<BoltServer> logger, bool enableGroupLifecycle,
        BoltMediaTransportOptions? mediaTransport = null)
    {
        this.scopes = scopes;
        pushLogger = logger;
        groupLifecycleEnabled = enableGroupLifecycle;
        // Video is on wherever encrypted groups are, and can still be switched off per environment.
        videoEnabled = enableGroupLifecycle && configuration.GetValue("Yap:Calls:Video", true);
        Enabled = configuration.GetValue<bool>("Yap:Calls:Enabled");
        relaySocketUnsentBytes = Math.Clamp(configuration.GetValue("Yap:Calls:RelaySocketUnsentBytes", 32 * 1024), 0, 4 * 1024 * 1024);
        // Off by default: behind an ingress proxy (Funnel) the relay's socket is not the phone's bottleneck leg, and
        // a fixed cap is a throughput ceiling on long paths. Set it where the relay faces phones directly.
        RelaySocketSendBufferBytes = Math.Clamp(configuration.GetValue("Yap:Calls:RelaySocketSendBufferBytes", 0), 0, 16 * 1024 * 1024);
        ReconnectGrace = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Yap:Calls:ReconnectGraceSeconds", 45), 10, 300));
        MaxCallDuration = TimeSpan.FromHours(Math.Clamp(configuration.GetValue("Yap:Calls:MaxCallHours", 12.0), 1, 48));
        keepAliveTimeout = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Yap:Calls:KeepAliveTimeoutSeconds", 20), 0, 120));
        var requiredMode = enableGroupLifecycle ? "EndToEndEncrypted" : "TrustedServerTls";
        if (Enabled && configuration["Yap:Calls:SecurityMode"] != requiredMode)
            throw new InvalidOperationException($"Yap calls require the explicit {requiredMode} security mode.");
        Server = new BoltServer(logger, new BoltServerOptions
        {
            MediaEnabled = Enabled, RequireSecureTransport = true, AuthenticatedMediaOnly = true,
            RequireEncryptedMedia = enableGroupLifecycle,
            CallAuthorizer = this, MaxActiveCalls = 64, MaxActiveCallsPerPrincipal = 1,
            GroupCallAuthorizer = enableGroupLifecycle ? this : null,
            MaxCallParticipants = enableGroupLifecycle ? 8 : 2, MaxMediaStreamsPerPrincipal = 2,
            MaxFrameBytes = 64 * 1024, SendQueueCapacity = 64, SendQueueByteCapacity = 1024 * 1024,
            // Control frames still may not wait long for a queue slot; media never waits at all
            // (per-receiver lanes drop video first). A receiver is retired only when its socket makes
            // no progress for the whole stall window, so a slow or briefly dead mobile link survives.
            SendEnqueueTimeoutMs = enableGroupLifecycle ? 250 : 0,
            TransportSendStallTimeoutMs = Math.Clamp(configuration.GetValue("Yap:Calls:RelayStallTimeoutSeconds", 15), 1, 120) * 1000,
            // How long a seat survives while its periodic re-check cannot be answered (backend outage).
            GroupAuthorizationGraceSeconds = Math.Clamp(configuration.GetValue("Yap:Calls:AuthorizationGraceSeconds", 120), 0, 600),
            // A connection lives as long as the call may; the relay re-authorizes every participant every 5 s.
            MaxConnectionsPerPrincipal = 2, MaxConnectionLifetimeSeconds = (int)MaxCallDuration.TotalSeconds,
            // UDP media (a WebRTC data channel through TURN) for encrypted group calls, when TURN is configured.
            // Signalling rides the participant's authenticated socket; the socket stays the fallback.
            MediaTransport = enableGroupLifecycle ? mediaTransport : null,
        });
        Server.GroupParticipantDeparted += GroupParticipantDeparted;
        cleanup = new Timer(_ => Prune(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        // Seat holds expire on the second, not on the 5 s cleanup tick.
        holds = new Timer(_ => ExpireHolds(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public static string ClientId(Guid call, Guid user) => $"yap-media-{call:N}-{user:N}";
    private static (Guid Tenant, Guid User) Identity(ClaimsPrincipal user) => (
        Guid.Parse(user.FindFirstValue(YapAuth.TenantClaim)!), Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!));

    public async Task<YapCallInvite> StartAsync(ClaimsPrincipal user, StartYapCall request, CancellationToken ct)
    {
        RequireEnabled();
        var (tenant, caller) = Identity(user);
        if (request.ThreadId == Guid.Empty || request.RecipientId == Guid.Empty || caller == request.RecipientId)
            throw new YapApiException(400, "Choose someone in this conversation to call.");
        await VerifyMembershipAsync(user, request.ThreadId, request.RecipientId, ct);
        var invite = new YapCallInvite(Guid.NewGuid(), request.ThreadId, caller,
            user.Identity?.Name ?? "Someone", request.RecipientId, DateTimeOffset.UtcNow.Add(InviteLifetime));
        lock (gate)
        {
            if (invites.Count + groups.Count >= 64 || GroupMemberBusy(tenant, caller) || GroupMemberBusy(tenant, request.RecipientId) || invites.Values.Any(x => x.Tenant == tenant &&
                (x.Invite.CallerId == caller || x.Invite.RecipientId == caller ||
                 x.Invite.CallerId == request.RecipientId || x.Invite.RecipientId == request.RecipientId)))
                throw new YapApiException(409, "One of you is already in a call.");
            invites.Add(invite.Id, new ActiveInvite(tenant, invite));
        }
        Publish(tenant, invite.RecipientId, new("incoming", invite));
        // A closed or backgrounded device has no live subscriber; push is the only way it rings.
        NotifyIncomingCall(tenant, invite.ThreadId, invite.Id, invite.ExpiresAt, [invite.RecipientId]);
        return invite;
    }

    public async Task<YapCallConnection> ConnectAsync(ClaimsPrincipal user, Guid callId, CancellationToken ct)
    {
        RequireEnabled();
        var (tenant, credential) = Identity(user);
        ActiveInvite active;
        lock (gate) active = GetInvite(tenant, credential, callId);
        var recipient = active.Invite.CallerId == credential ? active.Invite.RecipientId : active.Invite.CallerId;
        await VerifyMembershipAsync(user, active.Invite.ThreadId, recipient, ct);
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        lock (gate)
        {
            active = GetInvite(tenant, credential, callId);
            if (active.Connected.Contains(credential)) throw new YapApiException(409, "This call is already connected on this account.");
            foreach (var old in tickets.Where(x => x.Value.CallId == callId && x.Value.User == credential).Select(x => x.Key).ToArray()) tickets.Remove(old);
            tickets[TicketKey(ticket)] = new Ticket(callId, tenant, credential, user.FindFirstValue(YapAuth.SessionClaim)!, DateTimeOffset.UtcNow.AddSeconds(30));
        }
        return new(callId, $"/api/chat/calls/socket?ticket={ticket}", ClientId(callId, credential), ClientId(callId, recipient));
    }

    public void End(ClaimsPrincipal user, Guid callId)
    {
        var (tenant, credential) = Identity(user);
        ActiveInvite active;
        lock (gate) { active = GetInvite(tenant, credential, callId); RemoveLocked(callId); }
        PublishBoth(active, "ended");
        active.Lifetime.Cancel();
    }

    public void Ready(ClaimsPrincipal user, Guid callId)
    {
        var (tenant, credential) = Identity(user);
        ActiveInvite active;
        lock (gate)
        {
            active = GetInvite(tenant, credential, callId);
            if (!active.Registered.Contains(credential)) throw new YapApiException(409, "Connect to this call first.");
            if (!active.Ready.Add(credential)) return;
        }
        PublishBoth(active, "ready", credential);
    }

    public IDisposable Subscribe(ClaimsPrincipal user, Action<YapCallEvent> handler)
    {
        var key = Identity(user);
        YapCallEvent[] pending;
        lock (gate)
        {
            if (!listeners.TryGetValue(key, out var handlers)) listeners[key] = handlers = [];
            if (handlers.Count >= 4) throw new YapApiException(429, "Too many active app connections.");
            handlers.Add(handler);
            pending = invites.Values.Where(x => x.Tenant == key.Tenant &&
                    (x.Invite.CallerId == key.User || x.Invite.RecipientId == key.User) &&
                    (x.Answered || x.Invite.ExpiresAt > DateTimeOffset.UtcNow))
                .SelectMany(x =>
                {
                    var events = new List<YapCallEvent>();
                    if (!x.Answered && x.Invite.RecipientId == key.User)
                        events.Add(new("incoming", x.Invite));
                    events.AddRange(x.Ready.Where(x.Connected.Contains).Select(credential => new YapCallEvent("ready", x.Invite, credential)));
                    return events;
                }).ToArray();
            // Snapshot precedes live events: an End racing subscription must not be followed
            // by a stale incoming snapshot that reopens a finished call in the client.
            foreach (var value in pending) handler(value);
            ReplayGroupsLocked(key.Tenant, key.User, handler);
        }
        return new Subscription(() => { lock (gate) { if (!listeners.TryGetValue(key, out var handlers)) return; handlers.Remove(handler); if (handlers.Count == 0) listeners.Remove(key); } });
    }

    public async Task AcceptSocketAsync(HttpContext context)
    {
        RequireEnabled();
        if (!context.Request.IsHttps) throw new YapApiException(426, "A secure connection is required for calls.");
        if (!HasSameOrigin(context.Request)) throw new YapApiException(403, "Open this call from Yap.");
        if (!context.WebSockets.IsWebSocketRequest) throw new YapApiException(400, "A call connection is required.");
        var (tenant, credential) = Identity(context.User);
        var token = TicketKey(context.Request.Query["ticket"].ToString());
        bool groupTicket;
        lock (gate) groupTicket = tickets.TryGetValue(token, out var candidate) && candidate.Group;
        if (groupTicket) { await AcceptGroupSocketAsync(context, token); return; }
        Ticket ticket;
        ActiveInvite active;
        lock (gate)
        {
            if (!tickets.TryGetValue(token, out ticket!) || ticket.ExpiresAt <= DateTimeOffset.UtcNow ||
                ticket.Tenant != tenant || ticket.User != credential || ticket.Session != context.User.FindFirstValue(YapAuth.SessionClaim))
                throw new YapApiException(403, "This call connection has expired.");
            active = GetInvite(tenant, credential, ticket.CallId);
            tickets.Remove(token);
            if (!active.Connected.Add(credential)) throw new YapApiException(409, "This call is already connected.");
        }
        try
        {
            var other = active.Invite.CallerId == credential ? active.Invite.RecipientId : active.Invite.CallerId;
            await VerifyMembershipAsync(context.User, active.Invite.ThreadId, other, context.RequestAborted);
            var identity = new ClaimsIdentity(context.User.Identity as ClaimsIdentity);
            identity.AddClaim(new("bolt_media_client_id", ClientId(ticket.CallId, credential)));
            identity.AddClaim(new("yap_call_id", ticket.CallId.ToString()));
            var principal = new ClaimsPrincipal(identity);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, active.Lifetime.Token);
            lifetime.CancelAfter(MaxCallDuration);
            LimitUnsentBytes(context);
            using var socket = await context.WebSockets.AcceptWebSocketAsync(SocketOptions());
            await using var transport = new ReadyTransport(new WebSocketBoltConnection(socket), () =>
            { lock (gate) active.Registered.Add(credential); });
            await Server.HandleConnectionAsync(transport, principal, lifetime.Token, isSecureTransport: context.Request.IsHttps);
        }
        finally
        {
            lock (gate) { active.Connected.Remove(credential); RemoveLocked(ticket.CallId); }
            PublishBoth(active, "ended");
            active.Lifetime.Cancel();
        }
    }

    public async ValueTask<bool> AuthorizeAsync(BoltCallAuthorizationContext context, CancellationToken ct = default)
    {
        if (context.Operation is not (SignalType.Initiate or SignalType.Answer)) return false;
        var caller = Identity(context.Caller);
        var recipient = Identity(context.Recipient);
        ActiveInvite active;
        lock (gate)
        {
            if (!invites.TryGetValue(context.CallId, out active!) || caller.Tenant != active.Tenant || recipient.Tenant != active.Tenant ||
                (!active.Answered && active.Invite.ExpiresAt <= DateTimeOffset.UtcNow) ||
                caller.User != active.Invite.CallerId || recipient.User != active.Invite.RecipientId ||
                context.CallerClientId != ClientId(context.CallId, caller.User) || context.RecipientClientId != ClientId(context.CallId, recipient.User) ||
                context.Caller.FindFirstValue("yap_call_id") != context.CallId.ToString() || context.Recipient.FindFirstValue("yap_call_id") != context.CallId.ToString()) return false;
        }
        await VerifyMembershipAsync(context.Caller, active.Invite.ThreadId, recipient.User, ct);
        await VerifyMembershipAsync(context.Recipient, active.Invite.ThreadId, caller.User, ct);
        lock (gate)
        {
            if (!invites.TryGetValue(context.CallId, out var current) || !ReferenceEquals(current, active) ||
                (!active.Answered && active.Invite.ExpiresAt <= DateTimeOffset.UtcNow)) return false;
            if (context.Operation == SignalType.Answer) { active.Answered = true; active.ConnectedAt ??= DateTimeOffset.UtcNow; }
        }
        return true;
    }

    private async Task VerifyMembershipAsync(ClaimsPrincipal user, Guid thread, Guid other, CancellationToken ct)
    {
        if (!(await CurrentMembersAsync(user, thread, ct)).Contains(other))
            throw new YapApiException(403, "Calls are available only to current conversation members.");
    }

    private async Task<HashSet<Guid>> CurrentMembersAsync(ClaimsPrincipal user, Guid thread, CancellationToken ct)
    {
        var (_, members) = await ReadMembersAsync(user, thread, ct);
        return members ?? throw new YapApiException(403, "Calls are available only to current conversation members.");
    }

    /// <summary>
    /// The thread's current members as seen by <paramref name="user"/>, or null when the service did
    /// not return them; the status then says whether that was a refusal or an unavailable service.
    /// </summary>
    private async Task<(HttpStatusCode Status, HashSet<Guid>? Members)> ReadMembersAsync(ClaimsPrincipal user, Guid thread, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var client = new CommunicationsChatClient(services.GetRequiredService<ICommunicationsServiceWrapper>(),
            services.GetRequiredService<IConfiguration>(), new FixedActor(services.GetRequiredService<YapSessions>(), user),
            services.GetRequiredService<IActorAccessTokenScope>());
        var session = await client.ForCurrentActorAsync(ct: ct);
        var response = await session.GetThreadAsync(thread, ct);
        if (!response.IsSuccess || response.Response is null) return (response.HttpStatusCode, null);
        // A thread returned to someone who is not among its members is a refusal, whatever the status says.
        if (!response.Response.Members.Any(x => x.CredentialId == session.CredentialId)) return (HttpStatusCode.Forbidden, null);
        return (response.HttpStatusCode, response.Response.Members.Select(x => x.CredentialId).ToHashSet());
    }

    private async Task<BoltGroupAuthorizationDecision> CheckMembershipAsync(ClaimsPrincipal user, Guid thread, Guid member, CancellationToken ct)
    {
        var (status, members) = await ReadMembersAsync(user, thread, ct);
        if (members is null)
            return IsDefinitiveRefusal(status) ? BoltGroupAuthorizationDecision.Denied : BoltGroupAuthorizationDecision.Unavailable;
        return members.Contains(member) ? BoltGroupAuthorizationDecision.Allowed : BoltGroupAuthorizationDecision.Denied;
    }

    /// <summary>
    /// Keeps the kernel from hiding seconds of media behind a slow phone: the backlog stays in the
    /// relay's per-receiver queues, where audio is served first and stale video is dropped.
    /// </summary>
    private void LimitUnsentBytes(HttpContext context)
    {
        var socket = context.Features.Get<IConnectionSocketFeature>()?.Socket;
        if (relaySocketUnsentBytes > 0) BoltSocketTuning.TryLimitUnsentBytes(socket, relaySocketUnsentBytes);
        if (RelaySocketSendBufferBytes > 0) BoltSocketTuning.TryLimitSendBuffer(socket, RelaySocketSendBufferBytes);
    }

    /// <summary>
    /// The server pings every call socket and aborts one whose pong does not come back in time. A
    /// phone that changed networks leaves a TCP connection that would otherwise look alive for
    /// minutes; this is what lets the other participants see "Reconnecting" promptly.
    /// </summary>
    private WebSocketAcceptContext SocketOptions() => keepAliveTimeout > TimeSpan.Zero
        ? new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(5), KeepAliveTimeout = keepAliveTimeout }
        : new WebSocketAcceptContext();

    /// <summary>Tickets are kept only as a hash: the server can check one, never hand one back out.</summary>
    private static string TicketKey(string ticket) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ticket)));

    public static bool HasSameOrigin(HttpRequest request) => Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) &&
        origin.Scheme == Uri.UriSchemeHttps && string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
        origin.AbsolutePath == "/" && string.IsNullOrEmpty(origin.Query) && string.IsNullOrEmpty(origin.Fragment) && string.IsNullOrEmpty(origin.UserInfo);

    private void RequireEnabled() { if (!Enabled) throw new YapApiException(503, "Voice calls are not available yet."); }
    private ActiveInvite GetInvite(Guid tenant, Guid user, Guid id) => invites.TryGetValue(id, out var value) && value.Tenant == tenant &&
        (value.Invite.CallerId == user || value.Invite.RecipientId == user) && (value.Answered || value.Invite.ExpiresAt > DateTimeOffset.UtcNow)
        ? value : throw new YapApiException(404, "This call has ended.");
    private void RemoveLocked(Guid id)
    {
        if (invites.Remove(id, out var ended))
            QueueCallHistory(ended.Tenant, ended.Invite.ThreadId, id, ended.Invite.CallerId, ended.ConnectedAt);
        foreach (var token in tickets.Where(x => x.Value.CallId == id).Select(x => x.Key).ToArray()) tickets.Remove(token);
    }
    private void PublishBoth(ActiveInvite invite, string type, Guid? credential = null)
    {
        var value = new YapCallEvent(type, invite.Invite, credential);
        Publish(invite.Tenant, invite.Invite.CallerId, value);
        Publish(invite.Tenant, invite.Invite.RecipientId, value);
    }
    private void Publish(Guid tenant, Guid user, YapCallEvent value)
    {
        Action<YapCallEvent>[] handlers;
        lock (gate) handlers = listeners.TryGetValue((tenant, user), out var list) ? list.ToArray() : [];
        foreach (var handler in handlers) { try { handler(value); } catch { /* A disconnected SSE subscriber cannot interrupt a call. */ } }
    }
    private void Prune()
    {
        _ = FlushCallHistoryAsync();
        PruneGroups();
        ActiveInvite[] expired;
        lock (gate)
        {
            expired = invites.Values.Where(x => !x.Answered && x.Invite.ExpiresAt <= DateTimeOffset.UtcNow).ToArray();
            foreach (var item in expired) RemoveLocked(item.Invite.Id);
            foreach (var key in tickets.Where(x => x.Value.ExpiresAt <= DateTimeOffset.UtcNow).Select(x => x.Key).ToArray()) tickets.Remove(key);
        }
        foreach (var item in expired) { PublishBoth(item, "ended"); item.Lifetime.Cancel(); }
    }
    public void Dispose()
    {
        cleanup.Dispose();
        holds.Dispose();
        Server.GroupParticipantDeparted -= GroupParticipantDeparted;
        lock (gate)
        {
            foreach (var item in invites.Values) item.Lifetime.Cancel();
            foreach (var room in groups.Values) foreach (var member in room.Members.Values) member.Lifetime.Cancel();
        }
        Server.Dispose();
    }
    /// <summary>
    /// A single-use socket admission. A join ticket admits the first connection; a resume ticket admits
    /// the connection that replaces generation <c>Generation</c> of the same participant's seat on the
    /// same device, and nothing else.
    /// </summary>
    private sealed record Ticket(Guid CallId, Guid Tenant, Guid User, string Session, DateTimeOffset ExpiresAt, bool Group = false,
        bool Resume = false, Guid DeviceId = default, int Generation = 0, bool FreshEpoch = false);
    private sealed class ActiveInvite(Guid tenant, YapCallInvite invite)
    {
        public Guid Tenant { get; } = tenant;
        public YapCallInvite Invite { get; } = invite;
        public HashSet<Guid> Connected { get; } = [];
        public HashSet<Guid> Registered { get; } = [];
        public HashSet<Guid> Ready { get; } = [];
        public CancellationTokenSource Lifetime { get; } = new();
        public bool Answered { get; set; }
        public DateTimeOffset? ConnectedAt { get; set; }
    }
    private sealed class FixedActor(YapSessions sessions, ClaimsPrincipal user) : ICommunicationsChatActorProvider
    { public async ValueTask<CommunicationsChatActor?> GetCurrentActorAsync(CancellationToken ct = default) => await sessions.GetActorAsync(user, ct); }
    private sealed class Subscription(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    private sealed class ReadyTransport(IBoltConnection inner, Action ready) : IBoltConnection
    {
        private bool notified;
        public bool SupportsDatagrams => false;
        public bool IsConnected => inner.IsConnected;
        public BoltTransport TransportType => inner.TransportType;
        public async ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            if (!notified && data.Length >= 2 && data.Span[0] == (byte)FrameType.RegisterAck && data.Span[1] == 1) { notified = true; ready(); }
            await inner.SendAsync(data, ct);
        }
        public ValueTask<(int BytesRead, bool EndOfMessage)> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReceiveAsync(buffer, ct);
        public ValueTask SendDatagramAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask CloseAsync(CancellationToken ct = default) => inner.CloseAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}

public static class YapCallEndpoints
{
    public static IServiceCollection AddYapCalls(this IServiceCollection services)
    {
        // Cloudflare's TURN API: one short request per participant session; never retried on the media path.
        services.AddHttpClient(YapTurnCredentials.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(8));
        services.AddSingleton<YapCallTransport>();
        // UDP status at startup, not on the first call.
        services.AddHostedService<YapCallTransportStartup>();
        return services.AddSingleton<YapCallGateway>();
    }
    public static void MapYapCalls(this WebApplication app)
    {
        var api = app.MapGroup("/api/chat/calls").RequireAuthorization().AddEndpointFilter<YapApiFilter>();
        api.MapGet("/config", (YapCallGateway gateway) => new { enabled = gateway.Enabled,
            securityMode = gateway.EncryptedGroupsEnabled ? "EndToEndEncrypted" : "TrustedServerTls", groupCalls = gateway.EncryptedGroupsEnabled,
            video = gateway.VideoEnabled, maxVideoSenders = YapCallGateway.MaxVideoSenders,
            // Whether this relay offers UDP media paths; the client asks over its call socket either way.
            datagram = gateway.Server.DatagramTransportEnabled,
            reconnectGraceSeconds = (int)gateway.ReconnectGrace.TotalSeconds });
        api.MapPost("/", (StartYapCall request, HttpContext context, YapCallGateway gateway, CancellationToken ct) => gateway.StartAsync(context.User, request, ct));
        api.MapPost("/{id:guid}/connect", (Guid id, HttpContext context, YapCallGateway gateway, CancellationToken ct) => gateway.ConnectAsync(context.User, id, ct));
        api.MapPost("/{id:guid}/ready", (Guid id, HttpContext context, YapCallGateway gateway) => { gateway.Ready(context.User, id); return Results.NoContent(); });
        api.MapPost("/{id:guid}/end", (Guid id, HttpContext context, YapCallGateway gateway) => { gateway.End(context.User, id); return Results.NoContent(); });
        // Admission stays disabled in the production constructor until encrypted group audio is verified.
        api.MapPost("/groups", (StartYapGroupCall request, HttpContext context, YapCallGateway gateway, CancellationToken ct) =>
        {
            if (request.DeviceId == Guid.Empty || request.Recipients is null) throw new YapApiException(400, "An approved device is required.");
            return gateway.StartGroupAsync(context.User, request.ThreadId, request.Recipients, ct, request.DeviceId, request.VideoRequested);
        });
        api.MapGet("/groups/{id:guid}", (Guid id, HttpContext context, YapCallGateway gateway) => gateway.GroupRoster(context.User, id));
        api.MapPost("/groups/{id:guid}/accept", (Guid id, AcceptYapGroupCall request, HttpContext context, YapCallGateway gateway, CancellationToken ct) =>
        {
            if (request.DeviceId == Guid.Empty) throw new YapApiException(400, "An approved device is required.");
            return gateway.AcceptGroupAsync(context.User, id, ct, request.DeviceId);
        });
        api.MapPost("/groups/{id:guid}/connect", (Guid id, HttpContext context, YapCallGateway gateway, CancellationToken ct) => gateway.ConnectGroupAsync(context.User, id, ct));
        // A fresh single-use ticket for the seat this session and device already hold; see ResumeGroupAsync.
        api.MapPost("/groups/{id:guid}/resume", (Guid id, YapGroupResume request, HttpContext context, YapCallGateway gateway, CancellationToken ct) =>
        {
            if (request.DeviceId == Guid.Empty) throw new YapApiException(400, "An approved device is required.");
            return gateway.ResumeGroupAsync(context.User, id, request.DeviceId, ct, request.FreshEpoch);
        });
        api.MapPost("/groups/{id:guid}/ready", async (Guid id, YapGroupReady request, HttpContext context, YapCallGateway gateway, CancellationToken ct) => { await gateway.ReadyGroupAsync(context.User, id, ct, request.Revision); return Results.NoContent(); });
        api.MapPost("/groups/{id:guid}/leave", async (Guid id, HttpContext context, YapCallGateway gateway, CancellationToken ct) => { await gateway.LeaveGroupAsync(context.User, id, ct); return Results.NoContent(); });
        api.MapPost("/groups/{id:guid}/control", async (Guid id, YapGroupControl request, HttpContext context, YapCallGateway gateway, CancellationToken ct) => { await gateway.RelayGroupControlAsync(context.User, id, request, ct); return Results.NoContent(); });
        api.MapPost("/groups/{id:guid}/mute", (Guid id, YapGroupMute request, HttpContext context, YapCallGateway gateway) => { gateway.MuteGroup(context.User, id, request.Muted); return Results.NoContent(); });
        api.MapPost("/groups/{id:guid}/video", (Guid id, YapGroupVideo request, HttpContext context, YapCallGateway gateway) => { gateway.VideoGroup(context.User, id, request.Video); return Results.NoContent(); });
        // The one-use ticket and exact Origin check protect the upgrade; the cookie is still required.
        // HTTP/2 WebSockets use extended CONNECT; HTTP/1.1 upgrades use GET.
        app.MapMethods("/api/chat/calls/socket", [HttpMethods.Get, HttpMethods.Connect], async (HttpContext context, YapCallGateway gateway, ILogger<YapCallGateway> logger) =>
        {
            try { await gateway.AcceptSocketAsync(context); }
            catch (YapApiException error) when (!context.Response.HasStarted)
            {
                // No URL/query, ticket, cookie, identity or audio is recorded.
                logger.LogWarning("Voice connection rejected. Status={Status} Reason={Reason}", error.Status, error.Message);
                context.Response.StatusCode = error.Status;
            }
        }).RequireAuthorization();
    }
}
