using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class NotFoundTests(ApiFixture fixture)
{
    [Fact]
    public async Task Changing_something_unknown_gives_404_and_changes_nothing()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var id = Guid.NewGuid();
        var voucher = new { maxDiscountAmount = 1, percent = 0.1, expiryDate = fixture.Clock.VietnamToday.AddDays(5), quantity = 1 };
        var before = await fixture.GetDatabaseStateAsync();

        foreach (var (method, url, body) in new (string, string, object)[]
                 {
                     ("PUT", "/api/system", new { id, settingValue = 5 }),
                     ("PUT", $"/api/voucher/{id}", voucher),
                     ("PUT", $"/api/payment/{id}", new { }),
                     ("POST", $"/api/wallet/external-transaction/{id}/accept", new { }),
                     ("POST", $"/api/wallet/external-transaction/{id}/reject", new { remark = "x" })
                 })
        {
            using var response = await admin.SendJsonAsync(method, url, body);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {url}: {response.StatusCode}");
        }

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Fact]
    public async Task Payment_of_someone_else_looks_unknown()
    {
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var link = await fixture.AddPendingPaymentAsync(await owner.PlaceOrderAsync(tour));

        using var refused = await stranger.SendJsonAsync("PUT", $"/api/payment/{link}");
        using var accepted = await owner.SendJsonAsync("PUT", $"/api/payment/{link}");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NoContent), (refused.StatusCode, accepted.StatusCode));
    }

    [Fact]
    public async Task Cancel_fee_is_not_called_a_refund()
    {
        using var client = fixture.CreateClient();

        using var response = await client.GetAsync("/api/system");

        var labels = (await response.ReadJsonAsync()).EnumerateArray().Select(x => x.GetProperty("settingKey").GetString()).ToList();
        Assert.Contains("Phần trăm phí hủy khách phải chịu", labels);
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }
}
