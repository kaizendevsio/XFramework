using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using IdentityServer.Domain.Shared;
using IdentityServer.Domain.Shared.Contracts;
using Communications.Api.Services;
using Communications.Domain.Shared;
using Communications.Domain.Shared.Contracts;
using Communications.Domain.Shared.Contracts.Requests.Attachments;
using Communications.Domain.Shared.Contracts.Requests.Delete;
using Communications.Domain.Shared.Contracts.Requests.Reactions;
using Communications.Domain.Shared.Contracts.Realtime;
using Communications.Domain.Shared.Contracts.Requests.Templates;
using Communications.Domain.Shared.Contracts.Requests.Threads;
using Communications.Domain.Shared.Contracts.Responses;
using Communications.Tests.Infrastructure;
using MemoryPack;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Storage.Domain.Shared.Contracts.Requests;
using Storage.Domain.Shared.Contracts.Responses;
using Storage.Integration.Drivers;
using XFramework.Core.Patterns;
using XFramework.Domain.Shared.BusinessObjects;
using XFramework.Domain.Shared.Contracts;
using XFramework.Domain.Shared.DataContext;
using XFramework.Integration.Abstractions;
using XFramework.Integration.Security;

namespace Communications.Tests.Services;

public sealed partial class ThreadServiceSecurityTests
{
    private static readonly AsyncLocal<TrustedInvocationContext?> TrustedContext = new();

    [TestCase(false, false, "Missed voice call")]
    [TestCase(false, true, "Missed video call")]
    [TestCase(true, false, "Voice call \u00b7 2:05")]
    [TestCase(true, true, "Video call \u00b7 2:05")]
    public async Task RecordCall_StoresOneOutcomeInEncryptedThread(bool connected, bool video, string expected)
    {
        var tenant = Guid.NewGuid(); var actor = Guid.NewGuid(); var thread = Guid.NewGuid();
        var member = Member(Guid.NewGuid(), thread, actor, tenant);
        var conversation = Thread(thread, tenant); conversation.EncryptionRequired = true;
        var context = new InMemoryDataContext(); context.Seed(conversation, member);
        var service = CreateService(context);
        TrustedContext.Value = new FakeTrustedServiceInvocationResolver(tenant, serviceName: XFramework.Domain.Shared.ServiceIdentity.XFrameworkServiceNames.Yap).Current;
        var end = DateTimeOffset.UtcNow;
        var request = new RecordCallRequest { CallId = Guid.NewGuid(), ThreadId = thread, CallerId = actor,
            ConnectedAt = connected ? end.AddSeconds(-125) : null, EndedAt = end, Video = video,
            Metadata = new() { RequestedTenantId = tenant } };
        var first = await service.RecordCallAsync(request);
        Assert.That(first.IsSuccess, Is.True, first.Message);
        Assert.That((await service.RecordCallAsync(request)).IsSuccess, Is.True);
        Assert.That(context.Set<Message>(), Has.Count.EqualTo(1));
        Assert.That(context.Set<Message>().Single().Text, Is.EqualTo(expected));
        Assert.That(context.Set<MessageOutboxEvent>(), Has.Count.EqualTo(1));
        Assert.That(conversation.EncryptionRequired, Is.True);
        request.Metadata = Metadata(actor, tenant);
        Assert.That((await service.RecordCallAsync(request)).IsSuccess, Is.False, "A client must never forge call history");
    }

