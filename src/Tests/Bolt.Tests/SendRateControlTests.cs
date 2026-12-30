using Bolt.Media.Congestion;
using Bolt.Protocol;
using NUnit.Framework;

namespace Bolt.Tests;

/// <summary>
/// Phase 1 of call network resilience: the sender's delay-based rate control, its picture ladder and its pacer.
/// The controller is driven through <see cref="LinkSimulation"/>, a bottleneck queue that reports the way the
/// relay does (queue delay, drained capacity, drops) after a feedback delay.
/// </summary>
[CancelAfter(20_000)]
public sealed class SendRateControlTests
{
    [Test]
    public void BackloggedUplinkAndReceiver_ConfirmAStepDownBeforeTheQueueDrains()
    {
        var controller = new SendRateController(6500, new SendRateOptions { MaxTotalKbps = 6500 });
        for (var now = 0; now < 5000; now += 250)
            controller.Update(new SendPathSample(now, 6100, 40, 5, 0, false,
                Receiver: new(now, 5, 6010), Transport: new(now, 5, 0, 0, 6073)));

        // Both ends now measure the bottleneck. A short local queue does not mean it is draining.
        var step = controller.Update(new SendPathSample(5000, 6100, 40, 52, 0, false,
            Receiver: new(5000, 890, 1800), Transport: new(5000, 850, 900, 0, 1750)));
        Assert.That(step.TotalKbps, Is.InRange(1000, 1800));
        var draining = controller.Update(new SendPathSample(5250, 1500, 40, 5, 0, false,
            Receiver: new(5250, 850, 1800), Transport: new(5250, 810, -100, 0, 1750)));
        Assert.That(draining.TotalKbps, Is.EqualTo(step.TotalKbps));
    }

    [Test]
    public async Task PersistentDatagramLoss_LimitsPictureSizeWithoutTakingTheVoiceBudget()
    {
        await using var pacer = new MediaSendPacer((_, _) => ValueTask.CompletedTask);
        var loop = new SendRateLoop(pacer, new SendRateController(4800), new VideoRateLadder(6));
        for (var now = 0; now <= 6000; now += 250)
        {
            loop.Signals.OnTransportFeedback(new(now, 10, 0, 0.02, 4500));
            var tick = loop.Tick(now);
            if (now == 0) Assert.That(tick.Decision.VideoKbps, Is.GreaterThan(4000), "one report is not sustained loss");
        }
        Assert.That(loop.Ladder.Current.BitrateKbps, Is.InRange(250, 1000));
        Assert.That(loop.LastDecision?.AudioKbps, Is.EqualTo(32));
        var limited = loop.LastDecision?.VideoKbps;
        Assert.That(loop.Tick(6250).Decision.VideoKbps, Is.EqualTo(limited), "one report only counts once");
        for (var now = 6500; now <= 9500; now += 250)
        {
            loop.Signals.OnTransportFeedback(new(now, 10, 0, 0, 4500));
            loop.Tick(now);
        }
        Assert.That(loop.LastDecision?.VideoKbps, Is.GreaterThan(limited), "a cleaner path restores the picture budget");
        loop.PathChanged();
        Assert.That(loop.Tick(9750).Decision.VideoKbps, Is.GreaterThan(4000));
    }

    [Test]
    public void DelaySourceChange_DoesNotMakeOneSpikeAStandingQueue()
    {
        var controller = new SendRateController(14911);
        for (var now = 10000; now < 13000; now += 100)
            controller.Update(new SendPathSample(now, 5000, 40, 0, 0, false,
                Receiver: new(now, 10, 5000)));
        var spike = controller.Update(new SendPathSample(13000, 5000, 40, 180, 0, false,
            Receiver: new(13000, 10, 5000)));
        Assert.That(spike.Cause.HasFlag(RateCause.StandingQueue), Is.False);
        Assert.That(spike.LastCut, Is.Null);
    }

