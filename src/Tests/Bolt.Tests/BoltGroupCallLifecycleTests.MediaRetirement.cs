using Bolt.Protocol;
using NUnit.Framework;

namespace Bolt.Tests;

public sealed partial class BoltGroupCallLifecycleTests
{
    [Test]
    public async Task OwnedStreamRetirement_ReleasesSingleSlotAndQuota_WithoutLeavingCall()
    {
        await using var f = await Fixture.CreateAsync(configure: options => options.MaxMediaStreamsPerPrincipal = 1);
        f.Policy.Accepted.UnionWith(["a", "b"]);
        await f.Join("a"); await f.Join("b");
        var old = await f.VideoConfig("a");
        await f.Peers["a"].ProcessAsync(Frame(w => BoltCodec.WriteCallSignal(w, f.Call, SignalType.StreamEnded, old.ToByteArray())));
        await f.Peers["a"].ProcessAsync(Frame(w => BoltCodec.WriteCallSignal(w, f.Call, SignalType.StreamEnded, old.ToByteArray())));
        var next = await f.VideoConfig("a");
        await f.SendVideo("a", old, keyframe: true);
        await f.SendVideo("a", next, keyframe: true);
        Assert.That(() => f.Peers["b"].Media(next), Has.Count.EqualTo(1).After(2000, 10));
        Assert.Multiple(() =>
        {
            Assert.That(f.Peers["b"].Media(old), Is.Empty);
            Assert.That(f.Peers["b"].Signals(SignalType.StreamEnded), Is.EqualTo(1), "duplicate retirement is idempotent");
            Assert.That(f.Peers["b"].Count(FrameType.MediaConfig), Is.EqualTo(2));
            Assert.That(f.Participants(), Is.EquivalentTo(new[] { "a", "b" }));
        });
        f.Policy.Accepted.Add("c");
        Assert.That(await f.Join("c"), Is.True);
        Assert.That(() => f.Peers["c"].Count(FrameType.MediaConfig), Is.EqualTo(1).After(2000, 10),
            "a late join receives only the replacement, never a retired configuration");
    }

    [TestCase("b", false, false)] // admitted peer cannot retire another sender
    [TestCase("c", false, false)] // unadmitted connection cannot retire it
    [TestCase("a", true, false)]  // wrong call
    [TestCase("a", false, true)]  // malformed payload
    public async Task StreamRetirement_RejectsForeignOrMalformedRequests(string requester, bool wrongCall, bool malformed)
    {
        await using var f = await Fixture.CreateAsync();
        f.Policy.Accepted.UnionWith(["a", "b"]);
        await f.Join("a"); await f.Join("b");
        var stream = await f.VideoConfig("a");
        await f.Peers[requester].ProcessAsync(Frame(w => BoltCodec.WriteCallSignal(w,
            wrongCall ? Guid.NewGuid() : f.Call, SignalType.StreamEnded, malformed ? new byte[15] : stream.ToByteArray())));
        await f.SendVideo("a", stream, keyframe: true);
        Assert.That(() => f.Peers["b"].Media(stream), Has.Count.EqualTo(1).After(2000, 10));
        Assert.That(f.Peers["b"].Signals(SignalType.StreamEnded), Is.Zero);
    }
}
