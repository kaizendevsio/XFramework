using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Bolt.Client;
using Bolt.Client.Transport;
using Bolt.Protocol;
using Bolt.Protocol.Transport;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Bolt.Tests;

[TestFixture]
public sealed class BoltClientTransportReliabilityTests
{
    [Test]
    public async Task PushAsync_TransportWriteBlocked_DoesNotCompleteAtQueueAdmission()
    {
        var transport = new BlockingBoltConnection();
        var connection = new BoltConnection(transport, sendQueueCapacity: 4, sendEnqueueTimeoutMs: 1000);
        using var sendCts = new CancellationTokenSource();
        connection.StartSendLoop(sendCts.Token);
        await using var client = CreateAttachedClient(connection);

        var push = client.PushAsync("receiver", "update", new byte[] { 1, 2, 3 }).AsTask();

        await transport.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        push.IsCompleted.Should().BeFalse();

        transport.Release();
        await push.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task InvokeAsync_TransportWriteFails_FailsPromptlyAndRetiresConnection()
    {
        var transport = new ThrowingBoltConnection();
        var connection = new BoltConnection(transport, sendQueueCapacity: 4, sendEnqueueTimeoutMs: 1000);
        using var sendCts = new CancellationTokenSource();
        connection.StartSendLoop(sendCts.Token);
        var client = CreateAttachedClient(connection);
        SetField(client, "_disposed", true); // Suppress reconnect for this isolated transport test.

        Func<Task> invoke = async () =>
            await client.InvokeAsync("receiver", "update", new byte[] { 1, 2, 3 });

        await invoke.Should().ThrowAsync<IOException>()
            .WithMessage("transport send failed");
        await WaitUntilAsync(() => client.GetHealthSnapshot().ConnectionCount == 0);

        var snapshot = client.GetHealthSnapshot();
        snapshot.TotalSendFailures.Should().Be(1);
        snapshot.IsHealthy.Should().BeFalse();

        connection.CompleteSendChannel();
        await connection.SendLoop!.WaitAsync(TimeSpan.FromSeconds(2));
        await transport.DisposeAsync();
    }

    [Test]
    public async Task InvokeAsync_CanceledDuringTransportWrite_KeepsConnectionAndQueuesRequestCancel()
    {
        var transport = new BlockingBoltConnection();
        var connection = new BoltConnection(transport, sendQueueCapacity: 4, sendEnqueueTimeoutMs: 5000);
        using var sendLoopCts = new CancellationTokenSource();
        connection.StartSendLoop(sendLoopCts.Token);
        var client = CreateAttachedClient(connection);
        SetField(client, "_disposed", true); // Suppress reconnect for this isolated transport test.
        using var callerCts = new CancellationTokenSource();

        var invocation = client.InvokeAsync(
            "receiver",
            "update",
            new byte[] { 1, 2, 3 },
            callerCts.Token);
        await transport.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        callerCts.Cancel();

        await FluentActions.Awaiting(async () => await invocation)
            .Should().ThrowAsync<OperationCanceledException>();
        client.GetHealthSnapshot().ConnectionCount.Should().Be(1);

        transport.Release();
        await WaitUntilAsync(() => connection.PendingSends == 0);
        transport.SentFrameTypes.Should().ContainInOrder(FrameType.Request, FrameType.RequestCancel);
        transport.IsConnected.Should().BeTrue();
        connection.SendLoop!.IsCompleted.Should().BeFalse();

        connection.CompleteSendChannel();
        await connection.SendLoop!.WaitAsync(TimeSpan.FromSeconds(2));
        await transport.DisposeAsync();
    }

    // ── Typed connect failures (upgrade + registration acknowledgement) ──

    private const byte Ack = (byte)FrameType.RegisterAck;

    private static IEnumerable<TestCaseData> AcceptedAckSplits()
    {
        yield return new TestCaseData((object)new[] { new byte[] { Ack, 1, 2, 0 } }).SetName("Ack_Whole");
        yield return new TestCaseData((object)new[] { new byte[] { Ack }, new byte[] { 1, 2, 0 } }).SetName("Ack_Split_1_3");
        yield return new TestCaseData((object)new[] { new byte[] { Ack, 1 }, new byte[] { 2, 0 } }).SetName("Ack_Split_2_2");
        yield return new TestCaseData((object)new[] { new byte[] { Ack }, Array.Empty<byte>(), new byte[] { 1, 2, 0 } }).SetName("Ack_Split_EmptyFragment");
    }

    [TestCaseSource(nameof(AcceptedAckSplits))]
    public async Task ConnectAsync_ExactAckAcrossFragments_Registers(byte[][] fragments)
    {
        await using var server = ScriptedBoltServer.Start(ServerScript.SendFragments(fragments));
        await using var client = CreateNetworkClient(server.Uri);

        await client.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10));

