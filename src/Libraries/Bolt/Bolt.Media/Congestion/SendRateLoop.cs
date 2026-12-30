using Bolt.Protocol;

namespace Bolt.Media.Congestion;

/// <summary>
/// The remote half of a sender's congestion signals: the relay's reports and the receivers' delay reports for
/// this sender's own streams, kept per media kind and aggregated to the worst receiver.
/// </summary>
public sealed class SendPathSignals
{
    private readonly object _sync = new();
    private (MediaCongestionData Report, long At)? _relayVideo, _relayAudio;
    private bool _relayDropping, _relayBaseLost;
    private readonly List<(long At, Guid Stream, bool Video, int DelayMs, int Kbps)> _feedback = [];
    private ReceiverSignal? _lastReceiver;
    private TransportSignal? _transport;
    private readonly List<(long At, int Kbps, bool AtLeast)> _downlinks = [];
    /// <summary>Receivers repeat their downlink with every report (four a second); this window holds each one's latest.</summary>
    public const int DownlinkWindowMs = 3_000;
    private const int FeedbackWindowMs = 1_000;
    /// <summary>A receiver that went quiet is still reported, as it last was, for this long (see <see cref="SendRateController"/>).</summary>
    public const int SilentReceiverMs = 15_000;
    /// <summary>Direct one-to-one routes have exactly one reporter per stream. Server routes may fan out.</summary>
    public bool SingleReceiver { get; set; }

    public void Clear()
    {
        lock (_sync)
        {
            _relayVideo = _relayAudio = null;
            _relayDropping = _relayBaseLost = false;
            _feedback.Clear();
            _lastReceiver = null;
            _transport = null;
            _downlinks.Clear();
        }
    }

    /// <summary>
    /// The smallest downlink any receiver reported recently (its start probe or hints; see
    /// <see cref="MediaFeedbackData.DownlinkKbps"/>), and whether that one is only a lower bound. Null when none did.
    /// </summary>
    public (int Kbps, bool AtLeast)? ReceiversDownlink(long nowMs)
    {
        lock (_sync)
        {
            _downlinks.RemoveAll(x => nowMs - x.At > DownlinkWindowMs);
            if (_downlinks.Count == 0) return null;
            // A receiver that found its limit bounds the sender; lower bounds only count when no receiver found one.
            var exact = _downlinks.Where(x => !x.AtLeast).ToArray();
            return exact.Length > 0 ? (exact.Min(x => x.Kbps), false) : (_downlinks.Min(x => x.Kbps), true);
        }
    }

    /// <summary>The relay's transport feedback on this sender's uplink (datagram paths whose relay reports it).</summary>
    public void OnTransportFeedback(in TransportSignal signal)
    {
        lock (_sync) _transport = signal;
    }

    /// <summary>The latest transport feedback, when it is fresh.</summary>
    public TransportSignal? TakeTransport(long nowMs, int freshMs = 1_500)
    {
        lock (_sync) return _transport is { } signal && nowMs - signal.ReceivedAtMs <= freshMs ? signal : null;
    }

    public void OnCongestionReport(in MediaCongestionData report, bool video, long nowMs)
    {
        lock (_sync)
        {
            if (video) _relayVideo = (report, nowMs);
            else _relayAudio = (report, nowMs);
            if ((report.Flags & MediaCongestionFlags.Dropping) != 0) _relayDropping = true;
            if ((report.Flags & MediaCongestionFlags.BaseLayerLost) != 0) _relayBaseLost = true;
        }
    }

    public void OnReceiverFeedback(in MediaFeedbackData feedback, bool video, long nowMs)
    {
        if (feedback.DownlinkKbps > 0)
            lock (_sync)
            {
                _downlinks.Add((nowMs, (int)Math.Min(feedback.DownlinkKbps, int.MaxValue), feedback.DownlinkAtLeast));
                _downlinks.RemoveAll(x => nowMs - x.At > DownlinkWindowMs);
            }
        if (!feedback.HasDelayReport) return;
        lock (_sync)
        {
            var stream = feedback.StreamId;
            if (SingleReceiver) _feedback.RemoveAll(x => x.Stream == stream);
            _feedback.Add((nowMs, feedback.StreamId, video, feedback.QueueDelayMs, (int)Math.Min(feedback.ReceivedKbps, int.MaxValue)));
            _feedback.RemoveAll(x => nowMs - x.At > FeedbackWindowMs);
        }
    }

