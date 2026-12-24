using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class VoucherTests(ApiFixture fixture)
{
    [Fact]
    public async Task Parallel_orders_cannot_use_a_voucher_too_often()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        // Different tours, so that only the voucher keeps the orders apart
        var tours = new List<TestTour>();
        for (var i = 0; i < 10; i++) tours.Add(await fixture.CreateTourAsync(companyId));
        var code = await CreateVoucherAsync(quantity: 3);

        var results = await Task.WhenAll(tours.Select(x => OrderAsync(client, x, code)));

        Assert.Equal(3, results.Count(x => x == HttpStatusCode.Created));
        Assert.Equal(7, results.Count(x => x == HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Cancelled_order_gives_its_use_back()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var code = await CreateVoucherAsync(quantity: 1);
        var orderId = await client.PlaceOrderAsync(tour, voucherCode: code);

        Assert.Equal(HttpStatusCode.BadRequest, await OrderAsync(client, tour, code));
        using var cancelled = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);

        Assert.Equal(HttpStatusCode.Created, await OrderAsync(client, tour, code));
    }

    [Fact]
    public async Task Unusable_voucher_is_an_error_and_a_blank_one_is_not()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var expired = await CreateVoucherAsync(quantity: 5);
        await fixture.ExecuteDbAsync(db => db.Voucher.Where(x => x.Code == expired)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiryDate, fixture.Clock.VietnamNow.AddMinutes(-1))));
        var deleted = await CreateVoucherAsync(quantity: 5);
        await fixture.ExecuteDbAsync(db => db.Voucher.Where(x => x.Code == deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));

        foreach (var code in new[] { "UNKNOWN", expired, deleted })
        {
            Assert.Equal(HttpStatusCode.BadRequest, await OrderAsync(client, tour, code));
        }

        Assert.Equal(HttpStatusCode.Created, await OrderAsync(client, tour, " "));
    }

    [Fact]
    public async Task Discount_is_never_more_than_the_price()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var code = await CreateVoucherAsync(quantity: 1, maxDiscount: 1_000_000);

        var order = await fixture.GetBookingAsync(await client.PlaceOrderAsync(tour, voucherCode: code));

        Assert.Equal(100_000, order.DiscountAmount);
        Assert.Equal(0, order.NetCost());
    }

    private Task<string> CreateVoucherAsync(int quantity, decimal maxDiscount = 10_000) => fixture.ExecuteDbAsync(async db =>
    {
        var voucher = new Voucher(maxDiscount, 0, fixture.Clock.VietnamNow.AddDays(10), quantity, "Test", fixture.Clock.GetUtcNow());
        db.Voucher.Add(voucher);
        await db.SaveChangesAsync();
        return voucher.Code;
    });

    private static async Task<HttpStatusCode> OrderAsync(HttpClient client, TestTour tour, string code)
    {
        using var response = await client.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour, 1, code));
        return response.StatusCode;
    }
}