    [TestCase(false, "Voice call (answered, did not connect)")]
    [TestCase(true, "Video call (answered, did not connect)")]
    public async Task RecordCall_VerifiedDirectPeerAcceptedButNeverConnected_IsAnsweredWithoutDuration(bool video, string expected)
    {
        var call = DirectCall();
        var request = call.Request(video: video);
        var first = await call.RecordAsync(request);
        Assert.That(first.IsSuccess, Is.True, first.Message);
        // Idempotent on the call ID: a retry, whatever it carries, never writes or rewrites a second outcome.
        request.AcceptedPeerId = null;
        Assert.That((await call.RecordAsync(request)).IsSuccess, Is.True);
        var message = call.Context.Set<Message>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.Text, Is.EqualTo(expected));
            Assert.That(message.Text, Does.Not.StartWith("Missed "), "not missed for either party");
            Assert.That(message.Text, Does.Not.Contain(" · "), "no duration for a call that never connected");
            Assert.That(message.MessageThreadMemberId, Is.EqualTo(call.CallerMember.Id));
            Assert.That(call.Context.Set<MessageOutboxEvent>(), Has.Count.EqualTo(1));
            Assert.That(call.Context.Set<MessageDelivery>(), Is.Empty);
        });
        AssertPeerUndisclosed(call);
    }

    [Test]
    public async Task RecordCall_NoAcceptance_KeepsTheMissedLabelInAVerifiedDirectThread()
    {
        var call = DirectCall();
        var request = call.Request();
        request.AcceptedPeerId = null;
        Assert.That((await call.RecordAsync(request)).IsSuccess, Is.True);
        Assert.That(call.Context.Set<Message>().Single().Text, Is.EqualTo("Missed voice call"));
        AssertPeerUndisclosed(call);
    }

    [TestCase(125, false, "Voice call · 2:05")]
    [TestCase(125, true, "Video call · 2:05")]
    [TestCase(0, false, "Voice call · 0:00")]
    [TestCase(0, true, "Video call · 0:00")]
    public async Task RecordCall_ConnectedCall_KeepsItsDurationEvenWithAnAcceptedPeer(int seconds, bool video, string expected)
    {
        var call = DirectCall();
        var request = call.Request(video: video, connectedFor: TimeSpan.FromSeconds(seconds));
        Assert.That((await call.RecordAsync(request)).IsSuccess, Is.True);
        Assert.That(call.Context.Set<Message>().Single().Text, Is.EqualTo(expected));
        AssertPeerUndisclosed(call);
    }

    [TestCase("stranger-peer")]
    [TestCase("peer-is-caller")]
    [TestCase("empty-peer")]
    [TestCase("record-pair-mismatch")]
    [TestCase("wrong-tenant-record")]
    [TestCase("other-thread-record")]
    [TestCase("disabled-record")]
    [TestCase("deleted-record")]
    [TestCase("missing-record")]
    [TestCase("duplicate-record")]
    [TestCase("extra-member")]
    [TestCase("peer-membership-disabled")]
    [TestCase("peer-membership-deleted")]
    [TestCase("caller-membership-disabled")]
    public async Task RecordCall_UnprovenDirectAcceptance_FallsBackToMissedWithoutDisclosure(string variant)
    {
        var call = DirectCall();
        var request = call.Request();
        switch (variant)
        {
            case "stranger-peer": request.AcceptedPeerId = Guid.NewGuid(); break;
            case "peer-is-caller": request.AcceptedPeerId = call.Caller; break;
            case "empty-peer": request.AcceptedPeerId = Guid.Empty; break;
            case "record-pair-mismatch":
                // The index names the caller and somebody else; the accepted peer is not on it.
                if (call.Direct.FirstCredentialId == call.Caller) call.Direct.SecondCredentialId = Guid.NewGuid();
                else call.Direct.FirstCredentialId = Guid.NewGuid();
                break;
            case "wrong-tenant-record": call.Direct.TenantId = Guid.NewGuid(); break;
            case "other-thread-record": call.Direct.MessageThreadId = Guid.NewGuid(); break;
            case "disabled-record": call.Direct.IsEnabled = false; break;
            case "deleted-record": call.Direct.IsDeleted = true; break;
            case "missing-record": call.Context.Remove(call.Direct); break;
            case "duplicate-record":
                call.Context.Seed(new MessageDirectThread { Id = Guid.NewGuid(), TenantId = call.Tenant, MessageThreadId = call.ThreadId,
                    FirstCredentialId = call.Direct.FirstCredentialId, SecondCredentialId = call.Direct.SecondCredentialId, IsEnabled = true });
                break;
            case "extra-member": call.Context.Seed(Member(Guid.NewGuid(), call.ThreadId, Guid.NewGuid(), call.Tenant)); break;
            case "peer-membership-disabled": call.PeerMember.IsEnabled = false; break;
            case "peer-membership-deleted": call.PeerMember.IsDeleted = true; break;
            case "caller-membership-disabled": call.CallerMember.IsEnabled = false; break;
        }
        var result = await call.RecordAsync(request);
        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(call.Context.Set<Message>().Single().Text, Is.EqualTo("Missed voice call"));
        Assert.That(call.Context.Set<MessageOutboxEvent>(), Has.Count.EqualTo(1));
        AssertPeerUndisclosed(call);
    }

    [TestCase(false, "Missed voice call")]
    [TestCase(true, "Voice call · 2:05")]
    public async Task RecordCall_ThreeMemberGroupWithOnlyOnePeerInvitedAndAccepting_GetsOnlyTheExistingGroupSummary(bool connected, string expected)
    {
        var call = DirectCall(directRecord: false);
        var third = Member(Guid.NewGuid(), call.ThreadId, Guid.NewGuid(), call.Tenant);
        call.Context.Seed(third);
        var request = call.Request(connectedFor: connected ? TimeSpan.FromSeconds(125) : null);
        Assert.That((await call.RecordAsync(request)).IsSuccess, Is.True);
        var message = call.Context.Set<Message>().Single();
        var outbox = call.Context.Set<MessageOutboxEvent>().Single();
        Assert.Multiple(() =>
        {
            // One thread-wide row is everyone's projection: the invited pair and the uninvolved third member alike.
            Assert.That(message.Text, Is.EqualTo(expected));
            Assert.That(message.Text, Does.Not.Contain("answered"));
            Assert.That(message.MessageThreadMemberId, Is.EqualTo(call.CallerMember.Id));
            Assert.That(outbox.EventType, Is.EqualTo(MessageRealtimeEvents.MessageCreated));
            Assert.That(outbox.ActorCredentialId, Is.EqualTo(call.Caller));
            Assert.That(outbox.PayloadJson, Does.Not.Contain(third.CredentialId.ToString()).IgnoreCase);
            Assert.That(call.Context.Set<MessageDelivery>(), Is.Empty, "no receipt is created for anyone");
        });
        AssertPeerUndisclosed(call);
    }

    [Test]
    public async Task RecordCall_DirectProofFailsOperationally_FollowsTheExistingRetryPath()
    {
        var call = DirectCall();
        var request = call.Request();
        Assert.ThrowsAsync<TimeoutException>(() => call.RecordAsync(request, new FailingDirectIndex(call.Context)));
        Assert.That(call.Context.Set<Message>(), Is.Empty, "nothing is written, so the gateway retries the same outcome");
        Assert.That(call.Context.Set<MessageOutboxEvent>(), Is.Empty);
        Assert.That((await call.RecordAsync(request)).IsSuccess, Is.True);
        Assert.That(call.Context.Set<Message>().Single().Text, Is.EqualTo("Voice call (answered, did not connect)"));
    }

    [Test]
    public void RecordCallRequest_MemoryPack_ReadsEarlierPayloadsAndRoundTripsTheAcceptedPeer()
    {
        var end = DateTimeOffset.UtcNow;
        var tenant = Guid.NewGuid();
        var legacy = new LegacyRecordCallRequest
        {
            CallId = Guid.NewGuid(), ThreadId = Guid.NewGuid(), CallerId = Guid.NewGuid(), ConnectedAt = end.AddSeconds(-5),
            EndedAt = end, Video = true, Metadata = new() { RequestedTenantId = tenant }
        };
        var earlier = MemoryPackSerializer.Deserialize<RecordCallRequest>(MemoryPackSerializer.Serialize(legacy))!;
        Assert.Multiple(() =>
        {
            Assert.That(earlier.CallId, Is.EqualTo(legacy.CallId));
            Assert.That(earlier.ThreadId, Is.EqualTo(legacy.ThreadId));
            Assert.That(earlier.CallerId, Is.EqualTo(legacy.CallerId));
            Assert.That(earlier.ConnectedAt, Is.EqualTo(legacy.ConnectedAt));
            Assert.That(earlier.EndedAt, Is.EqualTo(legacy.EndedAt));
            Assert.That(earlier.Video, Is.True);
            Assert.That(earlier.Metadata.RequestedTenantId, Is.EqualTo(tenant));
            Assert.That(earlier.AcceptedPeerId, Is.Null);
        });

        var peer = Guid.NewGuid();
        var current = new RecordCallRequest
        {
            CallId = legacy.CallId, ThreadId = legacy.ThreadId, CallerId = legacy.CallerId, EndedAt = end,
            Metadata = new() { RequestedTenantId = tenant }, AcceptedPeerId = peer
        };
        var copy = MemoryPackSerializer.Deserialize<RecordCallRequest>(MemoryPackSerializer.Serialize(current))!;
        Assert.Multiple(() =>
        {
            Assert.That(copy.AcceptedPeerId, Is.EqualTo(peer));
            Assert.That(copy.CallId, Is.EqualTo(current.CallId));
            Assert.That(copy.ConnectedAt, Is.Null);
            Assert.That(copy.EndedAt, Is.EqualTo(end));
            Assert.That(copy.Metadata.RequestedTenantId, Is.EqualTo(tenant));
        });
        current.AcceptedPeerId = null;
        Assert.That(MemoryPackSerializer.Deserialize<RecordCallRequest>(MemoryPackSerializer.Serialize(current))!.AcceptedPeerId, Is.Null);
    }

    /// <summary>The <see cref="RecordCallRequest"/> wire shape before the accepted peer was appended.</summary>
    [MemoryPackable]
    internal partial record LegacyRecordCallRequest : XFramework.Domain.Shared.Contracts.Requests.RequestBase
    {
        public Guid CallId { get; set; }
        public Guid ThreadId { get; set; }
        public Guid CallerId { get; set; }
        public DateTimeOffset? ConnectedAt { get; set; }
        public DateTimeOffset EndedAt { get; set; }
        public bool Video { get; set; }
    }

    /// <summary>A two-member conversation with its direct-thread index, as a direct call sees it.</summary>
    private sealed record CallScenario(Guid Tenant, Guid Caller, Guid Peer, Guid ThreadId, InMemoryDataContext Context,
        MessageThreadMember CallerMember, MessageThreadMember PeerMember, MessageDirectThread Direct)
    {
        public RecordCallRequest Request(bool video = false, TimeSpan? connectedFor = null)
        {
            var end = DateTimeOffset.UtcNow;
            return new RecordCallRequest
            {
                CallId = Guid.NewGuid(), ThreadId = ThreadId, CallerId = Caller, ConnectedAt = end - connectedFor, EndedAt = end,
                Video = video, AcceptedPeerId = Peer, Metadata = new() { RequestedTenantId = Tenant }
            };
        }

        public async Task<Result> RecordAsync(RecordCallRequest request, IDataContext? data = null)
        {
            var service = CreateService(data ?? Context);
            TrustedContext.Value = new FakeTrustedServiceInvocationResolver(Tenant,
                serviceName: XFramework.Domain.Shared.ServiceIdentity.XFrameworkServiceNames.Yap).Current;
            return await service.RecordCallAsync(request);
        }
    }

    private static CallScenario DirectCall(bool directRecord = true)
    {
        var tenant = Guid.NewGuid(); var caller = Guid.NewGuid(); var peer = Guid.NewGuid();
        var conversation = Thread(Guid.NewGuid(), tenant); conversation.EncryptionRequired = true;
        var callerMember = Member(Guid.NewGuid(), conversation.Id, caller, tenant);
        var peerMember = Member(Guid.NewGuid(), conversation.Id, peer, tenant);
        var ordered = caller.CompareTo(peer) <= 0;
        var direct = new MessageDirectThread
        {
            Id = Guid.NewGuid(), TenantId = tenant, MessageThreadId = conversation.Id, IsEnabled = true,
            FirstCredentialId = ordered ? caller : peer, SecondCredentialId = ordered ? peer : caller,
            CreatedAt = DateTime.UtcNow, ConcurrencyStamp = Guid.NewGuid()
        };
        var context = new InMemoryDataContext();
        context.Seed(conversation, callerMember, peerMember);
        if (directRecord) context.Seed(direct);
        return new(tenant, caller, peer, conversation.Id, context, callerMember, peerMember, direct);
    }

    /// <summary>The accepted peer may decide one fixed label, and is otherwise written nowhere.</summary>
    private static void AssertPeerUndisclosed(CallScenario call)
    {
        var message = call.Context.Set<Message>().Single();
        var outbox = string.Join('\n', call.Context.Set<MessageOutboxEvent>().Select(x => x.PayloadJson + x.ActorCredentialId + x.AggregateId));
        foreach (var format in new[] { "D", "N", "B" })
        {
            var id = call.Peer.ToString(format);
            Assert.That(message.Text, Does.Not.Contain(id).IgnoreCase);
            Assert.That(message.TemplateVariablesJson, Does.Not.Contain(id).IgnoreCase);
            Assert.That(outbox, Does.Not.Contain(id).IgnoreCase);
        }
        using var variables = JsonDocument.Parse(message.TemplateVariablesJson!);
        Assert.That(variables.RootElement.EnumerateObject().Select(x => x.Name), Is.EquivalentTo(new[] { "ConnectedAt", "EndedAt", "Video" }));
    }

    /// <summary>The direct-thread index is unreachable: an operational failure, not an answer.</summary>
    private sealed class FailingDirectIndex(IDataContext inner) : IDataContext
    {
        public IRemoteQuery<T> Query<T>() where T : class =>
            typeof(T) == typeof(MessageDirectThread) ? throw new TimeoutException("Synthetic index outage.") : inner.Query<T>();
        public void Add<T>(T entity) where T : class => inner.Add(entity);
        public void Update<T>(T entity) where T : class => inner.Update(entity);
        public void Remove<T>(T entity) where T : class => inner.Remove(entity);
        public Task<DataContextResult> SaveChangesAsync(CancellationToken ct = default) => inner.SaveChangesAsync(ct);
    }

    [Test]
    public async Task CreateThreadMessageAsync_ClientRetry_ReturnsSameMessageAndOneOutboxEvent()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var member = Member(Guid.NewGuid(), Guid.NewGuid(), actor, tenant);
        var context = new InMemoryDataContext();
        context.Seed(Thread(member.MessageThreadId, tenant), member);
        var signal = new CommunicationsOutboxSignal();
        var service = CreateService(context, signal: signal);
        var request = new CreateThreadMessageRequest { ThreadId = member.MessageThreadId, ClientMessageId = Guid.NewGuid(),
            Text = "  saved offline  ", Metadata = Metadata(actor, tenant) };
        var first = await service.CreateThreadMessageAsync(request);
        await signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1));
        var retry = await service.CreateThreadMessageAsync(request);
        Assert.That(first.IsSuccess, Is.True, first.Message);
        Assert.That(retry.IsSuccess, Is.True, retry.Message);
        Assert.That(retry.Data!.MessageId, Is.EqualTo(request.ClientMessageId));
        Assert.That(context.Set<Message>(), Has.Count.EqualTo(1));
        Assert.That(context.Set<MessageOutboxEvent>(), Has.Count.EqualTo(1));
        request.Text = "different content";
        var conflict = await service.CreateThreadMessageAsync(request);
        Assert.That(conflict.StatusCode, Is.EqualTo(409));
        member.IsEnabled = false;
        Assert.That((await service.CreateThreadMessageAsync(request)).StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task CreateThreadMessageAsync_ClientIdOwnedByAnotherMember_IsRejected()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var member = Member(Guid.NewGuid(), Guid.NewGuid(), actor, tenant);
        var existing = Message(Guid.NewGuid(), member.MessageThreadId, Guid.NewGuid(), tenant, "same text");
        var context = new InMemoryDataContext();
        context.Seed(Thread(member.MessageThreadId, tenant), member, existing);
        var service = CreateService(context);
        var result = await service.CreateThreadMessageAsync(new CreateThreadMessageRequest { ThreadId = member.MessageThreadId,
            ClientMessageId = existing.Id, Text = existing.Text, Metadata = Metadata(actor, tenant) });
        Assert.That(result.StatusCode, Is.EqualTo(409));
        Assert.That(context.Set<Message>(), Has.Count.EqualTo(1));
        Assert.That(context.Set<MessageOutboxEvent>(), Is.Empty);
    }

    [Test]
    public async Task DeleteMessageReactionAsync_MissingThreadOrMessageId_ReturnsBadRequest()
    {
        var dataContext = new InMemoryDataContext();
        var service = CreateService(dataContext);

        var result = await service.DeleteMessageReactionAsync(new DeleteMessageReactionRequest
        {
            ReactionId = Guid.NewGuid()
        });

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(400));
    }

    [Test]
    public async Task CreateDirectThreadAsync_WhenDirectThreadsDisabled_ReturnsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(PolicySetting(tenantId, "DirectThreads.Enabled", "false"));
        var service = CreateService(dataContext);

        var result = await service.CreateDirectThreadAsync(new CreateDirectThreadRequest
        {
            OtherCredentialId = Guid.NewGuid(),
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task CreateDirectThreadAsync_WhenCreated_PersistsNormalizedDirectThreadIndex()
    {
        var tenantId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var otherCredentialId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            ThreadType(typeId, tenantId),
            Credential(otherCredentialId, tenantId));
        var service = CreateService(dataContext);

        var result = await service.CreateDirectThreadAsync(new CreateDirectThreadRequest
        {
            TypeId = typeId,
            OtherCredentialId = otherCredentialId,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        var index = dataContext.Set<MessageDirectThread>().Single();
        Assert.That(index.MessageThreadId, Is.EqualTo(result.Data!.ThreadId));
        Assert.That(new[] { index.FirstCredentialId, index.SecondCredentialId }, Is.Ordered);
        Assert.That(new[] { index.FirstCredentialId, index.SecondCredentialId }, Is.EquivalentTo(new[] { callerCredentialId, otherCredentialId }));
    }

    [Test]
    public async Task CreateThreadAsync_WhenPersistenceFails_ReturnsFailureWithoutLeakingProviderMessage()
    {
        var tenantId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext
        {
            SaveChangesResult = DataContextResult.Failure("provider detail must remain internal", 503)
        };
        dataContext.Seed(
            ThreadType(typeId, tenantId),
            Credential(callerCredentialId, tenantId));
        var signal = new CommunicationsOutboxSignal();
        var service = CreateService(dataContext, signal: signal);

        var result = await service.CreateThreadAsync(new CreateThreadRequest
        {
            TypeId = typeId,
            Name = "Persistence failure",
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.StatusCode, Is.EqualTo(503));
            Assert.That(result.Message, Is.EqualTo("Error creating thread"));
            Assert.That(result.Message, Does.Not.Contain("provider detail"));
        });
        using var deadline = new CancellationTokenSource(100);
        Assert.ThrowsAsync<OperationCanceledException>(() => signal.WaitAsync(TimeSpan.FromSeconds(5), deadline.Token));
    }

    [Test]
    public async Task CreateThreadAsync_WhenInitialMembersHaveBlockRelationship_ReturnsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var blockedCredentialId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            ThreadType(typeId, tenantId),
            Credential(callerCredentialId, tenantId),
            Credential(blockedCredentialId, tenantId),
            Block(Guid.NewGuid(), callerCredentialId, blockedCredentialId, tenantId));
        var service = CreateService(dataContext);

        var result = await service.CreateThreadAsync(new CreateThreadRequest
        {
            TypeId = typeId,
            Name = "Blocked group",
            InitialMemberCredentialIds = [blockedCredentialId],
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(403));
        Assert.That(dataContext.Set<MessageThread>(), Is.Empty);
    }

    [Test]
    public async Task MarkMessagesReadAsync_WhenReadReceiptsDisabled_ReturnsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(PolicySetting(tenantId, "ReadReceipts.Enabled", "false"));
        var service = CreateService(dataContext);

        var result = await service.MarkMessagesReadAsync(new MarkMessagesReadRequest
        {
            ThreadId = Guid.NewGuid(),
            MessageIds = [Guid.NewGuid()],
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task DeleteThreadMessageAsync_WhenDeleteModeDisabled_ReturnsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            PolicySetting(tenantId, "Messages.DeleteMode", "disabled"),
            Thread(threadId, tenantId),
            Member(memberId, threadId, callerCredentialId, tenantId),
            Message(messageId, threadId, memberId, tenantId, "hello"));
        var service = CreateService(dataContext);

        var result = await service.DeleteThreadMessageAsync(new DeleteThreadMessageRequest
        {
            ThreadId = threadId,
            MessageId = messageId,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(403));
        Assert.That(dataContext.Set<Message>().Single().IsDeleted, Is.False);
    }

    [Test]
    public async Task CreateThreadMessageAsync_SpoofedSenderCredential_UsesAuthenticatedCaller()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var spoofedCredentialId = Guid.NewGuid();
        var callerMemberId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(callerMemberId, threadId, callerCredentialId, tenantId),
            Member(Guid.NewGuid(), threadId, spoofedCredentialId, tenantId));

        var service = CreateService(dataContext);
        var request = new CreateThreadMessageRequest
        {
            ThreadId = threadId,
            SenderCredentialId = spoofedCredentialId,
            Text = "spoof attempt",
            Metadata = Metadata(callerCredentialId, tenantId)
        };

        var result = await service.CreateThreadMessageAsync(request);

        Assert.That(result.IsSuccess, Is.True, result.Message);
        var message = dataContext.Set<Message>().Single();
        Assert.That(message.MessageThreadMemberId, Is.EqualTo(callerMemberId));
        Assert.That(dataContext.Set<MessageOutboxEvent>().Single().ActorCredentialId, Is.EqualTo(callerCredentialId));
    }

    [Test]
    public async Task CreateThreadMessageAsync_CrossTenantThreadId_ReturnsNotFound()
    {
        var threadTenantId = Guid.NewGuid();
        var callerTenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, threadTenantId),
            Member(Guid.NewGuid(), threadId, callerCredentialId, threadTenantId));

        var service = CreateService(dataContext);
        var request = new CreateThreadMessageRequest
        {
            ThreadId = threadId,
            SenderCredentialId = callerCredentialId,
            Text = "cross tenant attempt",
            Metadata = Metadata(callerCredentialId, callerTenantId)
        };

        var result = await service.CreateThreadMessageAsync(request);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(404));
        Assert.That(dataContext.Set<Message>(), Is.Empty);
        Assert.That(dataContext.Set<MessageOutboxEvent>(), Is.Empty);
    }

    [Test]
    public async Task AddThreadMemberAsync_ExplicitRolesWithoutAdmin_ReturnsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var actorCredentialId = Guid.NewGuid();
        var targetCredentialId = Guid.NewGuid();
        var actorMemberId = Guid.NewGuid();
        var userRoleId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Group(Guid.NewGuid(), threadId, tenantId),
            Member(actorMemberId, threadId, actorCredentialId, tenantId),
            Credential(targetCredentialId, tenantId),
            IdentityRole(userRoleId, actorCredentialId, Guid.NewGuid(), tenantId),
            ThreadRole(Guid.NewGuid(), actorMemberId, userRoleId, tenantId));

        var service = CreateService(dataContext);
        var request = new AddThreadMemberRequest
        {
            ThreadId = threadId,
            CredentialId = targetCredentialId,
            Metadata = Metadata(actorCredentialId, tenantId)
        };

        var result = await service.AddThreadMemberAsync(request);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(403));
        Assert.That(dataContext.Set<MessageThreadMember>().Any(m => m.CredentialId == targetCredentialId), Is.False);
        Assert.That(dataContext.Set<MessageOutboxEvent>(), Is.Empty);
    }

    [Test]
    public async Task AddThreadMemberAsync_AdminRole_AddsMember()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var actorCredentialId = Guid.NewGuid();
        var targetCredentialId = Guid.NewGuid();
        var actorMemberId = Guid.NewGuid();
        var adminRoleId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Group(Guid.NewGuid(), threadId, tenantId),
            Member(actorMemberId, threadId, actorCredentialId, tenantId),
            Credential(targetCredentialId, tenantId),
            IdentityRole(adminRoleId, actorCredentialId, IdentityConstants.RoleType.Admin, tenantId),
            ThreadRole(Guid.NewGuid(), actorMemberId, adminRoleId, tenantId));

        var service = CreateService(dataContext);
        var request = new AddThreadMemberRequest
        {
            ThreadId = threadId,
            CredentialId = targetCredentialId,
            Metadata = Metadata(actorCredentialId, tenantId)
        };

        var result = await service.AddThreadMemberAsync(request);

        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(dataContext.Set<MessageThreadMember>().Any(m => m.CredentialId == targetCredentialId), Is.True);
        Assert.That(dataContext.Set<MessageOutboxEvent>().Single().EventType, Is.EqualTo(MessageRealtimeEvents.ThreadMemberAdded));
    }

    [Test]
    public async Task CreateDirectThreadAsync_ExistingPair_ReturnsExistingThreadWithoutDuplicate()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var otherCredentialId = Guid.NewGuid();
        var directPair = new[] { callerCredentialId, otherCredentialId }.OrderBy(id => id).ToArray();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(Guid.NewGuid(), threadId, callerCredentialId, tenantId),
            Member(Guid.NewGuid(), threadId, otherCredentialId, tenantId),
            new MessageDirectThread
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                MessageThreadId = threadId,
                FirstCredentialId = directPair[0],
                SecondCredentialId = directPair[1],
                IsEnabled = true,
                CreatedAt = DateTime.UtcNow,
                ConcurrencyStamp = Guid.NewGuid()
            },
            Credential(callerCredentialId, tenantId),
            Credential(otherCredentialId, tenantId));

        var service = CreateService(dataContext);
        var result = await service.CreateDirectThreadAsync(new CreateDirectThreadRequest
        {
            OtherCredentialId = otherCredentialId,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.ThreadId, Is.EqualTo(threadId));
        Assert.That(dataContext.Set<MessageThread>().Count, Is.EqualTo(1));
        Assert.That(dataContext.Set<MessageOutboxEvent>(), Is.Empty);
    }

    [Test]
    public async Task GetUnreadCountsAsync_CountsOnlyUnreadMessagesFromOtherMembers()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var otherCredentialId = Guid.NewGuid();
        var callerMemberId = Guid.NewGuid();
        var otherMemberId = Guid.NewGuid();
        var readMessageId = Guid.NewGuid();
        var unreadMessageId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(callerMemberId, threadId, callerCredentialId, tenantId),
            Member(otherMemberId, threadId, otherCredentialId, tenantId),
            Message(readMessageId, threadId, otherMemberId, tenantId, "read"),
            Message(unreadMessageId, threadId, otherMemberId, tenantId, "unread"),
            Message(Guid.NewGuid(), threadId, callerMemberId, tenantId, "own"),
            Delivery(Guid.NewGuid(), callerMemberId, readMessageId, tenantId, MessageDeliveryTypes.Read),
            new MessageDeliveryType { Id = MessageDeliveryTypes.Read, TenantId = tenantId, Name = "Read", IsEnabled = true });

        var service = CreateService(dataContext);
        var result = await service.GetUnreadCountsAsync(new GetUnreadCountsRequest
        {
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.TotalUnreadCount, Is.EqualTo(1));
        Assert.That(result.Data.Threads.Single().UnreadCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CreateThreadMessageAsync_BlockedDirectThread_ReturnsForbidden()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var otherCredentialId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(Guid.NewGuid(), threadId, callerCredentialId, tenantId),
            Member(Guid.NewGuid(), threadId, otherCredentialId, tenantId),
            Block(Guid.NewGuid(), callerCredentialId, otherCredentialId, tenantId));

        var service = CreateService(dataContext);
        var result = await service.CreateThreadMessageAsync(new CreateThreadMessageRequest
        {
            ThreadId = threadId,
            Text = "blocked",
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.StatusCode, Is.EqualTo(403));
        Assert.That(dataContext.Set<Message>(), Is.Empty);
        Assert.That(dataContext.Set<MessageOutboxEvent>(), Is.Empty);
    }

    [Test]
    public async Task CreateThreadMessageAsync_WithReplyAndMentions_PersistsMetadata()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var mentionedCredentialId = Guid.NewGuid();
        var callerMemberId = Guid.NewGuid();
        var mentionedMemberId = Guid.NewGuid();
        var parentMessageId = Guid.NewGuid();

        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(callerMemberId, threadId, callerCredentialId, tenantId),
            Member(mentionedMemberId, threadId, mentionedCredentialId, tenantId),
            Message(parentMessageId, threadId, mentionedMemberId, tenantId, "parent"));

        var service = CreateService(dataContext);
        var result = await service.CreateThreadMessageAsync(new CreateThreadMessageRequest
        {
            ThreadId = threadId,
            Text = "reply",
            ParentMessageId = parentMessageId,
            MentionedCredentialIds = [mentionedCredentialId],
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        var createdMessage = dataContext.Set<Message>().Single(message => message.Id == result.Data!.MessageId);
        Assert.That(createdMessage.ParentMessageId, Is.EqualTo(parentMessageId));

        var mentions = JsonSerializer.Deserialize<List<Guid>>(createdMessage.MentionedCredentialIdsJson);
        Assert.That(mentions, Is.EquivalentTo(new[] { mentionedCredentialId }));
    }

    [Test]
    public async Task CreateThreadMessageAsync_WithTemplate_StoresRenderedTextAndTemplateAuditFields()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var callerMemberId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(callerMemberId, threadId, callerCredentialId, tenantId));
        var service = CreateService(
            dataContext,
            new TestCommunicationsTemplateService(new RenderMessageTemplateResponse
            {
                TemplateId = templateId,
                TemplateKey = "tenant.notice",
                TemplateType = MessageTemplateTypes.Tenant,
                Body = "Rendered notice",
                TemplateVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Name"] = "Ava"
                }
            }));

        var result = await service.CreateThreadMessageAsync(new CreateThreadMessageRequest
        {
            ThreadId = threadId,
            TemplateId = templateId,
            TemplateVariables = new Dictionary<string, string> { ["Name"] = "Ava" },
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        var message = dataContext.Set<Message>().Single();
        Assert.That(message.Text, Is.EqualTo("Rendered notice"));
        Assert.That(message.TemplateId, Is.EqualTo(templateId));
        Assert.That(message.TemplateKey, Is.EqualTo("tenant.notice"));
        Assert.That(message.TemplateType, Is.EqualTo(MessageTemplateTypes.Tenant));
        Assert.That(message.TemplateVariablesJson, Does.Contain("Ava"));
    }

    [Test]
    public async Task CreateMessageFileAsync_WhenValid_AddsOutboxEvent()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var storageFileId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(memberId, threadId, callerCredentialId, tenantId),
            Message(messageId, threadId, memberId, tenantId, "hello"),
            StorageFile(storageFileId, tenantId, "notes.txt", "text/plain", 4m));
        var service = CreateService(dataContext);

        var result = await service.CreateMessageFileAsync(new CreateMessageFileRequest
        {
            ThreadId = threadId,
            MessageId = messageId,
            StorageFileId = storageFileId,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(dataContext.Set<MessageFile>().Single().StorageId, Is.EqualTo(storageFileId));
        Assert.That(dataContext.Set<MessageOutboxEvent>().Single().EventType, Is.EqualTo(MessageRealtimeEvents.MessageFileAttached));
    }

    [Test]
    public async Task CreateMessageFileAsync_WhenDuplicateActiveLink_ReturnsSuccessWithoutDuplicating()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var storageFileId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(memberId, threadId, callerCredentialId, tenantId),
            Message(messageId, threadId, memberId, tenantId, "hello"),
            StorageFile(storageFileId, tenantId, "notes.txt", "text/plain", 4m),
            MessageFile(Guid.NewGuid(), messageId, storageFileId, tenantId));
        var service = CreateService(dataContext);

        var result = await service.CreateMessageFileAsync(new CreateMessageFileRequest
        {
            ThreadId = threadId,
            MessageId = messageId,
            StorageFileId = storageFileId,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(dataContext.Set<MessageFile>().Count(), Is.EqualTo(1));
        Assert.That(dataContext.Set<MessageOutboxEvent>(), Is.Empty);
    }

    [Test]
    public async Task GetMessageFilesAsync_ReturnsPaginatedAttachments()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var oldFileId = Guid.NewGuid();
        var newestFileId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(memberId, threadId, callerCredentialId, tenantId),
            Message(messageId, threadId, memberId, tenantId, "hello"),
            MessageFile(oldFileId, messageId, Guid.NewGuid(), tenantId, DateTime.UtcNow.AddMinutes(-5)),
            MessageFile(newestFileId, messageId, Guid.NewGuid(), tenantId, DateTime.UtcNow));
        var service = CreateService(dataContext);

        var result = await service.GetMessageFilesAsync(new GetMessageFilesRequest
        {
            ThreadId = threadId,
            MessageId = messageId,
            PageIndex = 0,
            PageSize = 1,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.TotalItems, Is.EqualTo(2));
        Assert.That(result.Data.PageSize, Is.EqualTo(1));
        Assert.That(result.Data.Items.Single().Id, Is.EqualTo(newestFileId));
    }

    [Test]
    public async Task DeleteMessageFileAsync_WhenSender_DetachesLinkAndAddsOutboxEvent()
    {
        var tenantId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var callerCredentialId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var dataContext = new InMemoryDataContext();
        dataContext.Seed(
            Thread(threadId, tenantId),
            Member(memberId, threadId, callerCredentialId, tenantId),
            Message(messageId, threadId, memberId, tenantId, "hello"),
            MessageFile(fileId, messageId, Guid.NewGuid(), tenantId));
        var service = CreateService(dataContext);

        var result = await service.DeleteMessageFileAsync(new DeleteMessageFileRequest
        {
            ThreadId = threadId,
            MessageId = messageId,
            FileId = fileId,
            Metadata = Metadata(callerCredentialId, tenantId)
        });

        Assert.That(result.IsSuccess, Is.True, result.Message);
        var file = dataContext.Set<MessageFile>().Single();
        Assert.That(file.IsDeleted, Is.True);
        Assert.That(file.IsEnabled, Is.False);
        Assert.That(dataContext.Set<MessageOutboxEvent>().Single().EventType, Is.EqualTo(MessageRealtimeEvents.MessageFileDetached));
    }

    [TestCase(false, false, 200)]
    [TestCase(true, false, 403)]
    [TestCase(false, true, 404)]
    public async Task GetMessageReactionsAsync_EnforcesMembershipAndMessageVisibility(bool outsider, bool hidden, int status)
    {
        var tenant = Guid.NewGuid();
        var thread = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var member = Member(Guid.NewGuid(), thread, actor, tenant);
        var message = Message(Guid.NewGuid(), thread, member.Id, tenant, "hello");
        var type = new MessageReactionType { Id = Guid.NewGuid(), TenantId = tenant, Name = "Like", Emoji = "👍", IsEnabled = true };
        var reaction = new MessageReaction
        {
            Id = Guid.NewGuid(), TenantId = tenant, MessageId = message.Id, TypeId = type.Id,
            MessageThreadMemberId = member.Id, IsEnabled = true, CreatedAt = DateTime.UtcNow
        };
        var context = new InMemoryDataContext();
        context.Seed(member, message, type, reaction);
        if (hidden)
            context.Seed(new MessageHidden { Id = Guid.NewGuid(), TenantId = tenant, MessageId = message.Id,
                MessageThreadMemberId = member.Id, IsEnabled = true });
        var service = CreateService(context);
        var result = await service.GetMessageReactionsAsync(new GetMessageReactionsRequest
        {
            ThreadId = thread, MessageId = message.Id, Metadata = Metadata(outsider ? Guid.NewGuid() : actor, tenant)
        });
        Assert.That(result.StatusCode, Is.EqualTo(status));
        if (result.IsSuccess)
        {
            var item = result.Data!.Items.Single();
            Assert.That(item.Id, Is.EqualTo(reaction.Id));
            Assert.That(item.CredentialId, Is.EqualTo(actor));
            Assert.That(item.Emoji, Is.EqualTo("👍"));
        }
    }

    [Test]
    public async Task CreateMessageReactionAsync_ForeignTenantType_IsRejectedWithoutWrite()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var member = Member(Guid.NewGuid(), Guid.NewGuid(), actor, tenant);
        var message = Message(Guid.NewGuid(), member.MessageThreadId, member.Id, tenant, "hello");
        var type = new MessageReactionType { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), IsEnabled = true };
        var context = new InMemoryDataContext();
        context.Seed(Thread(member.MessageThreadId, tenant), member, message, type);
        var service = CreateService(context);
        var result = await service.CreateMessageReactionAsync(new CreateMessageReactionRequest
        {
            ThreadId = member.MessageThreadId, MessageId = message.Id, TypeId = type.Id, Metadata = Metadata(actor, tenant)
        });
        Assert.That(result.StatusCode, Is.EqualTo(404));
        Assert.That(context.Set<MessageReaction>(), Is.Empty);
    }

    [Test]
    public async Task GetThreadMessagesAsync_ParentFilter_ReturnsOnlyRepliesAndUsesTenantDeliveryType()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var member = Member(Guid.NewGuid(), Guid.NewGuid(), actor, tenant);
        var parent = Message(Guid.NewGuid(), member.MessageThreadId, member.Id, tenant, "parent");
        var reply = Message(Guid.NewGuid(), member.MessageThreadId, member.Id, tenant, "reply");
        reply.ParentMessageId = parent.Id; reply.IsThreadReply = true;
        var deliveryType = new MessageDeliveryType { Id = Guid.NewGuid(), TenantId = tenant,
            SystemReferenceId = MessageDeliveryTypes.Delivered, Name = "Delivered", IsEnabled = true };
        var context = new InMemoryDataContext();
        context.Seed(member, parent, reply, deliveryType,
            Message(Guid.NewGuid(), member.MessageThreadId, member.Id, tenant, "unrelated"));
        var service = CreateService(context);
        var result = await service.GetThreadMessagesAsync(new GetThreadMessagesRequest
        {
            ThreadId = member.MessageThreadId, ParentMessageId = parent.Id, Metadata = Metadata(actor, tenant)
        });
        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.TotalCount, Is.EqualTo(1));
        Assert.That(result.Data.Items.Single().Id, Is.EqualTo(reply.Id));
        Assert.That(context.Set<MessageDelivery>().Single().TypeId, Is.EqualTo(deliveryType.Id));
    }

    [Test]
    public async Task CreateDirectThreadAsync_ForeignTenantType_IsRejected()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        var type = ThreadType(Guid.NewGuid(), Guid.NewGuid());
        var context = new InMemoryDataContext();
        context.Seed(type, Credential(other, tenant));
        var service = CreateService(context);
        var result = await service.CreateDirectThreadAsync(new CreateDirectThreadRequest
        {
            TypeId = type.Id, OtherCredentialId = other, Metadata = Metadata(actor, tenant)
        });
        Assert.That(result.StatusCode, Is.EqualTo(404));
        Assert.That(context.Set<MessageThread>(), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GetThreadAsync_UsesDirectIndexRatherThanMemberCount(bool direct)
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var thread = Thread(Guid.NewGuid(), tenant);
        var context = new InMemoryDataContext();
        context.Seed(thread, Member(Guid.NewGuid(), thread.Id, actor, tenant),
            Member(Guid.NewGuid(), thread.Id, Guid.NewGuid(), tenant));
        if (direct)
            context.Seed(new MessageDirectThread { Id = Guid.NewGuid(), TenantId = tenant,
                MessageThreadId = thread.Id, IsEnabled = true });
        var service = CreateService(context);
        var result = await service.GetThreadAsync(new GetThreadRequest
        {
            Id = thread.Id, Metadata = Metadata(actor, tenant)
        });
        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.Members.Count, Is.EqualTo(2));
        Assert.That(result.Data.IsDirect, Is.EqualTo(direct));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GetThreadListAsync_ReturnsCallerSpecificPeerAndNoPeerForGroups(bool secondCaller)
    {
        var tenant = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var actor = secondCaller ? second : first;
        var direct = Thread(Guid.NewGuid(), tenant);
        var group = Thread(Guid.NewGuid(), tenant);
        var context = new InMemoryDataContext();
        context.Seed(direct, group,
            Member(Guid.NewGuid(), direct.Id, actor, tenant),
            Member(Guid.NewGuid(), group.Id, actor, tenant),
            new MessageDirectThread { Id = Guid.NewGuid(), TenantId = tenant, IsEnabled = true,
                MessageThreadId = direct.Id, FirstCredentialId = first, SecondCredentialId = second });
        var result = await CreateService(context).GetThreadListAsync(new GetThreadListRequest
        {
            Metadata = Metadata(actor, tenant)
        });
        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.Items.Single(x => x.Id == direct.Id).OtherCredentialId,
            Is.EqualTo(secondCaller ? first : second));
        Assert.That(result.Data.Items.Single(x => x.Id == group.Id).OtherCredentialId, Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GetThreadListAsync_ReturnsLatestVisibleCiphertextWithSenderContext(bool pending)
    {
        var tenant = Guid.NewGuid(); var actor = Guid.NewGuid();
        var thread = Thread(Guid.NewGuid(), tenant);
        var member = Member(Guid.NewGuid(), thread.Id, actor, tenant);
        var sender = Member(Guid.NewGuid(), thread.Id, Guid.NewGuid(), tenant);
        var message = Message(Guid.NewGuid(), thread.Id, sender.Id, tenant, "Encrypted message");
        message.EncryptedEnvelope = "ciphertext-only";
        message.EncryptionSenderDeviceId = Guid.NewGuid();
        message.AcceptedSenderDirectoryRevision = 4;
        // An inline reply can still be the preview; a thread reply never is.
        message.ParentMessageId = Guid.NewGuid();
        message.PendingEncryptionMembersJson = pending ? $"[\"{member.Id}\"]" : "[]";
        var hidden = Message(Guid.NewGuid(), thread.Id, sender.Id, tenant, "hidden");
        hidden.CreatedAt = message.CreatedAt.AddMinutes(1); hidden.EncryptedEnvelope = "hidden-ciphertext";
        var otherThread = Thread(Guid.NewGuid(), tenant);
        var context = new InMemoryDataContext();
        context.Seed(thread, otherThread, member, sender, message, hidden,
            new MessageHidden { Id = Guid.NewGuid(), TenantId = tenant, IsEnabled = true,
                MessageThreadMemberId = member.Id, MessageId = hidden.Id });
        var result = await CreateService(context).GetThreadListAsync(new GetThreadListRequest { Metadata = Metadata(actor, tenant) });
        Assert.That(result.IsSuccess, Is.True, result.Message);
        Assert.That(result.Data!.Items, Has.Count.EqualTo(1), "Nonmember conversations must not appear.");
        var preview = result.Data.Items.Single().EncryptedLastMessage!;
        Assert.Multiple(() =>
        {
            Assert.That(preview.Id, Is.EqualTo(message.Id));
            Assert.That(preview.EncryptedEnvelope, Is.EqualTo(message.EncryptedEnvelope));
            Assert.That(preview.SenderCredentialId, Is.EqualTo(sender.CredentialId));
            Assert.That(preview.EncryptionSenderDeviceId, Is.EqualTo(message.EncryptionSenderDeviceId));
            Assert.That(preview.AcceptedSenderDirectoryRevision, Is.EqualTo(4));
            Assert.That(preview.ParentMessageId, Is.EqualTo(message.ParentMessageId));
            Assert.That(preview.IsThreadReply, Is.False);
            Assert.That(preview.EncryptionPending, Is.EqualTo(pending));
        });
    }

    [TestCase("member", 201)]
    [TestCase("nonmember", 403)]
    [TestCase("disabled", 403)]
    [TestCase("wrongtenant", 403)]
    public async Task CreateChatAttachmentUploadAsync_RequiresActiveMembershipAndPreservesFileDetails(string scenario, int expected)
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var thread = Thread(Guid.NewGuid(), tenant);
        var member = Member(Guid.NewGuid(), thread.Id, actor, tenant);
        if (scenario == "disabled") member.IsEnabled = false;
        if (scenario == "wrongtenant") member.TenantId = Guid.NewGuid();
        var context = new InMemoryDataContext();
        context.Seed(thread);
        if (scenario != "nonmember") context.Seed(member);
        var storage = new TestStorageServiceWrapper();
        var service = CreateService(context, storage: storage);
        var result = await service.CreateChatAttachmentUploadAsync(new CreateChatAttachmentUploadRequest
        {
            Metadata = Metadata(actor, tenant), ThreadId = thread.Id,
            FileName = "live-chat-attachment.txt", ContentType = "text/plain", TotalSizeBytes = 50, ChunkSizeBytes = 25
        });
        Assert.That(result.StatusCode, Is.EqualTo(expected), result.Message);
        Assert.That(storage.ChatUploadCalls, Is.EqualTo(expected == 201 ? 1 : 0));
        if (expected == 201)
        {
            Assert.That(storage.LastChatUpload!.FileName, Is.EqualTo("live-chat-attachment.txt"));
            Assert.That(storage.LastChatUpload.ContentType, Is.EqualTo("text/plain"));
            Assert.That(storage.LastChatUpload.ThreadId, Is.EqualTo(thread.Id));
            Assert.That(storage.LastChatUpload.ChunkSizeBytes, Is.EqualTo(25));
        }
    }

    [TestCase("visible", 200)]
    [TestCase("nonmember", 403)]
    [TestCase("deleted", 404)]
    [TestCase("hidden", 404)]
    [TestCase("deletedthread", 404)]
    [TestCase("disabledthread", 404)]
    [TestCase("unlinked", 404)]
    [TestCase("wrongtenant", 404)]
    public async Task GetChatAttachmentDownloadUrlAsync_RequiresVisibleLinkedMessage(string scenario, int expected)
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var thread = Thread(Guid.NewGuid(), tenant);
        var member = Member(Guid.NewGuid(), thread.Id, actor, tenant);
        var sender = Member(Guid.NewGuid(), thread.Id, Guid.NewGuid(), tenant);
        var message = Message(Guid.NewGuid(), thread.Id, sender.Id, tenant, "group attachment");
        var link = new MessageFile { Id = Guid.NewGuid(), TenantId = tenant, MessageId = message.Id,
            StorageId = Guid.NewGuid(), IsEnabled = true };
        if (scenario == "deleted") message.IsDeleted = true;
        if (scenario == "deletedthread") thread.IsDeleted = true;
        if (scenario == "disabledthread") thread.IsEnabled = false;
        if (scenario == "wrongtenant") link.TenantId = Guid.NewGuid();
        var context = new InMemoryDataContext();
        context.Seed(thread, sender, message);
        if (scenario != "nonmember") context.Seed(member);
        if (scenario != "unlinked") context.Seed(link);
        if (scenario == "hidden") context.Seed(new MessageHidden { Id = Guid.NewGuid(), TenantId = tenant,
            MessageId = message.Id, MessageThreadMemberId = member.Id, IsEnabled = true });
        var storage = new TestStorageServiceWrapper();
        var service = CreateService(context, storage: storage);
        var result = await service.GetChatAttachmentDownloadUrlAsync(new GetChatAttachmentDownloadUrlRequest
        {
            Metadata = Metadata(actor, tenant), ThreadId = thread.Id, MessageId = message.Id, FileId = link.Id
        });
        Assert.That(result.StatusCode, Is.EqualTo(expected), result.Message);
        Assert.That(storage.ChatDownloadCalls, Is.EqualTo(expected == 200 ? 1 : 0));
        if (expected == 200)
            Assert.That(storage.LastChatDownload!.StorageFileId, Is.EqualTo(link.StorageId));
    }

    [Test]
    public async Task CreateMessageFileAsync_StorageRejectsOwnershipOrPurpose_DoesNotLinkFile()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var thread = Thread(Guid.NewGuid(), tenant);
        var member = Member(Guid.NewGuid(), thread.Id, actor, tenant);
        var message = Message(Guid.NewGuid(), thread.Id, member.Id, tenant, "attachment");
        var context = new InMemoryDataContext();
        context.Seed(thread, member, message);
        var service = CreateService(context, storage: new TestStorageServiceWrapper { DenyChatAttachment = true });
        var result = await service.CreateMessageFileAsync(new CreateMessageFileRequest
        {
            Metadata = Metadata(actor, tenant), ThreadId = thread.Id, MessageId = message.Id, StorageFileId = Guid.NewGuid()
        });
        Assert.That(result.StatusCode, Is.EqualTo(403));
        Assert.That(context.Set<MessageFile>(), Is.Empty);
        Assert.That(context.Set<MessageOutboxEvent>(), Is.Empty);
    }

    private static ThreadService CreateService(
        IDataContext dataContext,
        ICommunicationsTemplateService? templateService = null,
        IStorageServiceWrapper? storage = null,
        CommunicationsOutboxSignal? signal = null, Microsoft.EntityFrameworkCore.DbContext? database = null,
        TestTransientRealtimePublisher? publisher = null)
    {
        TrustedContext.Value = null;
        var resolver = new CommunicationsRequestContextResolver(
            new HttpContextAccessor(),
            TestConfiguration(),
            serviceInvocationResolver: new TestTrustedInvocationContextAccessor());
        return new(
            dataContext,
            resolver,
            templateService ?? new TestCommunicationsTemplateService(),
            storage ?? new TestStorageServiceWrapper(),
            new CommunicationsPolicyService(dataContext, new MemoryCache(new MemoryCacheOptions())),
            new CommunicationsActionRateLimiter(),
            new CommunicationsModerationService(dataContext, resolver),
            publisher ?? new TestTransientRealtimePublisher(),
            new EmptyReactionSummaryReader(),
            new EmptyReplySummaryReader(),
            NullLogger<ThreadService>.Instance,
            signal ?? new CommunicationsOutboxSignal(), database, new TestEncryptionDirectoryReader(dataContext), new TestReceiptPositionReader(dataContext));
    }

    private sealed class TestReceiptPositionReader(IDataContext context) : IMessageReceiptPositionReader
    {
        public async Task<MessageReceiptPositions> ReadAsync(Guid tenant, Guid thread, Guid sender, Guid? parent,
            IReadOnlyCollection<Guid> hidden, IReadOnlyCollection<Guid> readers, Guid? readType, CancellationToken ct)
        {
            var messages = (await context.Query<Message>().Where(m => m.TenantId == tenant && m.MessageThreadId == thread
                && m.MessageThreadMemberId == sender && !m.IsDeleted && m.IsEnabled).ToListAsync(ct))
                .Where(m => !hidden.Contains(m.Id) && (parent.HasValue ? m.ParentMessageId == parent : !m.IsThreadReply))
                .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).ToList();
            var deliveries = await context.Query<MessageDelivery>().Where(d => d.TenantId == tenant && d.TypeId == readType
                && d.IsEnabled && !d.IsDeleted && readers.Contains(d.MessageThreadMemberId)).ToListAsync(ct);
            return new(messages.FirstOrDefault()?.Id, readers.Select(reader => new { Reader = reader,
                Message = messages.FirstOrDefault(m => deliveries.Any(d => d.MessageId == m.Id && d.MessageThreadMemberId == reader)) })
                .Where(x => x.Message is not null).ToDictionary(x => x.Reader, x => x.Message!.Id));
        }
    }

    private sealed class TestEncryptionDirectoryReader(IDataContext context) : IMessageEncryptionDirectoryReader
    {
        public async Task<List<MessageEncryptionDirectory>> ReadAsync(Guid tenant, IReadOnlyCollection<Guid> credentials, CancellationToken ct) =>
            (await context.Query<EncryptionAccount>().Where(x => x.TenantId == tenant && credentials.Contains(x.CredentialId)).ToListAsync(ct))
            .Select(x => new MessageEncryptionDirectory(x.CredentialId, x.DirectoryRevision, x.DevicesJson)).ToList();
    }

    private sealed class EmptyReplySummaryReader : IMessageReplySummaryReader
    {
        public Task<Dictionary<Guid, int>> ReadAsync(Guid tenantId, Guid threadId,
            IReadOnlyCollection<Guid> visibleMessageIds, IReadOnlyCollection<Guid> blockedMemberIds,
            IReadOnlyCollection<Guid> hiddenMessageIds, CancellationToken ct) => Task.FromResult(new Dictionary<Guid, int>());
    }

    private sealed class EmptyReactionSummaryReader : IMessageReactionSummaryReader
    {
        public Task<Dictionary<Guid, List<MessageReactionSummaryResponse>>> ReadAsync(
            Guid tenantId, Guid credentialId, IReadOnlyCollection<Guid> visibleMessageIds, CancellationToken ct) =>
            Task.FromResult(new Dictionary<Guid, List<MessageReactionSummaryResponse>>());
    }

    private static RequestMetadata Metadata(Guid credentialId, Guid tenantId)
    {
        TrustedContext.Value = new TrustedInvocationContext(
            new TrustedActorIdentity(
                credentialId,
                Guid.NewGuid(),
                tenantId,
                Guid.NewGuid(),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                "test-generation",
                DateTimeOffset.UtcNow.AddHours(1)),
            null,
            tenantId,
            tenantId,
            Guid.NewGuid());

        var metadata = new RequestMetadata
        {
            RequestedTenantId = tenantId,
            OperationName = "ThreadServiceSecurityTest"
        };
        return metadata;
    }

    private sealed class TestTrustedInvocationContextAccessor : ITrustedInvocationContextAccessor
    {
        public TrustedInvocationContext? Current => TrustedContext.Value;
    }

    private sealed class TestStorageServiceWrapper : IStorageServiceWrapper
    {
        public Task<QueryResponse<StorageFileResponse>> UploadOwnAvatarFile(UploadOwnAvatarFileRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<QueryResponse<StorageFileResponse>> UploadSpendingReceiptFile(UploadSpendingReceiptFileRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<QueryResponse<StorageDownloadUrlResponse>> GetSpendingReceiptDownloadUrl(GetSpendingReceiptDownloadUrlRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CmdResponse> DeleteSpendingReceiptFile(DeleteSpendingReceiptFileRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<QueryResponse<StorageFileResponse>> ClaimSpendingReceiptFile(ClaimSpendingReceiptFileRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public int ChatUploadCalls { get; private set; }
        public int ChatDownloadCalls { get; private set; }
        public bool DenyChatAttachment { get; init; }
        public CreateChatStorageUploadSessionRequest? LastChatUpload { get; private set; }
        public GetChatStorageDownloadUrlRequest? LastChatDownload { get; private set; }

        public Task<QueryResponse<StorageUploadSessionResponse>> CreateChatStorageUploadSession(CreateChatStorageUploadSessionRequest request, CancellationToken ct = default)
        {
            ChatUploadCalls++;
            LastChatUpload = request;
            return Task.FromResult(new QueryResponse<StorageUploadSessionResponse>
            {
                HttpStatusCode = HttpStatusCode.Created,
                Response = new StorageUploadSessionResponse { Id = Guid.NewGuid(), StorageFileId = Guid.NewGuid() }
            });
        }

        public Task<QueryResponse<StorageUploadPartResponse>> UploadChatStorageFilePart(UploadChatStorageFilePartRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Chat Storage operation is not used by this test fixture.");

        public Task<QueryResponse<StorageFileResponse>> CompleteChatStorageUploadSession(CompleteChatStorageUploadSessionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Chat Storage operation is not used by this test fixture.");

        public Task<CmdResponse> AbortChatStorageUploadSession(AbortChatStorageUploadSessionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Chat Storage operation is not used by this test fixture.");

        public Task<QueryResponse<StorageFileValidationResponse>> ValidateChatStorageFileReference(ValidateChatStorageFileReferenceRequest request, CancellationToken ct = default) =>
            DenyChatAttachment
                ? Task.FromResult(new QueryResponse<StorageFileValidationResponse> { HttpStatusCode = HttpStatusCode.Forbidden })
                : ValidateStorageFileReference(new ValidateStorageFileReferenceRequest { Metadata = request.Metadata, StorageFileId = request.StorageFileId, RequireAvailable = true }, ct);

        public Task<QueryResponse<StorageDownloadUrlResponse>> GetChatStorageDownloadUrl(GetChatStorageDownloadUrlRequest request, CancellationToken ct = default)
        {
            ChatDownloadCalls++;
            LastChatDownload = request;
            return Task.FromResult(new QueryResponse<StorageDownloadUrlResponse>
            {
                HttpStatusCode = HttpStatusCode.OK,
                Response = new StorageDownloadUrlResponse { StorageFileId = request.StorageFileId, Url = "https://storage.test/attachment" }
            });
        }

        public IStorageFileCrudService StorageFile { get; init; } = null!;
        public IStorageFileTypeCrudService StorageFileType { get; init; } = null!;

        public Task<byte[]> ExecuteQueryAsync(byte[] queryDescriptorBytes, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage queries are not used by these tests.");

        public Task<byte[]> ExecuteChangesAsync(byte[] saveChangesRequestBytes, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage changes are not used by these tests.");

        public IAsyncEnumerable<byte[]> ExecuteQueryStreamAsync(byte[] queryDescriptorBytes, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage query streams are not used by these tests.");

        public Task<QueryResponse<StorageUploadMetadataResponse>> EnsureStorageUploadMetadata(
            EnsureStorageUploadMetadataRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Storage upload metadata is not used by these tests.");

        public Task<QueryResponse<StorageUploadSessionResponse>> CreateStorageUploadSession(CreateStorageUploadSessionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage upload sessions are not used by these tests.");

        public Task<QueryResponse<StorageUploadPartResponse>> UploadStorageFilePart(UploadStorageFilePartRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage upload parts are not used by these tests.");

        public Task<QueryResponse<StorageUploadPartListResponse>> ListStorageUploadParts(ListStorageUploadPartsRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage upload parts are not used by these tests.");

        public Task<QueryResponse<StorageFileResponse>> CompleteStorageUploadSession(CompleteStorageUploadSessionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage upload completion is not used by these tests.");

        public Task<QueryResponse<StorageFileResponse>> ClaimStorageFile(ClaimStorageFileRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage claims are not used by these tests.");

        public Task<CmdResponse> AbortStorageUploadSession(AbortStorageUploadSessionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage upload abort is not used by these tests.");

        public Task<QueryResponse<StorageFileResponse>> GetStorageFile(GetStorageFileRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage file reads are not used by these tests.");

        public Task<QueryResponse<StorageFileListResponse>> GetStorageFiles(GetStorageFilesRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage file listing is not used by these tests.");

        public Task<QueryResponse<StorageDownloadUrlResponse>> GetStorageDownloadUrl(GetStorageDownloadUrlRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage download URLs are not used by these tests.");

        public Task<QueryResponse<StoragePublicUrlResponse>> GetStoragePublicUrl(GetStoragePublicUrlRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage public URLs are not used by these tests.");

        public Task<CmdResponse> DeleteStorageFile(DeleteStorageFileRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage deletes are not used by these tests.");

        public Task<QueryResponse<StorageFileResponse>> RestoreStorageFile(RestoreStorageFileRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage restores are not used by these tests.");

        public Task<QueryResponse<StorageRetentionCleanupResponse>> CleanupStorageRetention(CleanupStorageRetentionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Storage cleanup is not used by these tests.");

        public Task<QueryResponse<StorageFileValidationResponse>> ValidateStorageFileReference(ValidateStorageFileReferenceRequest request, CancellationToken ct = default) =>
            Task.FromResult(new QueryResponse<StorageFileValidationResponse>
            {
                HttpStatusCode = HttpStatusCode.OK,
                Response = new StorageFileValidationResponse
                {
                    StorageFileId = request.StorageFileId,
                    TenantId = request.Metadata.RequestedTenantId ?? Guid.Empty,
                    IsValid = true,
                    Status = StorageFileStatus.Available,
                    Visibility = StorageFileVisibility.Private,
                    Name = "attachment.png",
                    ContentType = "image/png",
                    ContentLengthBytes = 1024
                }
            });
    }

    private sealed class TestJwtService : IJwtService
    {
        public Task<JwtToken> GenerateToken(string username, Guid id, List<Guid> roleTypes, Guid? tenantId = null) =>
            throw new NotSupportedException();

        public Task<JwtToken> GenerateToken(List<Claim> claims) =>
            throw new NotSupportedException();

        public Task<JwtToken> Refresh(string refreshToken, string accessToken, DateTime now) =>
            throw new NotSupportedException();

        public Task<(ClaimsPrincipal, JwtSecurityToken)> DecodeJwtToken(string token)
        {
            var parts = token.Split(':', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 ||
                !Guid.TryParse(parts[0], out var tenantId) ||
                !Guid.TryParse(parts[1], out var credentialId))
            {
                throw new InvalidOperationException("Invalid test token");
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("tenant_id", tenantId.ToString("D")),
                    new Claim("credential_id", credentialId.ToString("D")),
                    new Claim(ClaimTypes.Name, credentialId.ToString("D"))
                ],
                "TestJwt"));

            return Task.FromResult((principal, new JwtSecurityToken()));
        }

        public Task<(ClaimsPrincipal, JwtSecurityToken)> DecodeExpiredToken(string token) =>
            DecodeJwtToken(token);
    }

    private static IConfiguration TestConfiguration() =>
        new ConfigurationBuilder()
            .Build();

    private static RegistryConfiguration PolicySetting(Guid tenantId, string key, string value) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        Key = key,
        Value = value,
        Unit = "policy",
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageThread Thread(Guid id, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        TypeId = Guid.NewGuid(),
        Name = "Thread",
        Description = string.Empty,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageThreadMemberGroup Group(Guid id, Guid threadId, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageThreadId = threadId,
        Alias = "Default",
        Emoji = string.Empty,
        Description = string.Empty,
        Status = 1,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageThreadMember Member(Guid id, Guid threadId, Guid credentialId, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageThreadId = threadId,
        CredentialId = credentialId,
        GroupId = Guid.NewGuid(),
        Alias = string.Empty,
        Emoji = string.Empty,
        Description = string.Empty,
        Status = 1,
        Role = MessageThreadMemberRoles.Member,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static Message Message(Guid id, Guid threadId, Guid memberId, Guid tenantId, string text) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageThreadId = threadId,
        MessageThreadMemberId = memberId,
        Text = text,
        MentionedCredentialIdsJson = "[]",
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageDelivery Delivery(Guid id, Guid memberId, Guid messageId, Guid tenantId, Guid typeId) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageThreadMemberId = memberId,
        MessageId = messageId,
        TypeId = typeId,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageThreadType ThreadType(Guid id, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageTypeId = MessageTypes.Chat,
        Name = "Chat",
        SystemReferenceId = MessageTypes.Chat,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageFile MessageFile(
        Guid id,
        Guid messageId,
        Guid storageFileId,
        Guid tenantId,
        DateTime? createdAt = null) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageId = messageId,
        StorageId = storageFileId,
        IsEnabled = true,
        CreatedAt = createdAt ?? DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static StorageFile StorageFile(
        Guid id,
        Guid tenantId,
        string name,
        string contentType,
        decimal fileSizeKilobytes) => new()
    {
        Id = id,
        TenantId = tenantId,
        Name = name,
        ContentType = contentType,
        FileSize = fileSizeKilobytes,
        ContentPath = name,
        TypeId = Guid.NewGuid(),
        Identifier = Guid.NewGuid(),
        StorageFileIdentifierId = Guid.NewGuid(),
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageBlock Block(Guid id, Guid blockerCredentialId, Guid blockedCredentialId, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        BlockerCredentialId = blockerCredentialId,
        BlockedCredentialId = blockedCredentialId,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static IdentityCredential Credential(Guid id, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        UserName = $"user-{id:N}",
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static IdentityRole IdentityRole(Guid id, Guid credentialId, Guid roleTypeId, Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        CredentialId = credentialId,
        TypeId = roleTypeId,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private static MessageThreadMemberRole ThreadRole(
        Guid id,
        Guid memberId,
        Guid roleId,
        Guid tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
        MessageThreadMemberId = memberId,
        RoleId = roleId,
        IsEnabled = true,
        CreatedAt = DateTime.UtcNow,
        ConcurrencyStamp = Guid.NewGuid()
    };

    private sealed class TestCommunicationsTemplateService(
        RenderMessageTemplateResponse? renderResponse = null) : ICommunicationsTemplateService
    {
        public Task<Result<GetMessageTemplatesResponse>> GetTemplatesAsync(
            GetMessageTemplatesRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result<GetMessageTemplatesResponse>.Failure("Template service is not configured for this test.", 501));

        public Task<Result<MessageTemplateResponse>> GetTemplateAsync(
            GetMessageTemplateRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result<MessageTemplateResponse>.Failure("Template service is not configured for this test.", 501));

        public Task<Result<MessageTemplateResponse>> CreateTemplateAsync(
            CreateMessageTemplateRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result<MessageTemplateResponse>.Failure("Template service is not configured for this test.", 501));

        public Task<Result<MessageTemplateResponse>> UpdateTemplateAsync(
            UpdateMessageTemplateRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result<MessageTemplateResponse>.Failure("Template service is not configured for this test.", 501));

        public Task<Result<CmdResponse>> DeleteTemplateAsync(
            DeleteMessageTemplateRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result<CmdResponse>.Failure("Template service is not configured for this test.", 501));

        public Task<Result<MessageTemplateResponse>> CloneTemplateAsync(
            CloneMessageTemplateRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Result<MessageTemplateResponse>.Failure("Template service is not configured for this test.", 501));

        public Task<Result<RenderMessageTemplateResponse>> RenderTemplateAsync(
            RenderMessageTemplateRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(renderResponse is null
                ? Result<RenderMessageTemplateResponse>.Failure("Template service is not configured for this test.", 501)
                : Result<RenderMessageTemplateResponse>.Success(renderResponse));
    }

    private sealed class TestTransientRealtimePublisher : ICommunicationsTransientRealtimePublisher
    {
        public List<CommunicationsTypingState> Typing { get; } = [];
        public Task PublishTypingAsync(CommunicationsTypingState state, CancellationToken ct = default) { Typing.Add(state); return Task.CompletedTask; }

        public Task PublishPresenceAsync(CommunicationsPresenceState state, CancellationToken ct = default) => Task.CompletedTask;
    }
}