    /// <summary>
    /// The latest signals as the controller reads them. The relay's per-stream capacity shares add up to this
    /// sender's share of the worst receiver; a stream the relay did not find limited is counted at what it sends.
    /// A drop report is consumed once.
    /// </summary>
    public (RelaySignal? Relay, ReceiverSignal? Receiver) Take(long nowMs, int sentVideoKbps, int sentAudioKbps, int freshMs = 1_500)
    {
        lock (_sync)
        {
            RelaySignal? relay = null;
            var video = _relayVideo is { } v && nowMs - v.At <= freshMs ? v : ((MediaCongestionData, long)?)null;
            var audio = _relayAudio is { } a && nowMs - a.At <= freshMs ? a : ((MediaCongestionData, long)?)null;
            if (video is not null || audio is not null)
            {
                int queue = 0, uplink = 0, capacity = 0;
                var limited = false;
                long at = 0;
                foreach (var (report, received, sent) in new[] { (video, true, sentVideoKbps), (audio, false, sentAudioKbps) })
                {
                    if (report is not { } r) continue;
                    at = Math.Max(at, r.Item2);
                    queue = Math.Max(queue, r.Item1.QueueDelayMs);
                    uplink = Math.Max(uplink, r.Item1.UplinkDelayMs);
                    if ((r.Item1.Flags & MediaCongestionFlags.Limited) != 0 && r.Item1.AllowedKbps > 0)
                    {
                        limited = true;
                        capacity += (int)Math.Min(r.Item1.AllowedKbps, int.MaxValue);
                    }
                    else capacity += sent;
                }
                relay = new RelaySignal(at, queue, uplink, limited ? capacity : 0, _relayDropping, _relayBaseLost);
                _relayDropping = _relayBaseLost = false;
            }

            ReceiverSignal? receiver = null;
            _feedback.RemoveAll(x => nowMs - x.At > FeedbackWindowMs);
            if (_feedback.Count > 0)
            {
                // Delay and throughput must describe the same report, not extrema from different moments.
                var worst = _feedback.MaxBy(x => x.DelayMs);
                var other = _feedback.Where(x => x.Video != worst.Video).OrderByDescending(x => x.At).FirstOrDefault();
                var otherRate = other.At > 0 ? other.Kbps : worst.Video ? sentAudioKbps : sentVideoKbps;
                receiver = _lastReceiver = new ReceiverSignal(worst.At, worst.DelayMs, worst.Kbps + otherRate);

            }
            // Receivers that stopped reporting are not fine: their feedback rides the same congested path back.
            else if (_lastReceiver is { } last && nowMs - last.ReceivedAtMs <= SilentReceiverMs)
                receiver = last;
            return (relay, receiver);
        }
    }
}

/// <summary>What one tick of <see cref="SendRateLoop"/> asks the host to do.</summary>
/// <param name="Decision">The controller's allocation.</param>
/// <param name="Video">New encoder setting (size, frame rate, bitrate), or null to keep the current one.</param>
/// <param name="SuspendVideo">Video must stand down now.</param>
/// <param name="ResumeVideo">Video may come back now, at <paramref name="Video"/>.</param>
/// <param name="AudioKbps">New Opus rate, or null to keep it.</param>
/// <param name="Pacer">What the sender's own queues saw.</param>
/// <param name="Relay">The relay signal the decision used, if any was fresh.</param>
/// <param name="Receiver">The receiver signal the decision used, if any was fresh.</param>
/// <param name="AudioFrameMs">New Opus packet length in milliseconds (see <see cref="AudioPacketization"/>), or null to keep it.</param>
public readonly record struct SendRateTick(
    SendRateDecision Decision,
    VideoSetting? Video,
    bool SuspendVideo,
    bool ResumeVideo,
    int? AudioKbps,
    MediaSendPacerSample Pacer,
    RelaySignal? Relay = null,
    ReceiverSignal? Receiver = null,
    int? AudioFrameMs = null,
    TransportSignal? Transport = null);