        client.IsConnected.Should().BeTrue();
        server.Accepted.Should().Be(1);
    }

    private static IEnumerable<TestCaseData> RejectedAcks()
    {
        yield return Case("Ack_Truncated", BoltConnectFailure.AckInvalid, ServerScript.SendFragments([[Ack, 1, 2]]));
        yield return Case("Ack_TruncatedSplit", BoltConnectFailure.AckInvalid, ServerScript.SendFragments([[Ack], [1, 2]]));
        yield return Case("Ack_Surplus", BoltConnectFailure.AckInvalid, ServerScript.SendFragments([[Ack, 1, 2, 0, 9]]));
        yield return Case("Ack_SurplusAfterExactFragment", BoltConnectFailure.AckInvalid, ServerScript.SendFragments([[Ack, 1, 2, 0], [9]]));
        yield return Case("Ack_InvalidFlag", BoltConnectFailure.AckInvalid, ServerScript.SendFragments([[Ack, 2, 2, 0]]));
        yield return Case("Ack_WrongFrameType", BoltConnectFailure.AckInvalid, ServerScript.SendFragments([[(byte)FrameType.Request, 1, 2, 0]]));
        yield return Case("Ack_ClosedBeforeAck", BoltConnectFailure.AckInvalid, ServerScript.CloseGracefully());
        yield return Case("Ack_ClosedMidAck", BoltConnectFailure.AckInvalid, ServerScript.SendThenClose([Ack, 1]));
        yield return Case("Ack_AbortedBeforeAck", BoltConnectFailure.AckInvalid, ServerScript.Abort());
        yield return Case("Ack_VersionMismatch", BoltConnectFailure.AckVersion, ServerScript.SendFragments([[Ack, 1, 3, 0]]));
        yield return Case("Ack_VersionMismatchSplit", BoltConnectFailure.AckVersion, ServerScript.SendFragments([[Ack], [1, 1, 0]]));
        yield return Case("Ack_Negative", BoltConnectFailure.AckRejected, ServerScript.SendFragments([[Ack, 0, 2, 0]]));
        yield return Case("Ack_NegativeSplit", BoltConnectFailure.AckRejected, ServerScript.SendFragments([[Ack, 0], [2, 0]]));
        yield return Case("Ack_Stalled", BoltConnectFailure.AckTimeout, ServerScript.Stall());
        yield return Case("Ack_StalledAfterPartial", BoltConnectFailure.AckTimeout, ServerScript.SendPartialThenStall([Ack, 1]));

        static TestCaseData Case(string name, BoltConnectFailure expected, ServerScript script) =>
            new TestCaseData(expected, script).SetName(name);
    }

    [TestCaseSource(nameof(RejectedAcks))]
    public async Task ConnectAsync_RegistrationFailure_ThrowsItsTypedCodeAndDisposesTheSocket(
        BoltConnectFailure expected,
        ServerScript script)
    {
        await using var server = ScriptedBoltServer.Start(script);
        await using var client = CreateNetworkClient(server.Uri, attemptTimeoutMs: 400);

        var error = await CaptureAsync(() => client.ConnectAsync());

        error.Should().BeAssignableTo<IBoltConnectFailure>();
        error.GetBoltConnectFailure().Should().Be(expected);
        if (expected == BoltConnectFailure.AckTimeout)
            error.Should().BeOfType<BoltConnectTimeoutException>().And.BeAssignableTo<TimeoutException>();
        else
            error.Should().BeOfType<BoltConnectException>().And.BeAssignableTo<InvalidOperationException>();
        error.InnerException.Should().Match<Exception?>(inner => inner == null || inner is OperationCanceledException);
        client.IsConnected.Should().BeFalse();
        server.Accepted.Should().Be(1, "one attempt, no internal retry or ticket replay");
        await server.ClientGone.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task ConnectAsync_UpgradeRefused_IsUpgradeSocket()
    {
        await using var server = ScriptedBoltServer.Start(ServerScript.RefuseUpgrade());
        await using var client = CreateNetworkClient(server.Uri);

        var error = await CaptureAsync(() => client.ConnectAsync());

        error.Should().BeOfType<BoltConnectException>();
        error.GetBoltConnectFailure().Should().Be(BoltConnectFailure.UpgradeSocket);
        server.Accepted.Should().Be(1);
    }

    [Test]
    public async Task ConnectAsync_UpgradeNeverAnswered_IsUpgradeTimeoutWithinTheAttemptDeadline()
    {
        await using var server = ScriptedBoltServer.Start(ServerScript.StallUpgrade());
        await using var client = CreateNetworkClient(server.Uri, attemptTimeoutMs: 300);
        var started = Stopwatch.StartNew();

        var error = await CaptureAsync(() => client.ConnectAsync());

        error.GetBoltConnectFailure().Should().Be(BoltConnectFailure.UpgradeTimeout);
        error.Should().BeOfType<BoltConnectException>();
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        server.Accepted.Should().Be(1);
    }

    [Test]
    public async Task ConnectAsync_NoAvailableTransport_IsUpgradeUnavailable()
    {
        await using var client = CreateNetworkClient(
            new Uri("ws://127.0.0.1:1/bolt/ws"),
            transports: [BoltTransport.WebTransport]);

        var error = await CaptureAsync(() => client.ConnectAsync());

        error.GetBoltConnectFailure().Should().Be(BoltConnectFailure.UpgradeUnavailable);
    }

    [Test]
    public async Task ConnectAsync_IdenticalErrorTextFromDifferentFailures_IsClassifiedByType()
    {
        const string sameText = "identical failure text ticket=sentinel-ticket-0001";
        var observed = new Dictionary<string, BoltConnectFailure?>();
        foreach (var (name, failure) in new (string, Exception)[]
                 {
                     ("socket", new WebSocketException(sameText)),
                     ("io", new IOException(sameText)),
                     ("invalid", new InvalidOperationException(sameText)),
                 })
        {
            await using var client = CreateNetworkClient(
                new Uri("ws://127.0.0.1:1/bolt/ws"),
                accessTokenProvider: _ => ValueTask.FromException<string?>(failure));
            var error = await CaptureAsync(() => client.ConnectAsync());
            error.Message.Should().NotContain("sentinel-ticket-0001");
            observed[name] = error.GetBoltConnectFailure();
        }

        observed["socket"].Should().Be(BoltConnectFailure.UpgradeSocket);
        observed["io"].Should().Be(BoltConnectFailure.UpgradeFailed);
        observed["invalid"].Should().Be(BoltConnectFailure.UpgradeFailed);
    }

    [Test]
    public async Task ConnectAsync_CallerCancelsDuringUpgrade_PropagatesCancellationNotAFailureCode()
    {
        await using var server = ScriptedBoltServer.Start(ServerScript.StallUpgrade());
        await using var client = CreateNetworkClient(server.Uri, attemptTimeoutMs: 10_000);
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var error = await CaptureAsync(() => client.ConnectAsync(caller.Token));

        error.Should().BeAssignableTo<OperationCanceledException>();
        error.Should().NotBeAssignableTo<IBoltConnectFailure>();
    }

    [Test]
    public async Task ConnectAsync_CallerCancelsDuringAck_PropagatesCancellationAndDisposesTheSocket()
    {
        await using var server = ScriptedBoltServer.Start(ServerScript.Stall());
        await using var client = CreateNetworkClient(server.Uri, attemptTimeoutMs: 10_000);
        using var caller = new CancellationTokenSource();
        var connecting = CaptureAsync(() => client.ConnectAsync(caller.Token));
        await server.RegisterReceived.WaitAsync(TimeSpan.FromSeconds(5));

        caller.Cancel();
        var error = await connecting;

        error.Should().BeAssignableTo<OperationCanceledException>();
        error.Should().NotBeAssignableTo<IBoltConnectFailure>();
        await server.ClientGone.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test]
    public void BoltConnectFailure_CodesAreFixedAndDistinct()
    {
        var codes = Enum.GetValues<BoltConnectFailure>().Select(failure => failure.ToCode()).ToArray();

        codes.Should().Equal(
            "upgrade_timeout", "upgrade_socket", "upgrade_unavailable", "upgrade_failed",
            "ack_invalid", "ack_version", "ack_rejected", "ack_timeout");
        codes.Should().OnlyHaveUniqueItems();
        ((BoltConnectFailure)0).ToCode().Should().Be("upgrade_failed");
        new InvalidOperationException("x").GetBoltConnectFailure().Should().BeNull();
    }

    private static BoltClient CreateNetworkClient(
        Uri uri,
        int attemptTimeoutMs = 2000,
        BoltTransport[]? transports = null,
        Func<CancellationToken, ValueTask<string?>>? accessTokenProvider = null) =>
        new(
            uri,
            "typed_failure_client",
            "TypedFailureClient",
            new BoltClientOptions
            {
                TransportAttemptTimeoutMs = attemptTimeoutMs,
                PreferredTransports = transports ?? [BoltTransport.WebSocket],
                AccessTokenProvider = accessTokenProvider,
                AutoReconnect = false,
                MinConnections = 1,
                RpcTimeoutSeconds = 5,
            },
            NullLogger<BoltClient>.Instance);

    private static async Task<Exception> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception error)
        {
            return error;
        }

        throw new AssertionException("Expected the connect attempt to fail.");
    }

    private static BoltClient CreateAttachedClient(BoltConnection connection)
    {
        var client = new BoltClient(
            new Uri("ws://localhost:1/bolt"),
            "reliable_sender",
            "ReliableSender",
            new BoltClientOptions { RpcTimeoutSeconds = 30 },
            NullLogger<BoltClient>.Instance);

        var connections = (List<BoltConnection>)GetField(client, "_connections");
        connections.Add(connection);
        SetField(client, "_isRegistered", true);
        typeof(BoltClient)
            .GetMethod("ObserveConnection", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(client, [connection]);
        return client;
    }

    private static object GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        condition().Should().BeTrue();
    }

    private class TestBoltConnection : IBoltConnection
    {
        public bool SupportsDatagrams => false;
        public bool IsConnected { get; protected set; } = true;
        public BoltTransport TransportType => BoltTransport.WebSocket;

        public virtual ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
            ValueTask.CompletedTask;

        public ValueTask<(int BytesRead, bool EndOfMessage)> ReceiveAsync(
            Memory<byte> buffer,
            CancellationToken ct = default) => ValueTask.FromResult((0, true));

        public ValueTask SendDatagramAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
            ValueTask.CompletedTask;

        public ValueTask CloseAsync(CancellationToken ct = default)
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BlockingBoltConnection : TestBoltConnection
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<FrameType> SentFrameTypes { get; } = new();

        public override ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            SentFrameTypes.Enqueue((FrameType)data.Span[0]);
            SendStarted.TrySetResult();
            return new ValueTask(_release.Task);
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class ThrowingBoltConnection : TestBoltConnection
    {
        public override ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
            ValueTask.FromException(new IOException("transport send failed"));
    }

    /// <summary>What a loopback test server does with one connection.</summary>
    public sealed class ServerScript
    {
        private ServerScript(string name, bool refuse = false, bool stallUpgrade = false,
            Func<WebSocket, Stream, Task>? afterRegister = null)
        {
            Name = name;
            Refuse = refuse;
            StallUpgradeRequest = stallUpgrade;
            AfterRegister = afterRegister ?? ((_, _) => Task.CompletedTask);
        }

        public string Name { get; }
        public bool Refuse { get; }
        public bool StallUpgradeRequest { get; }
        public Func<WebSocket, Stream, Task> AfterRegister { get; }

        public override string ToString() => Name;

        public static ServerScript SendFragments(byte[][] fragments) => new("fragments", afterRegister: async (ws, _) =>
        {
            for (var i = 0; i < fragments.Length; i++)
                await ws.SendAsync(new ArraySegment<byte>(fragments[i]), WebSocketMessageType.Binary, i == fragments.Length - 1, CancellationToken.None);
            await DrainUntilClosedAsync(ws);
        });

        public static ServerScript SendThenClose(byte[] partial) => new("send-then-close", afterRegister: async (ws, _) =>
        {
            await ws.SendAsync(new ArraySegment<byte>(partial), WebSocketMessageType.Binary, endOfMessage: false, CancellationToken.None);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            await DrainUntilClosedAsync(ws);
        });

        public static ServerScript SendPartialThenStall(byte[] partial) => new("partial-stall", afterRegister: async (ws, _) =>
        {
            await ws.SendAsync(new ArraySegment<byte>(partial), WebSocketMessageType.Binary, endOfMessage: false, CancellationToken.None);
            await DrainUntilClosedAsync(ws);
        });

        public static ServerScript CloseGracefully() => new("close", afterRegister: async (ws, _) =>
        {
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            await DrainUntilClosedAsync(ws);
        });

        public static ServerScript Abort() => new("abort", afterRegister: (ws, stream) =>
        {
            ws.Abort();
            stream.Dispose();
            return Task.CompletedTask;
        });

        public static ServerScript Stall() => new("stall", afterRegister: (ws, _) => DrainUntilClosedAsync(ws));

        public static ServerScript RefuseUpgrade() => new("refuse", refuse: true);

        public static ServerScript StallUpgrade() => new("stall-upgrade", stallUpgrade: true);

        private static async Task DrainUntilClosedAsync(WebSocket ws)
        {
            var buffer = new byte[1024];
            while (ws.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
            }
        }
    }

    /// <summary>
    /// Loopback-only scripted WebSocket server: completes the RFC 6455 upgrade itself so a test
    /// controls every acknowledgement fragment. Never leaves 127.0.0.1.
    /// </summary>
    private sealed class ScriptedBoltServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ServerScript _script;
        private readonly TaskCompletionSource _registerReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _clientGone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _acceptLoop = Task.CompletedTask;
        private int _accepted;

        private ScriptedBoltServer(ServerScript script) => _script = script;

        public Uri Uri => new($"ws://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/bolt/ws");
        public int Accepted => Volatile.Read(ref _accepted);
        public Task RegisterReceived => _registerReceived.Task;
        public Task ClientGone => _clientGone.Task;

        public static ScriptedBoltServer Start(ServerScript script)
        {
            var server = new ScriptedBoltServer(script);
            server._listener.Start();
            server._acceptLoop = server.AcceptLoopAsync();
            return server;
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch { return; }
                Interlocked.Increment(ref _accepted);
                _ = Task.Run(() => ServeAsync(tcp));
            }
        }

        private async Task ServeAsync(TcpClient tcp)
        {
            using var owned = tcp;
            var stream = tcp.GetStream();
            try
            {
                var key = await ReadUpgradeKeyAsync(stream);
                if (_script.StallUpgradeRequest)
                {
                    await WaitForPeerCloseAsync(stream);
                    return;
                }
                if (_script.Refuse || key is null)
                {
                    await WriteAsciiAsync(stream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    return;
                }

                var accept = Convert.ToBase64String(SHA1.HashData(
                    Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await WriteAsciiAsync(stream,
                    "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n");
                using var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });

                var buffer = new byte[4096];
                WebSocketReceiveResult frame;
                do { frame = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), _stop.Token); }
                while (!frame.EndOfMessage && frame.MessageType != WebSocketMessageType.Close);
                if (frame.MessageType == WebSocketMessageType.Close)
                    return;
                _registerReceived.TrySetResult();

                await _script.AfterRegister(ws, stream);
            }
            catch
            {
                // The client going away mid-script is an expected outcome.
            }
            finally
            {
                _clientGone.TrySetResult();
            }
        }

        private static async Task<string?> ReadUpgradeKeyAsync(Stream stream)
        {
            var bytes = new List<byte>();
            var one = new byte[1];
            while (bytes.Count < 16 * 1024)
            {
                if (await stream.ReadAsync(one) == 0)
                    return null;
                bytes.Add(one[0]);
                if (bytes.Count >= 4 && bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n')
                    break;
            }

            foreach (var line in Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n"))
            {
                const string header = "Sec-WebSocket-Key:";
                if (line.StartsWith(header, StringComparison.OrdinalIgnoreCase))
                    return line[header.Length..].Trim();
            }

            return null;
        }

        private static async Task WaitForPeerCloseAsync(Stream stream)
        {
            var buffer = new byte[256];
            while (await stream.ReadAsync(buffer) > 0) { }
        }

        private static Task WriteAsciiAsync(Stream stream, string text) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _stop.Dispose();
        }
    }
}
