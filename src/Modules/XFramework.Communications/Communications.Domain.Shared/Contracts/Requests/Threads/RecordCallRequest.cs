namespace Communications.Domain.Shared.Contracts.Requests.Threads;

/// <summary>Server-observed call metadata only; never audio or message plaintext.</summary>
[MemoryPackable]
public partial record RecordCallRequest : RequestBase, ICommand<CmdResponse>, IBoltRequest<RecordCallRequest, CmdResponse>
{
    public Guid CallId { get; set; }
    public Guid ThreadId { get; set; }
    public Guid CallerId { get; set; }
    public DateTimeOffset? ConnectedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public bool Video { get; set; }

    /// <summary>
    /// The sole invited peer whose authenticated acceptance the trusted gateway itself observed.
    /// Appended last so earlier payloads still read (as null). Never shown or stored by itself.
    /// </summary>
    public Guid? AcceptedPeerId { get; set; }
}