/// <summary>
/// Couples one sender's pacer, rate controller and picture ladder. The host calls <see cref="Tick"/> every
/// <see cref="IntervalMs"/> and applies what it returns to the real encoders; the browser client and the network
/// harness both drive the same loop.
/// </summary>
public sealed class SendRateLoop
{
    public const int IntervalMs = 250;
    /// <summary>Encoder backlog windows before this device's own speed caps the picture.</summary>
    public const int CpuStrainedAfter = 2;
    /// <summary>Calm windows before a CPU cap is lifted by one rung.</summary>
    public const int CpuRelaxAfter = 120;

    private readonly SendPathSignals _signals;
    private int _audioKbps;
    private bool _suspended;
    private int _cpuStrained, _cpuCalm;
    private double _uplinkLoss;
    private long? _lastLossReport;
    private int _restarts;
    private int _pathChanged;
    private readonly PictureStart _pictureStart;
    private int _recoveryGrants;

    public SendRateLoop(MediaSendPacer pacer, SendRateController controller, VideoRateLadder ladder, SendPathSignals? signals = null)
    {
        Pacer = pacer;
        Controller = controller;
        Ladder = ladder;
        _signals = signals ?? new SendPathSignals();
        _pictureStart = new PictureStart(controller);
        _audioKbps = controller.Options.AudioNormalKbps;
    }

    public MediaSendPacer Pacer { get; }
    public SendRateController Controller { get; }
    /// <summary>The camera's ladder. Replaced when the camera is (re)started with a new preference.</summary>
    public VideoRateLadder Ladder { get; set; }
    public SendPathSignals Signals => _signals;
    public bool VideoSuspended => _suspended;
    /// <summary>The latest allocation, or null before the first observation window.</summary>
    public SendRateDecision? LastDecision { get; private set; }
    /// <summary>The active datagram path repeats audio below the pacer; reserve that frame before allocating video.</summary>
    public bool AudioRedundancy { get; set; }
    /// <summary>Opus packet length. The host sets <see cref="AudioPacketization.MaxFrameMs"/> from what every receiver plays.</summary>
    public AudioPacketization Audio { get; } = new();

    /// <summary>The start rate of the current picture, as last placed or revised (diagnostics).</summary>
    public StartEstimate? StartedAt => _pictureStart.Estimate;

    /// <summary>
    /// A picture starts (see <see cref="PictureStart.Begin"/>): place the estimate and the ladder on what is known now,
    /// the worst receiver's reported downlink included. Returns the video setting to start the encoder on.
    /// </summary>
    public VideoSetting BeginPicture(long nowMs, StartHints hints, int audioWireKbps) =>
        _pictureStart.Begin(nowMs, hints, audioWireKbps, Ladder, _signals.ReceiversDownlink(nowMs));

    /// <summary>This device's start probe finished (possibly after the picture started).</summary>
    public void UplinkMeasured(LinkProbeResult probe) => _pictureStart.UplinkMeasured(probe.UplinkKbps, probe.UplinkAtLeast);

    /// <summary>
    /// The media path died under the sender and media moved to another (see
    /// <see cref="SendRateController.RestartAfterPathChange"/>). Applied on the next tick; safe from any thread.
    /// </summary>
    public void PathChanged() => Volatile.Write(ref _pathChanged, 1);

