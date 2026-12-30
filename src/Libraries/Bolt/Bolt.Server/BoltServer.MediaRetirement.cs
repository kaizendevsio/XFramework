using System.Buffers;
using Bolt.Protocol;

namespace Bolt.Server;

public sealed partial class BoltServer
{
    // Codec/geometry changes use a fresh stream ID: clients intentionally ignore
    // duplicate MediaConfig IDs. This frees the participant's single media slot.
    private async Task RetireOwnedMediaStreamAsync(BoltHubConnection sender, Guid callId, Guid streamId, CancellationToken ct)
    {
        if (!_activeCalls.TryGetValue(callId, out var call)) return;
        await call.GroupGate.WaitAsync(ct);
        try
        {
            IReadOnlyList<BoltHubConnection> recipients;
            lock (call.SyncRoot)
            {
                if (!_activeCalls.TryGetValue(callId, out var current) || !ReferenceEquals(current, call) ||
                    !IsCallMediaActive(call) || !IsCallParticipant(call, sender) ||
                    !_activeMediaStreams.TryGetValue(streamId, out var route) || route.CallId != callId ||
                    route.Sender.StreamId != sender.StreamId ||
                    !_activeMediaStreams.TryRemove(new KeyValuePair<Guid, MediaStreamRoute>(streamId, route))) return;
                ReleaseQuota(_activeMediaStreamsByPrincipal, sender.QuotaKey);
                RemoveMediaStream(call, streamId);
                recipients = GetParticipantSnapshot(call);
                foreach (var recipient in recipients) recipient.MediaQueue?.ForgetStream(streamId);
            }
            var writer = new ArrayBufferWriter<byte>();
            BoltCodec.WriteCallSignal(writer, callId, SignalType.StreamEnded, streamId.ToByteArray());
            foreach (var recipient in recipients)
            {
                if (recipient.StreamId == sender.StreamId || !recipient.IsAlive || !IsCallParticipant(call, recipient)) continue;
                try { await recipient.SendAsync(writer.WrittenMemory, ct); }
                catch (Exception) when (call.HostManagedGroup && !ct.IsCancellationRequested)
                {
                    // A receiver missing the retirement cannot retain a stale tile.
                    await RemoveGroupParticipantCoreAsync(call, recipient, ct, BoltGroupDepartureReason.Disconnected);
                }
            }
        }
        finally { call.GroupGate.Release(); }
    }
}