    [Test]
    public void SustainedQueue_StillCountsWhenDominantSourceAlternates()
    {
        var controller = new SendRateController(6000);
        SendRateDecision decision = default;
        for (var now = 10000; now <= 12500; now += 100)
        {
            var local = now % 200 == 0;
            decision = controller.Update(new SendPathSample(now, 5000, 40, local ? 200 : 0, 0, false,
                Receiver: new(now, local ? 10 : 200, 5000)));
            if (now < 12000) Assert.That(decision.Cause.HasFlag(RateCause.StandingQueue), Is.False);
        }
        Assert.That(decision.TotalKbps, Is.LessThan(6000));
        Assert.That(decision.LastCut!.Cause.HasFlag(RateCause.StandingQueue), Is.True);
    }

    [Test]
    public void ObservationGap_DoesNotCountAsSustainedQueue()
    {
        var controller = new SendRateController(6000);
        controller.Update(new SendPathSample(10000, 5000, 40, 200, 0, false));
        var resumed = controller.Update(new SendPathSample(15000, 5000, 40, 200, 0, false));
        Assert.That(resumed.Cause.HasFlag(RateCause.StandingQueue), Is.False);
    }

    [Test]
    public void StaleReceiver_CannotInventGrowingDelayOrMeasuredCapacity()
    {
        var controller = new SendRateController(6000);
        var decision = controller.Update(new SendPathSample(5000, 1000, 40, 0, 0, false,
            Receiver: new(1000, 900, 100), Transport: new(5000, 5, 0, 0, 1000)));
        Assert.Multiple(() =>
        {
            Assert.That(decision.DelayMs, Is.EqualTo(5));
            Assert.That(decision.CapacityKbps, Is.Zero);
            Assert.That(decision.ReceiverAgeMs, Is.EqualTo(4000));
            Assert.That(decision.ApplicationLimited, Is.True);
        });
    }

    [Test]
    public void DrainingReceiver_DoesNotRepeatedlyCutFromTheOldRate()
    {
        var controller = new SendRateController(6000);
        var first = controller.Update(new SendPathSample(10000, 5000, 40, 900, 0, true,
            Receiver: new(10000, 900, 1000)));
        var next = controller.Update(new SendPathSample(11000, 1000, 40, 0, 0, false,
            Receiver: new(11000, 700, 300), Transport: new(11000, 10, 0, 0, 1000)));
        Assert.That(next.TotalKbps, Is.EqualTo(first.TotalKbps));
        Assert.That(next.Cause.HasFlag(RateCause.Draining), Is.True);
        Assert.That(next.LastCut!.LocalMs, Is.EqualTo(900), "diagnostics retain the actual cut inputs");
        Assert.That(next.Cuts, Has.Length.EqualTo(1));
    }

    [Test]
    public void FirstCongestion_CannotCollapseTheBudgetInOneCut_AtRealDeviceUptime()
    {
        var controller = new SendRateController(16_087);
        const long now = 6_000_000;
        var first = controller.Update(new SendPathSample(now, 5000, 40, 800, 1000, true,
            Receiver: new(now, 800, 1000), Transport: new(now, 300, 0, 0, 1000)));
        Assert.That(first.TotalKbps, Is.InRange(8043, 8044), "the first transient costs at most half, not 16 Mbps to 917 kbps");
        // A genuinely small link must still win once the brief first-congestion protection has expired.
        var sustained = controller.Update(new SendPathSample(now + 4000, 1000, 40, 1200, 1000, true,
            Receiver: new(now + 4000, 1200, 1000), Transport: new(now + 4000, 900, 0, 0.2, 1000)));
        Assert.That(sustained.TotalKbps, Is.LessThanOrEqualTo(1000));
        controller.StartPicture(16_087);
        var restarted = controller.Update(new SendPathSample(now + 10_000, 5000, 40, 800, 1000, true,
            Receiver: new(now + 10_000, 800, 1000)));
        Assert.That(restarted.TotalKbps, Is.InRange(8043, 8044), "a new picture gets its own first-congestion window");
    }

