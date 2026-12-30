using FluentValidation;

namespace Wallets.Api.Features.Wallets.SpendingActivity;

public sealed class WalletSpendingActivityValidator : AbstractValidator<WalletSpendingActivityRequest>
{
    public WalletSpendingActivityValidator()
    {
        RuleFor(x => x.From).NotEmpty().Must(x => x.Kind == DateTimeKind.Utc);
        RuleFor(x => x.To).NotEmpty().Must(x => x.Kind == DateTimeKind.Utc);
        RuleFor(x => x).Must(x => x.To > x.From && x.To - x.From <= TimeSpan.FromDays(32))
            .WithMessage("Choose a UTC reporting period of up to 32 days.");
        RuleFor(x => x.Page).InclusiveBetween(1, 100);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}