    /// <param name="nowMs">Monotonic time.</param>
    /// <param name="encodeBacklog">Frames queued in front of the video encoder (the CPU/thermal signal).</param>
    public SendRateTick Tick(long nowMs, int encodeBacklog = 0)
    {
        if (Interlocked.Exchange(ref _pathChanged, 0) == 1)
        {
            _lastLossReport = null;
            // Reports from the dead path (or their silence) must not be read as the new path's queue.
            _signals.Clear();
            _pictureStart.PathChanged(nowMs);
            Pacer.ResetForPathChange();
            Controller.RestartAfterPathChange(nowMs);
        }
        _pictureStart.Tick(nowMs, _signals.ReceiversDownlink(nowMs));
        var pacer = Pacer.Sample();
        var sentVideo = Math.Max(0, pacer.SentKbps - pacer.AudioKbps);
        var (relay, receiver) = _signals.Take(nowMs, sentVideo, pacer.AudioKbps, Controller.Options.ReportFreshMs);
        var transport = _signals.TakeTransport(nowMs, Controller.Options.ReportFreshMs);
        var decision = Controller.Update(new SendPathSample(nowMs, pacer.SentKbps, pacer.AudioKbps, pacer.QueueDelayMs,
            pacer.CapacityKbps, pacer.BaseLosses > 0, relay, receiver, transport,
            AudioPacketsPerSecond: (1_000 + Audio.FrameMs - 1) / Audio.FrameMs, AudioRedundancy: AudioRedundancy));
        if (transport is { } report)
            decision = decision with { VideoKbps = LimitVideoForLoss(decision.VideoKbps, report) };
        LastDecision = decision;
        Pacer.RateKbps = decision.TotalKbps;

        // A phone that cannot encode fast enough is capped on its own, whatever the network says.
        var cpuChanged = false;
        if (encodeBacklog >= 2)
        {
            _cpuCalm = 0;
            if (++_cpuStrained >= CpuStrainedAfter) { _cpuStrained = 0; cpuChanged = Ladder.ReduceForCpu(); }
        }
        else
        {
            _cpuStrained = 0;
            if (++_cpuCalm >= CpuRelaxAfter) { _cpuCalm = 0; Ladder.RelaxCpuCeiling(); }
        }

        var suspend = decision.VideoSuspended && !_suspended;
        var resume = !decision.VideoSuspended && _suspended;
        _suspended = decision.VideoSuspended;
        // The controller started the path over after an outage: so does the picture, without the old path's up-backoff.
        var restarted = Controller.Restarts != _restarts;
        _restarts = Controller.Restarts;
        VideoSetting? video = null;
        if (!_suspended && restarted)
            video = Ladder.Restart(decision.VideoKbps);
        else if (!_suspended)
        {
            if (Controller.RecoveryGrants != _recoveryGrants)
            {
                _recoveryGrants = Controller.RecoveryGrants;
                Ladder.TransientCut(nowMs);
            }
            var before = Ladder.Current.Rung;
            var fresh = Ladder.Fresh;
            // A fresh picture jumps several sizes at once: only once the receivers say they keep up (fast confirmation).
            video = Ladder.Place(decision.VideoKbps, nowMs, congested: decision.Signal != RateSignal.Normal || (fresh && !decision.ReceiversCalm));
            // A fast climb sends a keyframe of the new size into a channel that may still be warming: like the first one,
            // it is not this device's congestion while it drains.
            if (fresh && video is { } up && up.Rung.Height > before.Height) Controller.IgnoreLocalUntil(nowMs + PictureStart.LocalGraceMs);
            if ((resume || cpuChanged) && video is null) video = Ladder.Current;
        }

        int? audio = decision.AudioKbps != _audioKbps ? decision.AudioKbps : null;
        _audioKbps = decision.AudioKbps;
        var frameMs = Audio.Update(Controller.CongestionKbps, decision.VideoSuspended, nowMs);
        return new SendRateTick(decision, video, suspend, resume, audio, pacer, relay, receiver, frameMs, transport);
    }

    // A missing fragment can cost a whole picture even on a fast path. Smooth successive loss
    // reports over three seconds and limit only the encoder, leaving audio and repair capacity intact.
    private int LimitVideoForLoss(int budget, TransportSignal report)
    {
        if (_lastLossReport is not { } previous || report.ReceivedAtMs - previous > Controller.Options.ReportFreshMs)
            _uplinkLoss = 0;
        else if (report.ReceivedAtMs > previous)
            _uplinkLoss += (report.LossFraction - _uplinkLoss) * Math.Min(1, (report.ReceivedAtMs - previous) / 3000.0);
        _lastLossReport = report.ReceivedAtMs;

        // Target at most two lost ~800-byte video fragments per second. Below the 360p
        // minimum, leave further cuts to the congestion controller.
        const double lossBudgetKbps = 2 * 800 * 8 / 1000.0;
        return _uplinkLoss > 0 ? (int)Math.Min(budget, Math.Max(250, lossBudgetKbps / _uplinkLoss)) : budget;
    }
}