    [Test]
    public void CalmReceiverThroughput_IsNotACapacityLimit_WhenOnlyTheUplinkQueues()
    {
        var controller = new SendRateController(12_000);
        var decision = controller.Update(new SendPathSample(1000, 5000, 40, 600, 0, true,
            Receiver: new(1000, 10, 500), Transport: new(1000, 300, 0, 0, 4000)));
        Assert.That(decision.CapacityKbps, Is.EqualTo(4000),
            "the receiver's quiet/application-limited window must not override measured uplink capacity");
        var downstream = controller.Update(new SendPathSample(5000, 5000, 40, 600, 0, true,
            Receiver: new(5000, 600, 500), Transport: new(5000, 300, 0, 0, 4000)));
        Assert.That(downstream.CapacityKbps, Is.EqualTo(500), "a backlogged receiver still constrains the path");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ConfirmedOverload_BypassesFirstCutProtection(bool relayLimited)
    {
        var controller = new SendRateController(16_000);
        var decision = controller.Update(new SendPathSample(6_000_000, 5000, 40, 900, 0, true,
            Relay: relayLimited ? new(6_000_000, 900, 0, 450, true, BaseLost: true) : null,
            Transport: relayLimited ? null : new(6_000_000, 900, 0, 0.25, 450)));
        Assert.That(decision.TotalKbps, Is.LessThanOrEqualTo(450), "confirmed overload still cuts directly to capacity");
    }

    [Test]
    public void Diagnostics_UplinkLoss_ExplainsCutAndKeepsItAfterRecovery()
    {
        var controller = new SendRateController(6000);
        var cut = controller.Update(new SendPathSample(1000, 6000, 40, 7, 0, false,
            Relay: new(1000, 8, 9, 0, false), Receiver: new(1000, 10, 5000),
            Transport: new(1000, 11, 0, 0.25, 4000)));
        Assert.Multiple(() =>
        {
            Assert.That(cut.Cause.HasFlag(RateCause.UplinkLoss), Is.True);
            Assert.That(cut.LocalDelayMs, Is.EqualTo(7));
            Assert.That(cut.TransportDelayMs, Is.EqualTo(11));
            Assert.That(cut.RelayDelayMs, Is.EqualTo(8));
            Assert.That(cut.ReceiverDelayMs, Is.EqualTo(10));
            Assert.That(cut.UplinkLossPercent, Is.EqualTo(25));
            Assert.That(cut.LastCutFromKbps, Is.EqualTo(6000));
            Assert.That(cut.LastCutToKbps, Is.LessThan(6000));
        });
        var recovered = controller.Update(new SendPathSample(2000, 3000, 40, 0, 0, false,
            Receiver: new(2000, 0, 3000), Transport: new(2000, 0, 0, 0, 4000)));
        Assert.That(recovered.LastCutCause, Is.EqualTo(cut.LastCutCause));
        Assert.That(recovered.LastCutAgeMs, Is.EqualTo(1000));
        var stale = controller.Update(new SendPathSample(60000, 3000, 40, 0, 0, false,
            Receiver: new(2000, 10, 3000), Transport: new(2000, 11, 0, 0.25, 4000)));
        Assert.That(stale.ReceiverDelayMs, Is.Null);
        Assert.That(stale.UplinkLossPercent, Is.Null, "stale feedback must not look current");
    }

    // ── Step responses ──

    [Test]
    public void AnOverloadOffer_LandsOnTheLinkWithinASecond_AndSettlesWithoutOscillating()
    {
        // A 720p offer (about 1.6 Mbps) on a 512 kbps link with 500 ms RTT.
        var sim = new LinkSimulation(capacityKbps: 450, oneWayMs: 250, startTier: 720);
        sim.Run(1_500);
        Assert.That(sim.Estimate, Is.LessThanOrEqualTo(450), "the first reports of a growing queue cut straight to the link");
        sim.Run(58_500);
        var settled = sim.Trace.Where(x => x.At >= 20_000).ToArray();
        Assert.Multiple(() =>
        {
            // AIMD around the link: probing past it slowly, then a cut, never a collapse.
            Assert.That(settled.Average(x => x.Estimate), Is.InRange(300, 500), "it uses most of the link");
            Assert.That(settled.Min(x => x.Estimate), Is.GreaterThan(300), "without cutting far below it");
            Assert.That(settled.Max(x => x.QueueMs), Is.LessThan(800), "and keeps the queue short");
            Assert.That(sim.RungChangesAfter(20_000), Is.LessThanOrEqualTo(2), "without flapping between picture sizes");
            Assert.That(settled.Any(x => x.Suspended), Is.False);
        });
    }

    [Test]
    public void A1080pOffer_On512kAt1000msRtt_StillConvergesInAFewSeconds()
    {
        var sim = new LinkSimulation(capacityKbps: 450, oneWayMs: 500, startTier: 1080);
        sim.Run(5_000);
        Assert.That(sim.Estimate, Is.LessThanOrEqualTo(450));
        sim.Run(55_000);
        var settled = sim.Trace.Where(x => x.At >= 20_000).ToArray();
        Assert.That(settled.Max(x => x.QueueMs), Is.LessThan(1_200));
        Assert.That(sim.RungChangesAfter(20_000), Is.LessThanOrEqualTo(2));
    }

    [Test]
    public void AGoodLink_RampsFrom240pToHighQuality()
    {
        var sim = new LinkSimulation(capacityKbps: 4_000, oneWayMs: 50, startTier: 240);
        sim.Run(60_000);
        Assert.Multiple(() =>
        {
            Assert.That(sim.Rung.Height, Is.GreaterThanOrEqualTo(720), "a 4 Mbps link carries at least 720p");
            Assert.That(sim.Trace.Where(x => x.At >= 30_000).Max(x => x.QueueMs), Is.LessThan(900));
            Assert.That(sim.RungChangesAfter(30_000), Is.Zero, "a keyframe burst does not cost the picture size");
        });
    }

    [Test]
    public void ABandwidthStepDown_IsFollowedWithinASecond_AndAStepUpIsProbedBackSlowly()
    {
        var sim = new LinkSimulation(capacityKbps: 4_000, oneWayMs: 50, startTier: 720);
        sim.Run(40_000);
        var before = sim.Estimate;
        Assert.That(before, Is.GreaterThan(1_500));
        sim.CapacityKbps = 480;
        sim.Run(1_500);
        Assert.That(sim.Estimate, Is.LessThanOrEqualTo(480), "fast down");
        sim.Run(28_500);
        Assert.That(sim.Trace.Where(x => x.At >= sim.Now - 15_000).Max(x => x.QueueMs), Is.LessThan(800));
        sim.CapacityKbps = 4_000;
        sim.Run(3_000);
        Assert.That(sim.Estimate, Is.LessThan(1_000), "slow up: no jump back to the old rate");
        sim.Run(57_000);
        Assert.That(sim.Estimate, Is.GreaterThan(1_500), "but it does find the room again");
    }

    [Test]
    public void ALinkTooSmallForVideo_KeepsVoice_AndBringsVideoBackWhenItRecovers()
    {
        var sim = new LinkSimulation(capacityKbps: 100, oneWayMs: 250, startTier: 360);
        sim.Run(20_000);
        Assert.That(sim.Suspended, Is.True, "video stands down so audio keeps the link");
        Assert.That(sim.Trace.Where(x => x.At >= 10_000).Average(x => x.QueueMs), Is.LessThan(500));
        sim.CapacityKbps = 1_000;
        sim.Run(60_000);
        Assert.That(sim.Suspended, Is.False, "and resumes by itself");
        Assert.That(sim.Rung.Height, Is.GreaterThanOrEqualTo(240));
    }

    [Test]
    public void APathSwitch_NeverLowersTheEstimate_NorRestartsThePicture()
    {
        // A media path switch (data channel to WebSocket or back) is not an outage of the link. Restarting from half the
        // stable rate on every switch, with a flapping path every few seconds, ground video down to "not enough
        // bandwidth" on a good 5G link (production, 12:49-12:54 UTC).
        var sim = new LinkSimulation(capacityKbps: 4_000, oneWayMs: 35, startTier: 360);
        sim.Run(40_000);
        var before = sim.Estimate;
        var restarts = sim.Controller.Restarts;
        Assert.That(before, Is.GreaterThan(1_500));
        for (var i = 0; i < 5; i++)
        {
            sim.Controller.RestartAfterPathChange(sim.Now);
            sim.Run(3_000);
        }
        Assert.Multiple(() =>
        {
            Assert.That(sim.Estimate, Is.GreaterThanOrEqualTo(3_000), "five switches cost the 4 Mbit/s link's estimate nothing");
            Assert.That(sim.Controller.Restarts, Is.EqualTo(restarts), "and never restart the picture (a keyframe each)");
            Assert.That(sim.Suspended, Is.False);
        });
    }

    [Test]
    public void ALinkThatStaysBad_BacksOffResumeAttempts()
    {
        var controller = new SendRateController(400);
        var now = 0L;
        var holds = new List<int>();
        var wasSuspended = false;
        for (; now < 180_000; now += 250)
        {
            // Every time video is back the queue explodes; with video off the link is calm.
            var delay = controller.VideoSuspended ? 20 : 900;
            var decision = controller.Update(new SendPathSample(now, controller.VideoSuspended ? 60 : 300, 60, delay, 0, false,
                new RelaySignal(now, delay, 0, 90, !controller.VideoSuspended)));
            if (decision.VideoSuspended && !wasSuspended) holds.Add(controller.ResumeHoldMs);
            wasSuspended = decision.VideoSuspended;
        }
        Assert.That(holds.Count, Is.GreaterThanOrEqualTo(2));
        Assert.That(holds.Last(), Is.GreaterThan(holds.First()), "each failed resume waits longer");
        Assert.That(holds.Count, Is.LessThan(12), "and it does not flap");
    }

    [Test]
    public void NoNewsFromDownstream_IsNotGoodNews()
    {
        var controller = new SendRateController(300);
        long now = 0;
        // A relay reported once, then went silent (a dead link): the estimate must not climb.
        controller.Update(new SendPathSample(now, 300, 60, 10, 0, false, new RelaySignal(now, 10, 0, 0, false)));
        var whileFresh = 0;
        for (now = 250; now < 30_000; now += 250)
        {
            controller.Update(new SendPathSample(now, 300, 60, 10, 0, false, new RelaySignal(0, 10, 0, 0, false)));
            if (now == controller.Options.ReportFreshMs) whileFresh = controller.EstimateKbps;
        }
        Assert.That(controller.EstimateKbps, Is.EqualTo(whileFresh), "only the steps it took while the report was fresh");
        Assert.That(controller.EstimateKbps, Is.LessThanOrEqualTo(600), "about a second of start-up ramp at most");
    }

    [Test]
    public void AudioStaysRobust_UnderCongestion_AndGoesHigherOnlyWithClearHeadroom()
    {
        var tight = new SendRateController(200);
        var decision = tight.Update(new SendPathSample(0, 200, 60, 10, 0, false));
        Assert.That(decision.AudioKbps, Is.EqualTo(24));

        var roomy = new SendRateController(3_000);
        SendRateDecision last = default;
        for (long now = 0; now < 40_000; now += 250)
            last = roomy.Update(new SendPathSample(now, 2_900, 90, 5, 0, false, new RelaySignal(now, 5, 0, 0, false)));
        Assert.That(last.AudioKbps, Is.EqualTo(40));
        Assert.That(new SendRateController(800).Update(new SendPathSample(0, 800, 80, 5, 0, false)).AudioKbps, Is.EqualTo(32));
    }

    [TestCase(0, 428)]
    [TestCase(45, 428)]
    [TestCase(100, 380)]
    public void LiveAudio_ReservesPacketFramingAndVoiceRate_BeforeAllocatingVideo(int sampledAudio, int expectedVideo)
    {
        var controller = new SendRateController(512);
        var decision = controller.Update(new SendPathSample(0, 500, sampledAudio, 5, 0, false));
        Assert.That(decision.VideoKbps, Is.EqualTo(expectedVideo),
            "20 ms Opus reserves 32 kbps voice plus 52 kbps framing even in a quiet window; higher observed audio is retained");
    }

    [Test]
    public void LongerAudioPackets_ReleaseTheirSavedFramingBudgetToVideo()
    {
        var controller = new SendRateController(512);
        var decision = controller.Update(new SendPathSample(0, 500, 39, 5, 0, false, AudioPacketsPerSecond: 17));
        Assert.That(decision.VideoKbps, Is.EqualTo(463), "60 ms packets reserve 32 + 17 kbps, instead of the 20 ms packet rate");
    }

    [TestCase(50, 45, 373)]
    [TestCase(17, 39, 423)]
    [TestCase(50, 100, 277)]
    public void RedundantAudio_ReservesTheRepeatedFrame_AndSharesTransportFraming(int packets, int observedAudio, int video)
    {
        var decision = new SendRateController(512).Update(new SendPathSample(0, 500, observedAudio, 5, 0, false,
            AudioPacketsPerSecond: packets, AudioRedundancy: true));
        Assert.That(decision.VideoKbps, Is.EqualTo(video), "only the encrypted media frame is repeated; the datagram's outer headers are paid once");
    }

    [Test]
    public async Task RateLoop_AllocatesUsingTheAudioDurationTheEncoderAccepted()
    {
        await using var pacer = new MediaSendPacer((_, _) => ValueTask.CompletedTask);
        var loop = new SendRateLoop(pacer, new SendRateController(512), new VideoRateLadder());
        loop.Audio.MaxFrameMs = 60;
        loop.Audio.Applied(60);
        Assert.That(loop.Tick(0).Decision.VideoKbps, Is.EqualTo(463));
        loop.Audio.Applied(20);
        Assert.That(loop.Tick(250).Decision.VideoKbps, Is.EqualTo(428), "a browser refusing long packets still pays 50 packets per second");
    }

    [Test]
    public void ADrainingQueue_IsNotCutAgain()
    {
        var controller = new SendRateController(1_600);
        long now = 0;
        // The relay lost base pictures: a cut straight to the link it measured.
        controller.Update(new SendPathSample(now, 1_600, 80, 900, 0, false, new RelaySignal(now, 900, 0, 450, true, BaseLost: true)));
        var afterCut = controller.EstimateKbps;
        // The queue now shrinks steadily: the cut is working.
        for (var delay = 880; delay > 300; delay -= 40)
        {
            now += 250;
            controller.Update(new SendPathSample(now, 380, 80, delay, 0, false, new RelaySignal(now, delay, 0, 450, false)));
        }
        Assert.That(controller.EstimateKbps, Is.EqualTo(afterCut));
    }

    [Test, Explicit("prints simulation traces for tuning")]
    public void PrintTraces()
    {
        foreach (var (capacity, oneWay, tier) in new[] { (450, 250, 720), (450, 500, 1080), (4_000, 50, 240), (130, 500, 720) })
        {
            var sim = new LinkSimulation(capacity, oneWay, tier);
            sim.Run(60_000);
            TestContext.Out.WriteLine($"== capacity {capacity} one-way {oneWay} start {tier}p");
            TestContext.Out.WriteLine(sim.ToString());
        }
    }

    // ── Ladder ──

    [Test]
    public void Ladder_DropsStraightToTheRungThatFits_ButClimbsOneStepAfterAHold()
    {
        var ladder = new VideoRateLadder(VideoRateLadder.IndexForHeight(1080));
        var down = ladder.Place(300, 0, congested: true);
        Assert.That(down!.Value.Rung.Height, Is.EqualTo(360), "one decision, several rungs");
        Assert.That(ladder.Place(2_000, 100, congested: false)?.Rung.Height ?? 360, Is.EqualTo(360), "raise the bitrate first");
        ladder.Place(2_000, 5_000, congested: false);
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(360), "no size goes up soon after one came down");
        ladder.Place(2_000, VideoRateLadder.UpBackoffMs, congested: false);
        ladder.Place(2_000, VideoRateLadder.UpBackoffMs + VideoRateLadder.UpHoldMs, congested: false);
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(540), "then one rung after the hold");
    }

    [Test]
    public void Ladder_ASizeTheLinkCannotHold_IsOfferedLessAndLessOften()
    {
        var ladder = new VideoRateLadder(VideoRateLadder.IndexForHeight(360));
        var ups = new List<long>();
        var atSize = 360;
        // The budget affords 540p, but every time it gets there the link cuts it back within seconds.
        for (long now = 0; now < 300_000; now += 250)
        {
            var budget = ladder.Current.Rung.Height == 540 ? 400 : 800;
            ladder.Place(budget, now, congested: false);
            if (ladder.Current.Rung.Height != atSize) { if (ladder.Current.Rung.Height == 540) ups.Add(now); atSize = ladder.Current.Rung.Height; }
        }
        var gaps = ups.Zip(ups.Skip(1), (a, b) => b - a).ToArray();
        Assert.That(gaps.Last(), Is.GreaterThanOrEqualTo(VideoRateLadder.MaxUpBackoffMs), "the wait doubles up to its cap");
        Assert.That(ups.Count, Is.LessThan(12), "instead of flapping every few seconds");
    }

    [Test]
    public void Ladder_HasAGapBetweenItsDownAndUpThresholds()
    {
        var ladder = new VideoRateLadder(VideoRateLadder.IndexForHeight(360));
        var rung = VideoRateLadder.Rungs[VideoRateLadder.IndexForHeight(540)];
        // Just above 540p's minimum is not enough to climb there...
        for (long now = 0; now < 10_000; now += 250) ladder.Place(rung.MinKbps + 10, now, false);
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(360));
        // ...but once there, the same budget keeps it there.
        for (long now = 10_000; now < 14_000; now += 250) ladder.Place(rung.UpKbps + 10, now, false);
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(540));
        for (long now = 14_000; now < 24_000; now += 250) ladder.Place(rung.MinKbps + 10, now, false);
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(540));
    }

    [Test]
    public void Ladder_Uses60FpsOnlyOnTheTopRungWithRoomToSpare_AndDropsItFirst()
    {
        var ladder = new VideoRateLadder(VideoRateLadder.IndexForHeight(720), allow60: true);
        ladder.SetCeiling(720, allow60: true);
        for (long now = 0; now < 3_000; now += 250) ladder.Place(1_400, now, false);
        Assert.That(ladder.Current.Rung.Framerate, Is.EqualTo(30), "1.4 Mbps does not pay for 720p60");
        for (long now = 3_000; now < 7_000; now += 250) ladder.Place(2_600, now, false);
        Assert.That(ladder.Current.Rung, Is.EqualTo(new VideoRung(1280, 720, 60, 1_500, 3_900)));
        ladder.Place(1_200, 7_250, true);
        Assert.That(ladder.Current.Rung.Framerate, Is.EqualTo(30), "frame rate goes before resolution");
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(720));

        var noPreference = new VideoRateLadder(VideoRateLadder.IndexForHeight(720), allow60: false);
        noPreference.SetCeiling(720, allow60: false);
        for (long now = 0; now < 10_000; now += 250) noPreference.Place(10_000, now, false);
        Assert.That(noPreference.Current.Rung.Framerate, Is.EqualTo(30), "the user's preference is the ceiling");
    }

    [Test]
    public void Ladder_ACpuBacklogCapsThePictureEvenWithBandwidthToSpare()
    {
        var ladder = new VideoRateLadder(VideoRateLadder.IndexForHeight(1080));
        Assert.That(ladder.ReduceForCpu(), Is.True);
        for (long now = 0; now < 20_000; now += 250) ladder.Place(20_000, now, false);
        Assert.That(ladder.Current.Rung.Height, Is.EqualTo(900));
    }

    // ── Simulation ──

    /// <summary>
    /// A sender (pacer-free: its output is the controller's allocation) into a bottleneck queue drained at
    /// <see cref="CapacityKbps"/>, with a relay report every 250 ms that reaches the sender after one one-way
    /// delay. Keyframes are bursts, and the relay drops video when its queue passes 1.5 s, like the real one.
    /// </summary>
    private sealed class LinkSimulation
    {
        private readonly SendRateController _controller;
        private readonly VideoRateLadder _ladder;
        private readonly Queue<(long At, RelaySignal Signal)> _inFlight = new();
        private readonly int _oneWayMs;
        private double _queueBytes;
        private double _drained;
        private int _sentWindowBytes, _audioWindowBytes;
        private RelaySignal? _relay;
        private long _nextReport, _nextTick;
        private double _nextPicture;
        private int _pictures;
        private bool _dropping;
        private VideoRung _lastRung;
        private readonly List<long> _rungChanges = [];

        public LinkSimulation(int capacityKbps, int oneWayMs, int startTier)
        {
            CapacityKbps = capacityKbps;
            _oneWayMs = oneWayMs;
            _ladder = new VideoRateLadder(VideoRateLadder.IndexForHeight(startTier));
            var start = _ladder.Current.Rung;
            _ladder.Place((start.MinKbps + start.MaxKbps) / 2, 0, true);
            _lastRung = _ladder.Current.Rung;
            _controller = new SendRateController(_ladder.Current.BitrateKbps + 80);
        }

        public int CapacityKbps { get; set; }
        public long Now { get; private set; }
        public int Estimate => _controller.EstimateKbps;
        public SendRateController Controller => _controller;
        public bool Suspended => _controller.VideoSuspended;
        public VideoRung Rung => _ladder.Current.Rung;
        public List<(long At, int Estimate, int QueueMs, bool Suspended, VideoSetting Rung)> Trace { get; } = [];
        public int RungChangesAfter(long at) => _rungChanges.Count(x => x >= at);

        public void Run(long milliseconds)
        {
            var end = Now + milliseconds;
            for (; Now < end; Now += 10)
            {
                // Audio: 20 ms packets of Opus 32k plus overhead.
                if (Now % 20 == 0) Offer(80 + 130, audio: true);
                // Video at the ladder's bitrate and frame rate, a keyframe (6x) every 10 s.
                var rung = _ladder.Current.Rung;
                if (!_controller.VideoSuspended && Now >= _nextPicture)
                {
                    _nextPicture = Math.Max(_nextPicture + 1000.0 / rung.Framerate, Now);
                    var perPicture = _ladder.Current.BitrateKbps * 1000 / 8.0 / rung.Framerate;
                    var key = _pictures++ % (rung.Framerate * 10) == 0;
                    if (!_dropping) Offer((int)(perPicture * (key ? 6 : 0.9)), audio: false);
                }
                // Drain the bottleneck.
                var drain = Math.Min(_queueBytes, CapacityKbps * 10 / 8.0);
                _queueBytes -= drain;
                _drained += drain;
                var queueMs = (int)(_queueBytes * 8 / CapacityKbps);
                _dropping = queueMs > 1_500;
                if (_dropping) _queueBytes = Math.Min(_queueBytes, CapacityKbps * 1_000 / 8.0);

                if (Now >= _nextReport)
                {
                    _nextReport = Now + 250;
                    var limited = queueMs >= 40;
                    _inFlight.Enqueue((Now + _oneWayMs, new RelaySignal(0, queueMs, 0, limited ? CapacityKbps : 0, _dropping, BaseLost: _dropping)));
                }
                while (_inFlight.Count > 0 && _inFlight.Peek().At <= Now)
                {
                    var (_, signal) = _inFlight.Dequeue();
                    _relay = signal with { ReceivedAtMs = Now };
                }

                if (Now >= _nextTick)
                {
                    _nextTick = Now + SendRateLoop.IntervalMs;
                    var sent = _sentWindowBytes * 8 / SendRateLoop.IntervalMs;
                    var audio = _audioWindowBytes * 8 / SendRateLoop.IntervalMs;
                    _sentWindowBytes = _audioWindowBytes = 0;
                    var decision = _controller.Update(new SendPathSample(Now, sent, audio, 0, 0, false, _relay));
                    if (!decision.VideoSuspended)
                        _ladder.Place(decision.VideoKbps, Now, decision.Signal != RateSignal.Normal);
                    if (_ladder.Current.Rung != _lastRung) { _rungChanges.Add(Now); _lastRung = _ladder.Current.Rung; }
                    Trace.Add((Now, decision.TotalKbps, queueMs, decision.VideoSuspended, _ladder.Current));
                }
            }
        }

        private void Offer(int bytes, bool audio)
        {
            _queueBytes += bytes;
            _sentWindowBytes += bytes;
            if (audio) _audioWindowBytes += bytes;
        }

        public override string ToString() => string.Join("\n", Trace.Where((_, i) => i % 4 == 0)
            .Select(x => $"{x.At / 1000.0,6:F1}s E={x.Estimate,5} q={x.QueueMs,5} {x.Rung} {(x.Suspended ? "SUSP" : "")}"));
    }
}
