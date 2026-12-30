using Wallets.Domain.Shared.Contracts.Responses;

namespace Wallets.Domain.Shared.Contracts.Requests;

[MemoryPackable]
public partial record WalletSpendingActivityRequest : RequestBase,
    ICommand<CmdResponse<WalletSpendingActivityResponse>>,
    IBoltRequest<WalletSpendingActivityRequest, CmdResponse<WalletSpendingActivityResponse>>
{
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 100;
}
