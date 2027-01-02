using System.Net;
using System.Net.Http.Json;
using Wallets.Domain.Shared.Contracts;
using Wallets.Domain.Shared.Contracts.Requests;
using Wallets.Domain.Shared.Contracts.Responses;

namespace Wallets.IntegrationTests.Tests;

[TestFixture]
[NonParallelizable]
public sealed class SpendingActivityTests : WalletsTestBase
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Wrapper_Activity_IsOwnerScoped_EvenForAdmins_AndKeepsNotes(bool admin)
    {
        var owner = await SeedCredential();
        var other = await SeedCredential();
        var wallet = await SeedWallet(owner.Id, 0m);
        var otherWallet = await SeedWallet(other.Id, 0m);
        using (WalletsTestFixture.PushActor(owner.Id))
        {
            foreach (var amount in new[] { 15m, 25m })
            {
                var added = await WalletsTestFixture.ServiceWrapper.IncrementWallet(new()
                {
                    CredentialId = owner.Id, WalletId = wallet.Id, Amount = amount,
                    Remarks = "Spending | Salary | Test income", IdempotencyKey = Guid.NewGuid().ToString(), Metadata = CreateMetadata()
                });
                added.IsSuccess.Should().BeTrue(added.Message);
            }
            var foreign = await WalletsTestFixture.ServiceWrapper.IncrementWallet(new()
            {
                CredentialId = other.Id, WalletId = otherWallet.Id, Amount = 999m,
                Remarks = "Private other-owner note", IdempotencyKey = Guid.NewGuid().ToString(), Metadata = CreateMetadata()
            });
            foreign.IsSuccess.Should().BeTrue(foreign.Message);
        }
        using var actor = admin ? WalletsTestFixture.PushActor(owner.Id) :
            WalletsTestFixture.PushActor(owner.Id, [WalletAuthorizationCapabilities.View]);
        var first = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(Request() with { PageSize = 1 });
        var second = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(Request() with { Page = 2, PageSize = 1 });
        first.IsSuccess.Should().BeTrue(first.Message);
        second.IsSuccess.Should().BeTrue(second.Message);
        first.Response!.HasMore.Should().BeTrue();
        second.Response!.HasMore.Should().BeFalse();
        var items = first.Response.Items.Concat(second.Response.Items).ToList();
        items.Select(x => x.Id).Should().OnlyHaveUniqueItems();
        items.Should().OnlyContain(x => x.WalletId == wallet.Id && x.Note == "Spending | Salary | Test income");
        items.Select(x => x.Amount).Should().BeEquivalentTo([15m, 25m]);
    }

    [Test]
    public async Task Wrapper_Activity_RejectsTenantSpoofing()
    {
        using var actor = WalletsTestFixture.PushActor(Guid.NewGuid());
        var request = Request();
        request.Metadata.RequestedTenantId = Guid.NewGuid();
        var result = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(request);
        result.IsSuccess.Should().BeFalse();
        result.HttpStatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Http_Activity_RequiresWalletViewCapability(bool allowed)
    {
        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-No-Role", "true");
        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-Capabilities", allowed ? WalletAuthorizationCapabilities.View : "unrelated:view");
        var response = await HttpClient.PostAsJsonAsync("/api/wallets/spending/activity", Request());
        response.StatusCode.Should().Be(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
        if (allowed)
            (await response.Content.ReadFromJsonAsync<WalletSpendingActivityResponse>())!.Items.Should().BeEmpty();
    }

    [Test]
    public async Task Wrapper_Activity_RejectsUnboundedPeriodsAndInvalidPages()
    {
        var request = Request();
        var period = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(request with { To = request.From.AddDays(33) });
        var page = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(request with { Page = 0 });
        period.IsSuccess.Should().BeFalse();
        page.IsSuccess.Should().BeFalse();
    }

    private static WalletSpendingActivityRequest Request() => new()
    {
        From = DateTime.UtcNow.Date.AddDays(-1), To = DateTime.UtcNow.Date.AddDays(1), Metadata = CreateMetadata()
    };
}
