using System.Globalization;
using System.Net;
using System.Text;
using Api.IntegrationTests.Infrastructure;
using Application.Common;
using Application.Contracts.Job;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.Enum;
using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

/// <summary>
/// The tests share the database, so whatever looks at the whole platform happens in a year of its own: 2016 here. All
/// other tests are in 2018 or later.
/// </summary>
[Collection(ApiCollection.Name)]
public class ReportTests(ApiFixture fixture)
{
    private static readonly string[] Sums =
        ["received", "discounts", "refunded", "cancellationFees", "commission", "paidOut", "unsettled"];

    private static readonly string[] Endpoints =
    [
        "/api/tour/admin/analys", "/api/tour/operator/analys", "/api/report/admin", "/api/report/admin/export",
        "/api/report/operator", "/api/report/operator/export"
    ];

    [Fact]
    public async Task Summary_and_file_agree_with_the_settlements_and_the_wallets()
    {
        var (first, second) = (await fixture.CreateCompanyAsync(), await fixture.CreateCompanyAsync());
        using var firstOwner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, first)).Client;
        using var secondOwner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, second)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var (customer, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);

        TestTour ended = null!, summer = null!, soon = null!, closed = null!;
        await AtAsync(4, 10, async () =>
        {
            ended = await CreateTourAsync(first, 5, 5);
            summer = await CreateTourAsync(first, 6, 20);
            soon = await CreateTourAsync(second, 5, 20);
            closed = await CreateTourAsync(second, 7, 20);
            await fixture.FundAsync(customer.Id, 300_000);
        });

        Guid keptUntilJune = default, feeInMay = default;
        await AtAsync(4, 20, async () => feeInMay = await fixture.CreatePaidOrderAsync(client, summer));
        await AtAsync(4, 30, () => fixture.CreatePaidOrderAsync(client, ended), "23:59:59");
        await AtAsync(5, 1, async () => keptUntilJune = await fixture.CreatePaidOrderAsync(client, summer, 2), "00:00:00");
        await AtAsync(5, 2, async () =>
        {
            var order = await client.PlaceOrderAsync(soon, voucherCode: await CreateVoucherAsync(0.3));
            using var response = await client.SendJsonAsync("POST", "/api/payment", new
            {
                bookingId = order, method = 0, responseUrl = new { returnUrl = "https://a.test", cancelUrl = "https://a.test" }
            }, OtpTestExtensions.OtpHeader(await fixture.CreateOtpAsync(customer.Id)));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });
        await AtAsync(5, 3, async () =>
        {
            using var free = await client.CheckoutAsync(await client.PlaceOrderAsync(soon, voucherCode: await CreateVoucherAsync(1)));
            Assert.Equal(HttpStatusCode.OK, free.StatusCode);
        });
        await AtAsync(5, 4, async () => await CancelAsync(await fixture.CreatePaidOrderAsync(client, summer)));
        await AtAsync(5, 6, () => CancelAsync(feeInMay));
        Guid nothingBack = default;
        await AtAsync(5, 7, async () => nothingBack = await fixture.CreatePaidOrderAsync(client, soon));
        await AtAsync(5, 8, async () =>
        {
            // None of this is income: a transfer after the cancellation, a second one, a withdrawal and an open order
            var late = await client.PlaceOrderAsync(summer);
            await CancelAsync(late);
            await fixture.PayAsync(late);
            await fixture.PayAsync(keptUntilJune);
            await fixture.ExecuteInTransactionAsync(async db =>
                (await db.Users.Include(x => x.Wallet).SingleAsync(x => x.Id == customer.Id)).Wallet.Withdraw(5_000));
            await client.PlaceOrderAsync(summer);
        });
        await AtAsync(5, 9, () => fixture.CreatePaidOrderAsync(client, closed));
        await AtAsync(5, 10, SettleAsync);
        await AtAsync(5, 18, () => CancelAsync(nothingBack));
        await AtAsync(5, 25, SettleAsync);
        await AtAsync(5, 31, () => fixture.CreatePaidOrderAsync(client, summer), "23:59:59");
        await AtAsync(6, 1, () => fixture.CreatePaidOrderAsync(client, summer), "00:00:00");
        await AtAsync(6, 2, () => CancelAsync(keptUntilJune));
        await AtAsync(6, 3, async () =>
        {
            using var response = await admin.DeleteAsync($"/api/company/{second}");
            Assert.True(response.IsSuccessStatusCode);
        });

        // received, discounts, refunded, fees, commission, paid out, unsettled
        await AssertMonthAsync(4, [200_000, 0, 0, 0, 0, 0, 200_000], [0, 0, 0, 0, 0, 0, 0]);
        await AssertMonthAsync(5, [400_000, 0, 170_000, 30_000, 10_000, 90_000, 300_000],
            [270_000, 130_000, 0, 100_000, 7_000, 63_000, 100_000]);
        await AssertMonthAsync(6, [100_000, 0, 140_000, 60_000, 0, 0, 200_000], [0, 0, 100_000, 0, 0, 0, 0]);
        await money.AssertBalancedAsync(fixture);

        async Task AssertMonthAsync(int month, decimal[] ofFirst, decimal[] ofSecond)
        {
            var from = new DateOnly(2016, month, 1);
            var period = $"from={from:yyyy-MM-dd}&to={from.AddMonths(1).AddDays(-1):yyyy-MM-dd}";
            var total = ofFirst.Zip(ofSecond, (x, y) => x + y).ToArray();

            await AssertReportAsync(firstOwner, "operator", period, ofFirst);
            await AssertReportAsync(secondOwner, "operator", period, ofSecond);
            await AssertReportAsync(admin, "admin", $"{period}&companyId={first}", ofFirst);
            await AssertReportAsync(admin, "admin", $"{period}&companyId={second}", ofSecond);
            await AssertReportAsync(admin, "admin", period, total);
            await AssertReconciledAsync(from, total);

            // What is held at the end is explained by what was held before and what moved in between
            var previous = $"from={from.AddMonths(-1):yyyy-MM-dd}&to={from.AddDays(-1):yyyy-MM-dd}";
            var before = (await GetSumsAsync(admin, "/api/report/admin?" + previous))[6];
            Assert.Equal(total[6], before + total[0] - total[2] - total[3] - total[4] - total[5]);
        }

        async Task CancelAsync(Guid orderId)
        {
            using var response = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        async Task<TestTour> CreateTourAsync(Guid companyId, int month, int day) => await fixture.CreateTourAsync(companyId,
            (new DateTime(2016, month, day) - fixture.Clock.VietnamToday).Days);
    }

    [Theory]
    [InlineData("", "2017-02-01", "2017-02-28")]
    [InlineData("from=2017-01-10", "2017-01-10", "2017-01-31")]
    [InlineData("to=2017-03-05", "2017-03-01", "2017-03-05")]
    [InlineData("from=2016-12-31&to=2017-12-31", "2016-12-31", "2017-12-31")]
    public async Task Missing_days_are_completed_to_a_month(string query, string from, string to)
    {
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync())).Client;
        using var _ = fixture.Clock.StopAt(new DateTime(2017, 2, 28, 23, 59, 59));

        using var summary = await owner.GetAsync("/api/report/operator?" + query);
        var data = (await summary.ReadJsonAsync()).GetProperty("data");
        Assert.Equal((from, to), (data.GetProperty("from").GetString(), data.GetProperty("to").GetString()));

        using var file = await owner.GetAsync("/api/report/operator/export?" + query);
        Assert.Equal($"bao-cao-{from}_{to}.csv", file.Content.Headers.ContentDisposition!.FileName);
    }

    [Theory]
    [InlineData("from=2020-02-02&to=2020-02-01")]
    [InlineData("from=2020-01-01&to=2021-01-01")]
    [InlineData("from=0001-01-01")]
    [InlineData("to=9999-12-31")]
    [InlineData("from=2020-02-30")]
    [InlineData("to=x")]
    public async Task Wrong_period_is_a_bad_request(string query)
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN, await fixture.CreateCompanyAsync())).Client;

        foreach (var url in Endpoints)
        {
            using var response = await admin.GetAsync($"{url}?{query}");
            Assert.Equal((url, HttpStatusCode.BadRequest), (url, response.StatusCode));
        }
    }

    [Fact]
    public async Task Only_staff_reads_reports_and_only_admins_those_of_the_platform()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var anonymous = fixture.CreateClient();
        await AssertStatusAsync(anonymous, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        foreach (var (role, platform, own) in new[]
                 {
                     (ApplicationRole.TOURIST, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
                     (ApplicationRole.MANAGER, HttpStatusCode.Forbidden, HttpStatusCode.OK),
                     (ApplicationRole.OPERATOR, HttpStatusCode.Forbidden, HttpStatusCode.OK),
                     (ApplicationRole.ADMIN, HttpStatusCode.OK, HttpStatusCode.OK)
                 })
        {
            using var client = (await fixture.CreateLoggedInUserAsync(role, companyId)).Client;
            await AssertStatusAsync(client, platform, own);
        }

        using var withoutCompany = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR)).Client;
        await AssertStatusAsync(withoutCompany, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        foreach (var url in new[] { "/api/report/admin", "/api/report/admin/export" })
        {
            using var unknown = await admin.GetAsync($"{url}?companyId={Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        static async Task AssertStatusAsync(HttpClient client, HttpStatusCode platform, HttpStatusCode own)
        {
            foreach (var url in Endpoints)
            {
                using var response = await client.GetAsync(url);
                Assert.Equal((url, url.Contains("admin") ? platform : own), (url, response.StatusCode));
            }
        }
    }

    [Fact]
    public async Task Other_companies_are_never_visible()
    {
        var (own, foreign) = (await fixture.CreateCompanyAsync(), await fixture.CreateCompanyAsync());
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var ownOrder = await fixture.CreatePaidOrderAsync(client, await fixture.CreateTourAsync(own));
        var foreignOrder = await fixture.CreatePaidOrderAsync(client, await fixture.CreateTourAsync(foreign), 5);

        foreach (var role in new[] { ApplicationRole.OPERATOR, ApplicationRole.MANAGER })
        {
            using var reader = (await fixture.CreateLoggedInUserAsync(role, own)).Client;
            // The parameter is only for admins
            var query = $"?companyId={foreign}&wholePlatform=true";

            Assert.Equal([100_000, 0, 0, 0, 0, 0, 100_000], await GetSumsAsync(reader, "/api/report/operator" + query));
            var file = await reader.GetStringAsync("/api/report/operator/export" + query);
            Assert.Contains((await fixture.GetBookingAsync(ownOrder)).Code, file);
            Assert.DoesNotContain((await fixture.GetBookingAsync(foreignOrder)).Code, file);
        }
    }

    [Fact]
    public async Task File_opens_in_a_spreadsheet_without_running_anything()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(companyId, price: 1_234_567);
        const string title = "=HYPERLINK(\"https://a.test\"),\r\nĐà Nẵng";
        await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Id == tour.TourId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Title, title)));
        await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Id == companyId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "@Công ty")));
        Guid orderId;
        using (fixture.Clock.StopAt(new DateTime(2025, 3, 31, 23, 30, 0)))
        {
            var schedule = fixture.Clock.VietnamToday.AddDays(10);
            await fixture.MoveScheduleAsync(tour, schedule, schedule.AddDays(1));
            orderId = await fixture.CreatePaidOrderAsync(client, tour);
        }

        using var response = await owner.GetAsync("/api/report/operator/export?from=2025-03-31&to=2025-03-31");
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("attachment; filename=bao-cao-2025-03-31_2025-03-31.csv", response.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes[3..]);
        Assert.EndsWith("\r\n", text);
        Assert.Contains("\"'=HYPERLINK(\"\"https://a.test\"\"),\r\nĐà Nẵng\",'@Công ty,", text);
        foreach (var secret in new[] { "Guest", "0912345678", "guest@example.test" }) Assert.DoesNotContain(secret, text);

        var rows = ParseCsv(text);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Mã đơn", rows[0][0]);
        Assert.Equal(
        [
            (await fixture.GetBookingAsync(orderId)).Code, "'" + title, "'@Công ty", "2025-04-10", "2025-04-11",
            "2025-03-31 23:30:00", "2025-03-31 23:30:00", "", "", "Đã thanh toán", "1234567", "0", "0", "0", "0", "0", "1234567"
        ], rows[1]);
    }

    [Fact]
    public async Task Period_without_bookings_has_zeros_and_only_a_header()
    {
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync())).Client;

        Assert.All(await GetSumsAsync(owner, "/api/report/operator"), x => Assert.Equal(0, x));
        using var file = await owner.GetAsync("/api/report/operator/export");
        var bytes = await file.Content.ReadAsByteArrayAsync();

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(17, Assert.Single(ParseCsv(Encoding.UTF8.GetString(bytes[3..]))).Count);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("Đà Nẵng - Huế", "Đà Nẵng - Huế")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData("a\nb", "\"a\nb\"")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\t=1", "'\t=1")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("  =1", "'  =1")]
    [InlineData("＝1", "'＝1")]
    [InlineData("=\"a\",1", "\"'=\"\"a\"\",1\"")]
    public void Text_is_quoted_and_never_a_formula(string? value, string expected) => Assert.Equal(expected, Csv.Text(value));

    [Fact]
    public void Numbers_do_not_depend_on_the_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
            Assert.Equal(("1234567.5", "0", "100000"), (Csv.Number(1_234_567.50m), Csv.Number(0.00m), Csv.Number(100_000)));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData(ApplicationRole.OPERATOR, "/api/report/operator", 1)]
    [InlineData(ApplicationRole.OPERATOR, "/api/report/operator/export", 1)]
    [InlineData(ApplicationRole.ADMIN, "/api/report/admin", 1)]
    [InlineData(ApplicationRole.ADMIN, "/api/report/admin/export", 1)]
    [InlineData(ApplicationRole.ADMIN, "/api/report/admin?companyId={company}", 2)]
    [InlineData(ApplicationRole.ADMIN, "/api/report/admin/export?companyId={company}", 2)]
    [InlineData(ApplicationRole.OPERATOR, "/api/tour/operator/analys?from={day}&to={day}", 3)]
    [InlineData(ApplicationRole.ADMIN, "/api/tour/admin/analys?from={day}&to={day}", 3)]
    public async Task Number_of_queries_does_not_grow_with_the_bookings(string role, string url, int queries)
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var reader = (await fixture.CreateLoggedInUserAsync(role, companyId)).Client;
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        url = url.Replace("{company}", companyId.ToString()).Replace("{day}", fixture.Clock.VietnamToday.ToString("yyyy-MM-dd"));

        await fixture.CreatePaidOrderAsync(client, await fixture.CreateTourAsync(companyId));
        var few = await fixture.Queries.GetAsync(reader, url);
        for (var i = 0; i < 4; i++) await fixture.CreatePaidOrderAsync(client, await fixture.CreateTourAsync(companyId));
        var many = await fixture.Queries.GetAsync(reader, url);

        Assert.All(new[] { few, many }, x => Assert.Equal(HttpStatusCode.OK, x.Response.StatusCode));
        Assert.NotEqual(few.Body, many.Body);
        Assert.Equal((queries, queries), (few.Queries.Count, many.Queries.Count));
    }

    [Fact]
    public async Task Daily_sales_and_top_tours_follow_the_period_but_the_newest_bookings_do_not()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tours = new List<TestTour>();
        // The seconds around the days of 10 and 11 May in Vietnam
        DateTime[] moments = [new(2020, 5, 9, 23, 59, 59), new(2020, 5, 10), new(2020, 5, 11, 23, 59, 59), new(2020, 5, 12)];
        foreach (var moment in moments)
        {
            using var _ = fixture.Clock.StopAt(moment);
            tours.Add(await fixture.CreateTourAsync(companyId));
            await fixture.CreatePaidOrderAsync(client, tours[^1], tours.Count);
        }

        var inside = await ReadAsync("?from=2020-05-10&to=2020-05-11");
        Assert.Equal([("2020-05-10", 2), ("2020-05-11", 3)], inside.Days);
        Assert.Equal([tours[2].TourId, tours[1].TourId], inside.Top);
        Assert.Equal(4, inside.Newest);

        // The whole month by name gives the same as no parameters, except that the top tours are then of all time
        using (fixture.Clock.StopAt(new DateTime(2020, 5, 20)))
        {
            var month = await ReadAsync("?from=2020-05-01&to=2020-05-31");
            var current = await ReadAsync("");
            Assert.Equal(4, current.Days.Count);
            Assert.Equal(current.Days, month.Days);
        }

        var later = await ReadAsync("");
        Assert.Empty(later.Days);
        Assert.Equal([tours[3].TourId, tours[2].TourId, tours[1].TourId, tours[0].TourId], later.Top);

        async Task<(List<(string, int)> Days, List<Guid> Top, int Newest)> ReadAsync(string query)
        {
            using var response = await owner.GetAsync("/api/tour/operator/analys" + query);
            var data = (await response.ReadJsonAsync()).GetProperty("data");
            return (data.GetProperty("dailySales").EnumerateArray()
                    .Select(x => (x.GetProperty("date").GetString()!, x.GetProperty("ticketsSold").GetInt32())).ToList(),
                data.GetProperty("topTours").EnumerateArray().Select(x => x.GetProperty("tourId").GetGuid()).ToList(),
                data.GetProperty("newestBookings").GetArrayLength());
        }
    }

    private async Task AtAsync(int month, int day, Func<Task> action, string time = "12:00:00")
    {
        using var _ = fixture.Clock.StopAt(new DateTime(2016, month, day) + TimeSpan.Parse(time, CultureInfo.InvariantCulture));
        await action();
    }

    private async Task SettleAsync()
    {
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IOrderJobService>().MarkToursAsCompleted();
    }

    private async Task<string> CreateVoucherAsync(double percent)
    {
        var voucher = new Voucher(1_000_000, percent, fixture.Clock.VietnamNow.AddDays(1), 1, "", fixture.Clock.GetUtcNow());
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Voucher.Add(voucher);
            await db.SaveChangesAsync();
        });
        return voucher.Code;
    }

    private static async Task<decimal[]> GetSumsAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.ReadJsonAsync()).GetProperty("data");
        return Sums.Select(x => data.GetProperty(x).GetDecimal()).ToArray();
    }

    private static async Task AssertReportAsync(HttpClient client, string report, string query, decimal[] expected)
    {
        Assert.Equal(expected, await GetSumsAsync(client, $"/api/report/{report}?{query}"));

        var rows = ParseCsv((await client.GetStringAsync($"/api/report/{report}/export?{query}")).TrimStart('\uFEFF'));
        Assert.Equal(expected, Enumerable.Range(10, expected.Length)
            .Select(column => rows.Skip(1).Sum(x => decimal.Parse(x[column], CultureInfo.InvariantCulture))));
        Assert.Equal(rows.Count, rows.Select(x => x[0]).Distinct().Count());
    }

    /// <summary>With everything that the wallets and the settlements recorded in this month, in the time of Vietnam.</summary>
    private Task AssertReconciledAsync(DateOnly month, decimal[] report) => fixture.ExecuteDbAsync(async db =>
    {
        var start = month.ToDateTime(TimeOnly.MinValue).AddHours(-7);
        var end = month.AddMonths(1).ToDateTime(TimeOnly.MinValue).AddHours(-7);
        var poolId = await GetPoolIdAsync();
        var transactions = await db.Transactions.AsNoTracking().Where(x => x.CreatedAt >= start && x.CreatedAt < end).ToListAsync();
        var settlements = await db.Settlements.AsNoTracking().Where(x => x.CreatedAt >= start && x.CreatedAt < end).ToListAsync();
        var (received, refunded, fees, commission, paidOut) = (report[0], report[2], report[3], report[4], report[5]);

        Assert.Equal((commission, paidOut), (settlements.Sum(x => x.CommissionAmount), settlements.Sum(x => x.Amount)));
        Assert.Equal(received, SumOf(false, TransactionType.ThirdPartyPayment, TransactionType.Payment));
        Assert.Equal(refunded, SumOf(false, TransactionType.Refund));
        Assert.Equal(paidOut, SumOf(false, TransactionType.Receive));
        Assert.Equal(received, SumOf(true, TransactionType.Receive));
        Assert.Equal(refunded + paidOut, SumOf(true, TransactionType.Transfer));
        // Nothing else touched the wallet of the platform
        Assert.Equal(received + refunded + paidOut, transactions.Where(x => x.WalletId == poolId).Sum(x => x.Amount));

        decimal SumOf(bool pool, params TransactionType[] types) =>
            transactions.Where(x => x.WalletId == poolId == pool && types.Contains(x.Type)).Sum(x => x.Amount);
    });

    private async Task<Guid> GetPoolIdAsync()
    {
        await using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetPoolWalletIdAsync();
    }

    /// <summary>As RFC 4180 describes it, and strict about line ends.</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        List<List<string>> rows = [[]];
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') field.Append(text[++i]);
                else quoted = false;
            }
            else if (c == '"')
            {
                Assert.Equal(0, field.Length);
                quoted = true;
            }
            else if (c is ',' or '\r')
            {
                rows[^1].Add(field.ToString());
                field.Clear();
                if (c == ',') continue;

                Assert.Equal('\n', text[++i]);
                if (i + 1 < text.Length) rows.Add([]);
            }
            else field.Append(c);
        }

        Assert.False(quoted);
        Assert.All(rows, x => Assert.Equal(rows[0].Count, x.Count));
        return rows;
    }
}
