using Bolt.Client;
using Bolt.Media;
using Bolt.Protocol.Transport;
using NUnit.Framework;

namespace Bolt.Tests;

public sealed class MediaReceiveBoundaryTests
{
    [Test]
    public async Task PauseReceiving_DelayedDecryptCannotEnterResumedGeneration()
    {
        using var crypto = new DelayedEncryption();
        await using var stream = Create();
        stream.SetEncryption(crypto);
        var pending = stream.EnqueueFrameAsync(1, 960, new byte[] { 1 }, 0x10).AsTask();
        await crypto.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stream.PauseReceiving();
        stream.ResumeReceiving();
        crypto.Release.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        await stream.EnqueueFrameAsync(2, 1920, new byte[] { 2 }, 0x10);
        var frame = await ReadOne(stream);
        Assert.Multiple(() =>
        {
            Assert.That(frame.SequenceNumber, Is.EqualTo(2));
            Assert.That(frame.ReceiveGeneration, Is.EqualTo(stream.ReceiveGeneration));
            Assert.That(crypto.FirstPlaintext, Is.EqualTo(new byte[] { 0 }), "discarded plaintext is cleared");
        });
    }

    [Test]
    public async Task PauseReceiving_DiscardsCiphertextWaitingBehindDecrypt()
    {
        using var crypto = new DelayedEncryption();
        await using var stream = Create();
        stream.SetEncryption(crypto);
        stream.QueueReceivedFrame(1, 960, [1], 0x10);
        await crypto.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stream.QueueReceivedFrame(2, 1920, [2], 0x10);
        stream.PauseReceiving();
        stream.QueueReceivedFrame(3, 2880, [3], 0x10);
        stream.ResumeReceiving();
        stream.QueueReceivedFrame(4, 3840, [4], 0x10);
        crypto.Release.SetResult();
        var frame = await ReadOne(stream);
        Assert.That(frame.SequenceNumber, Is.EqualTo(4));
        Assert.That(crypto.Calls, Is.EqualTo(2), "paused/old queued packets never reach crypto");
    }

    [Test]
    public async Task PauseReceiving_ClearsDecodedQueuePreservesIdentityAndSequenceWindow()
    {
        await using var stream = Create();
        var id = stream.StreamId;
        Assert.That(stream.ReceivedSequences.TryMark(42), Is.True);
        await stream.EnqueueFrameAsync(42, 9000, new byte[] { 9 }, 0);
        stream.PauseReceiving();
        await stream.EnqueueFrameAsync(43, 9960, new byte[] { 10 }, 0);
        stream.ResumeReceiving();
        await stream.EnqueueFrameAsync(44, 10920, new byte[] { 11 }, 0);
        var frame = await ReadOne(stream);
        Assert.Multiple(() =>
        {
            Assert.That(frame.SequenceNumber, Is.EqualTo(44));
            Assert.That(frame.Timestamp, Is.EqualTo(10920));
            Assert.That(frame.Data.ToArray(), Is.EqualTo(new byte[] { 11 }));
            Assert.That(stream.StreamId, Is.EqualTo(id));
            Assert.That(stream.ReceivedSequences.TryMark(42), Is.False);
        });
    }

    [Test]
    public async Task PauseReceiving_AlreadyReadFrameKeepsOldGeneration()
    {
        await using var stream = Create();
        await stream.EnqueueFrameAsync(1, 960, new byte[] { 1 }, 0);
        var borrowed = await ReadOne(stream);
        stream.PauseReceiving();
        stream.PauseReceiving();
        stream.ResumeReceiving();
        Assert.That(borrowed.ReceiveGeneration, Is.Not.EqualTo(stream.ReceiveGeneration));
        Assert.That(borrowed.Data.ToArray(), Is.EqualTo(new byte[] { 1 }), "already-consumed memory is owned by the caller");
    }

    [TestCase("fec")]
    [TestCase("plc")]
    [TestCase("jitter")]
    public async Task PauseReceiving_LegacyBuffersAreExplicitlyIncompatible(string feature)
    {
        await using var stream = Create();
        Enable(stream, feature);
        Assert.Throws<InvalidOperationException>(stream.PauseReceiving);
        Assert.That(stream.ReceiveGeneration, Is.Zero);
    }

    [TestCase("fec")]
    [TestCase("plc")]
    [TestCase("jitter")]
    public async Task PauseReceiving_LegacyBuffersCannotBeEnabledAfterBoundary(string feature)
    {
        await using var stream = Create();
        stream.PauseReceiving(); stream.ResumeReceiving();
        Assert.Throws<InvalidOperationException>(() => Enable(stream, feature));
    }

    [Test]
    public async Task Dispose_ReceiveBoundaryCannotReopenStream()
    {
        var stream = Create();
        await stream.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(stream.PauseReceiving);
        Assert.Throws<ObjectDisposedException>(stream.ResumeReceiving);
    }

    private static void Enable(BoltMediaStream stream, string feature)
    {
        switch (feature)
        {
            case "fec": stream.EnableFec(); break;
            case "plc": stream.EnablePlc(); break;
            case "jitter": stream.EnableJitterBuffer(); break;
        }
    }

    private static BoltMediaStream Create() => new(new BoltConnection(new Socket()), Guid.NewGuid(), Guid.NewGuid(), true);
    private static async Task<MediaFrameData> ReadOne(BoltMediaStream stream)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await using var frames = stream.ReadFramesAsync(timeout.Token).GetAsyncEnumerator();
        Assert.That(await frames.MoveNextAsync(), Is.True);
        return frames.Current;
    }

    private sealed class DelayedEncryption : IMediaEncryption
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public byte[]? FirstPlaintext;
        public int Calls;
        public byte[] PublicKey => [];
        public bool IsReady => true;
        public int AuthTagSize => 0;
        public void DeriveKey(ReadOnlySpan<byte> key, Guid call) => throw new NotSupportedException();
        public byte[] Encrypt(ReadOnlySpan<byte> data, uint seq, Guid stream) => throw new NotSupportedException();
        public byte[] Decrypt(ReadOnlySpan<byte> data, uint seq, Guid stream) => throw new NotSupportedException();
        public async Task<byte[]> DecryptAsync(byte[] data, uint seq, uint timestamp, Guid stream)
        {
            Interlocked.Increment(ref Calls);
            if (seq == 1)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                FirstPlaintext = data.ToArray();
                return FirstPlaintext;
            }
            return data.ToArray();
        }
        public void Dispose() => Release.TrySetResult();
    }

    private sealed class Socket : IBoltConnection
    {
        public bool SupportsDatagrams => false;
        public bool IsConnected => true;
        public BoltTransport TransportType => BoltTransport.WebSocket;
        public ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask<(int BytesRead, bool EndOfMessage)> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default) => ValueTask.FromResult((0, true));
        public ValueTask SendDatagramAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask CloseAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
