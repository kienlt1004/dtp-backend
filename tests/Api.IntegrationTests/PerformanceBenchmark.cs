using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Caching;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;

namespace Api.IntegrationTests;

/// <summary>Runs only when the environment variable names a file, to which the results are added.</summary>
public sealed class BenchmarkFactAttribute : FactAttribute
{
    public const string Variable = "DTP_BENCHMARK";

    public BenchmarkFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to a file, and run it alone: it fills the shared database.";
    }
}

/// <summary>
/// Measures the main read endpoints with a large data set:
/// <code>DTP_BENCHMARK=results.md dotnet test --filter FullyQualifiedName~PerformanceBenchmark</code>
/// DTP_BENCHMARK_EXPLAIN=1 adds the plans of all queries, DTP_BENCHMARK_INDEXES=1 tries out the index candidates.
/// </summary>
[Collection(ApiCollection.Name)]
public class PerformanceBenchmark(ApiFixture fixture)
{
    private const int MaxRequests = 40;
    private const int MinRequests = 3;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(2.5);

    private readonly StringBuilder _output = new();

    private sealed record Scenario(string Name, HttpClient Client, string Url, Func<Task>? Before = null);

    /// <param name="Keep">For the others, or its missing would hide what they change.</param>
    private sealed record Candidate(string Table, string Columns, string? Prepare, string? Undo, bool Keep,
        params string[] Scenarios);

    // First take the indexes on ImageUrls and VoucherCode out of the migrations, or it fails at VoucherCode
    private static readonly Candidate[] Candidates =
    [
        new("ImageUrls", "`RefId`", null, null, true, "Tour list, all", "Tour list, 20 newest", "Tour detail", "Ratings of a tour", "Own orders"),
        new("TourBookings", "`TourScheduleId`, `Status`", null, null, false, "Ticket schedule of a tour", "Admin report", "Operator report"),
        new("TourBookings", "`UserId`, `CreatedAt`", null, null, false, "Own orders"),
        new("TourBookings", "`CreatedAt`", null, null, false, "Admin report", "Operator report"),
        new("Transactions", "`WalletId`, `CreatedAt`", null, null, false, "Transactions, 20 newest"),
        new("Voucher", "`Code`", "ALTER TABLE `Voucher` MODIFY `Code` varchar(50) NOT NULL",
            "ALTER TABLE `Voucher` MODIFY `Code` longtext NOT NULL", false, "Voucher by code"),
        new("TourBookings", "`VoucherCode`, `Status`", "ALTER TABLE `TourBookings` MODIFY `VoucherCode` varchar(50) NULL",
            "ALTER TABLE `TourBookings` MODIFY `VoucherCode` longtext NULL", false, "Voucher by code"),
        new("Tickets", "`TourBookingId`, `TicketTypeId`, `Quantity`", null, null, false, "Search, no filter", "Search, cheapest"),
        new("TourSchedules", "`TourId`, `OpenDate`", null, null, false, "Search, no filter", "Search, cheapest")
    ];

    [BenchmarkFact]
    public async Task Measure()
    {
        var watch = Stopwatch.StartNew();
        var companyId = Id("company", 1);
        await fixture.ExecuteDbAsync(SeedAsync);
        var (reader, tourist) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        await fixture.ExecuteDbAsync(db => SeedReaderAsync(db, reader.Id));
        using var _ = tourist;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var anonymous = fixture.CreateClient();
        _output.AppendLine($"Seeded in {watch.Elapsed.TotalSeconds:0} s").AppendLine();

        var tourId = Id("tour", 1);
        var from = fixture.Clock.VietnamToday.AddDays(3);
        var today = fixture.Clock.VietnamToday;
        var month = $"from={today.AddDays(-60):yyyy-MM-dd}&to={today.AddDays(-30):yyyy-MM-dd}";
        var year = $"from={today.AddDays(-365):yyyy-MM-dd}&to={today:yyyy-MM-dd}";
        Scenario[] scenarios =
        [
            // Only visitors who are not logged in get cached answers
            new("Tour list, all", tourist, "/api/tour"),
            new("Tour list, 20 newest", tourist, "/api/tour?$orderby=createdAt desc&$top=20"),
            new("Tour detail", tourist, $"/api/tour/{tourId}"),
            new("Tour list, all, cached", anonymous, "/api/tour"),
            new("Tour list, 20 newest, cached", anonymous, "/api/tour?$orderby=createdAt desc&$top=20"),
            new("Tour detail, cached", anonymous, $"/api/tour/{tourId}"),
            new("Destinations of a tour", anonymous, $"/api/tour/tourdestination/{tourId}"),
            new("Ticket schedule of a tour", anonymous, $"/api/tour/scheduleticket/{tourId}"),
            new("Ratings of a tour", anonymous, $"/api/tour/rating/{tourId}"),
            new("Admin report", admin, "/api/tour/admin/analys"),
            new("Operator report", owner, "/api/tour/operator/analys"),
            new("Admin report, one month", admin, $"/api/tour/admin/analys?{month}"),
            new("Operator report, one month", owner, $"/api/tour/operator/analys?{month}"),
            new("Money summary, admin, one month", admin, $"/api/report/admin?{month}"),
            new("Money summary, admin, 366 days", admin, $"/api/report/admin?{year}"),
            new("Money summary, admin, one company", admin, $"/api/report/admin?{month}&companyId={companyId}"),
            new("Money summary, operator, one month", owner, $"/api/report/operator?{month}"),
            new("Money export, admin, one month", admin, $"/api/report/admin/export?{month}"),
            new("Money export, admin, 366 days", admin, $"/api/report/admin/export?{year}"),
            new("Money export, operator, one month", owner, $"/api/report/operator/export?{month}"),
            new("Transactions, all", tourist, "/api/wallet/transaction"),
            new("Transactions, 20 newest", tourist, "/api/wallet/transaction?$orderby=createdAt desc&$top=20"),
            new("Transaction detail", tourist, $"/api/wallet/transaction/{Id("ownTransaction", 1)}"),
            new("Users, as admin", admin, "/api/user/all"),
            new("Users, as admin, first 20", admin, "/api/user/all?$orderby=id&$top=20"),
            new("Users, as operator", owner, "/api/user/all"),
            new("Companies, not cached", admin, "/api/company", ForgetCompaniesAsync),
            new("Companies, cached", admin, "/api/company"),
            new("Own orders", tourist, "/api/order"),
            new("Orders of a tour", owner, $"/api/order/tour/{Id("tour", 30)}"),
            new("Voucher by code", anonymous, "/api/voucher/BENCH7"),
            new("Search, no filter", anonymous, "/api/tour/search"),
            new("Search, no filter, page 25", anonymous, "/api/tour/search?page=25"),
            new("Search, keyword", anonymous, "/api/tour/search?keyword=destination 7"),
            new("Search, dates, people, price, rating", anonymous, $"/api/tour/search?keyword=tour&fromDate={from:yyyy-MM-dd}&toDate={from.AddDays(14):yyyy-MM-dd}&people=4&minPrice=50000&maxPrice=200000&minRating=1.5&destinationIds={Id("destination", 7)}&destinationIds={Id("destination", 8)}&sort=priceAscending"),
            new("Search, best rated", anonymous, "/api/tour/search?sort=rating"),
            new("Search, cheapest", anonymous, "/api/tour/search?sort=priceAscending"),
            new("Search, soonest, page of 100", anonymous, "/api/tour/search?sort=soonestDeparture&pageSize=100")
        ];

        _output.AppendLine("| Endpoint | Queries | p50 ms | p95 ms | Requests | KB |");
        _output.AppendLine("|---|---|---|---|---|---|");
        foreach (var scenario in scenarios) _output.AppendLine(await MeasureAsync(scenario));
        _output.AppendLine();

        if (IsOn("DTP_BENCHMARK_EXPLAIN")) foreach (var scenario in scenarios) await ExplainAsync(scenario);
        if (IsOn("DTP_BENCHMARK_INDEXES")) await CompareIndexesAsync(scenarios);

        _output.AppendLine($"Total {watch.Elapsed.TotalSeconds:0} s").AppendLine();
        await File.AppendAllTextAsync(Environment.GetEnvironmentVariable(BenchmarkFactAttribute.Variable)!, _output.ToString());
    }

    private static bool IsOn(string variable) => Environment.GetEnvironmentVariable(variable) == "1";

    private async Task<string> MeasureAsync(Scenario scenario)
    {
        // Not counted: the first requests compile the code and the query
        for (var i = 0; i < 2; i++) await SendAsync();

        var times = new List<double>();
        RecordedAnswer answer;
        var total = Stopwatch.StartNew();
        do
        {
            (answer, var time) = await SendAsync();
            times.Add(time);
        } while (times.Count < MinRequests || (times.Count < MaxRequests && total.Elapsed < Budget));

        times.Sort();
        return $"| {scenario.Name} | {answer.Queries.Count} | {Percentile(0.5):0.0} | {Percentile(0.95):0.0} | {times.Count} | {answer.Body.Length / 1024.0:0} |";

        double Percentile(double share) => times[(int)Math.Ceiling(share * times.Count) - 1];

        async Task<(RecordedAnswer, double)> SendAsync()
        {
            if (scenario.Before is not null) await scenario.Before();
            var watch = Stopwatch.StartNew();
            var result = await fixture.Queries.GetAsync(scenario.Client, scenario.Url);
            var elapsed = watch.Elapsed.TotalMilliseconds;
            Assert.True(result.Response.IsSuccessStatusCode, $"{scenario.Url}: {result.Body}");
            return (result, elapsed);
        }
    }

    private async Task ExplainAsync(Scenario scenario)
    {
        if (scenario.Before is not null) await scenario.Before();
        var answer = await fixture.Queries.GetAsync(scenario.Client, scenario.Url);
        _output.AppendLine($"### {scenario.Name}").AppendLine();
        foreach (var query in answer.Queries.DistinctBy(x => x.Sql))
        {
            _output.AppendLine("```sql").AppendLine(query.Sql).AppendLine("```").AppendLine("```");
            await fixture.ExecuteDbAsync(async db =>
            {
                await db.Database.OpenConnectionAsync();
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "EXPLAIN ANALYZE " + query.Sql;
                foreach (var (name, value) in query.Parameters) command.Parameters.Add(new MySqlParameter(name, value));
                _output.AppendLine((await command.ExecuteScalarAsync())?.ToString());
            });
            _output.AppendLine("```").AppendLine();
        }
    }

    private async Task CompareIndexesAsync(Scenario[] scenarios)
    {
        _output.AppendLine("| Index | | Endpoint | Queries | p50 ms | p95 ms | Requests | KB |");
        _output.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var candidate in Candidates)
        {
            var name = $"{candidate.Table}({candidate.Columns.Replace("`", "")})";
            var affected = scenarios.Where(x => candidate.Scenarios.Contains(x.Name)).ToList();
            await MeasureAllAsync("without");
            if (candidate.Prepare is not null) await ExecuteAsync(candidate.Prepare);
            await ExecuteAsync($"CREATE INDEX `IX_Benchmark` ON `{candidate.Table}` ({candidate.Columns})");
            await ExecuteAsync($"ANALYZE TABLE `{candidate.Table}`");
            await MeasureAllAsync("with");
            if (candidate.Keep)
            {
                await ExecuteAsync($"ALTER TABLE `{candidate.Table}` RENAME INDEX `IX_Benchmark` TO `IX_Benchmark_Kept`");
                continue;
            }

            await ExecuteAsync($"DROP INDEX `IX_Benchmark` ON `{candidate.Table}`");
            if (candidate.Undo is not null) await ExecuteAsync(candidate.Undo);

            async Task MeasureAllAsync(string label)
            {
                foreach (var scenario in affected) _output.AppendLine($"| {name} | {label} {await MeasureAsync(scenario)}");
            }
        }

        _output.AppendLine();
        Task ExecuteAsync(string sql) => fixture.ExecuteDbAsync(db => ExecuteSqlAsync(db, sql));
    }

    private async Task ForgetCompaniesAsync()
    {
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDistributedCache>().RemoveAsync(CacheNames.Companies);
    }

    /// <summary>The id of row n of a kind. <see cref="SqlId"/> is the same in SQL, so rows can refer to each other.</summary>
    private static Guid Id(string kind, int n) =>
        Guid.ParseExact(Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes($"{kind}{n}"))), "N");

    private static string SqlId(string kind, string n) =>
        $"INSERT(INSERT(INSERT(INSERT(MD5(CONCAT('{kind}', {n})), 9, 0, '-'), 14, 0, '-'), 19, 0, '-'), 24, 0, '-')";

    private static async Task ExecuteSqlAsync(DbContext db, string sql)
    {
        db.Database.SetCommandTimeout(120);
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandTimeout = 120;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedAsync(DtpDbContext db)
    {
        const string digits = "(SELECT 0 d UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)";
        const string created = "UTC_TIMESTAMP() - INTERVAL (n * 7919 % 525600) MINUTE";
        // Row n of a booking is for schedule 1..6000, and ten schedules belong to a tour
        const string schedule = "(1 + (n * 7 % 6000))";
        const string tourOfSchedule = $"(1 + (({schedule} - 1) DIV 10))";

        string[] statements =
        [
            "CREATE TABLE `BenchmarkNumbers` (`n` INT PRIMARY KEY)",
            $"INSERT INTO `BenchmarkNumbers` SELECT 1 + a.d + 10 * b.d + 100 * c.d + 1000 * d.d + 10000 * e.d FROM {digits} a, {digits} b, {digits} c, {digits} d, (SELECT 0 d UNION ALL SELECT 1 UNION ALL SELECT 2) e",
            $"INSERT INTO `Companies` (`Id`, `Name`, `Email`, `Phone`, `Address`, `TaxCode`, `CommissionRate`, `Status`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("company", "n")}, CONCAT('Company ', n), CONCAT('company', n, '@example.test'), '0912345678', '1 Test Street', n, 10, 1, 0, UTC_TIMESTAMP() FROM `BenchmarkNumbers` WHERE n <= 30",
            $"INSERT INTO `AspNetUsers` (`Id`, `UserName`, `NormalizedUserName`, `Email`, `NormalizedEmail`, `EmailConfirmed`, `PhoneNumber`, `PhoneNumberConfirmed`, `TwoFactorEnabled`, `LockoutEnabled`, `AccessFailedCount`, `Name`, `Address`, `IsActive`, `CompanyId`, `CreatedAt`) SELECT {SqlId("user", "n")}, CONCAT('bench', n), CONCAT('BENCH', n), CONCAT('bench', n, '@example.test'), CONCAT('BENCH', n, '@EXAMPLE.TEST'), 1, '0912345678', 0, 0, 1, 0, CONCAT('User ', n), '1 Test Street', 1, IF(n <= 300, {SqlId("company", "(1 + n % 30)")}, NULL), {created} FROM `BenchmarkNumbers` WHERE n <= 3000",
            "INSERT INTO `AspNetUserRoles` (`UserId`, `RoleId`) SELECT u.`Id`, r.`Id` FROM `BenchmarkNumbers` JOIN `AspNetUsers` u ON u.`NormalizedUserName` = CONCAT('BENCH', n) JOIN `AspNetRoles` r ON r.`Name` = IF(n <= 30, 'Operator', IF(n <= 300, 'Manager', 'Tourist')) WHERE n <= 3000",
            $"INSERT INTO `Wallets` (`Id`, `UserId`, `Balance`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("wallet", "n")}, {SqlId("user", "n")}, 1000, 0, UTC_TIMESTAMP() FROM `BenchmarkNumbers` WHERE n <= 3000",
            $"INSERT INTO `Transactions` (`Id`, `WalletId`, `TransactionCode`, `Description`, `AfterTransactionBalance`, `Amount`, `Type`, `Status`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("transaction", "n")}, {SqlId("wallet", "(1 + n % 3000)")}, CONCAT('T', n), 'Benchmark', 1000, 10, 0, 1, 0, {created} FROM `BenchmarkNumbers`",
            $"INSERT INTO `Destinations` (`Id`, `Name`, `Latitude`, `Longitude`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("destination", "n")}, CONCAT('Destination ', n), '13.7', '109.2', 0, UTC_TIMESTAMP() FROM `BenchmarkNumbers` WHERE n <= 50",
            $"INSERT INTO `Tours` (`Id`, `Title`, `CompanyId`, `Description`, `About`, `Include`, `Pickinfor`, `Code`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("tour", "n")}, CONCAT('Tour ', n), {SqlId("company", "(1 + n % 30)")}, REPEAT('Description ', 30), REPEAT('About ', 60), 'Lunch', 'Hotel', CONCAT('C', n), 0, {created} FROM `BenchmarkNumbers` WHERE n <= 600",
            $"INSERT INTO `TicketTypes` (`Id`, `DefaultNetCost`, `MinimumPurchaseQuantity`, `TicketKind`, `TourId`) SELECT {SqlId("type", "n")}, 100000 + n, 1, n % 2, {SqlId("tour", "(1 + (n - 1) DIV 2)")} FROM `BenchmarkNumbers` WHERE n <= 1200",
            $"INSERT INTO `TourSchedules` (`Id`, `TourId`, `OpenDate`, `CloseDate`, `PriceChangeRate`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("schedule", "n")}, {SqlId("tour", "(1 + (n - 1) DIV 10)")}, CURDATE() + INTERVAL ((n % 10) * 7 - 30) DAY, CURDATE() + INTERVAL ((n % 10) * 7 - 29) DAY, 1, 0, UTC_TIMESTAMP() FROM `BenchmarkNumbers` WHERE n <= 6000",
            .. new[] { 1, 0 }.Select(x => $"INSERT INTO `TourScheduleTicket` (`TourScheduleId`, `TicketTypeId`, `NetCost`, `Capacity`, `IsDeleted`) SELECT {SqlId("schedule", "n")}, {SqlId("type", $"(2 * (1 + (n - 1) DIV 10) - {x})")}, 100000, 100, 0 FROM `BenchmarkNumbers` WHERE n <= 6000"),
            $"INSERT INTO `TourDestinations` (`Id`, `TourId`, `DestinationId`, `StartTime`, `EndTime`, `SortOrder`, `SortOrderByDate`) SELECT {SqlId("stop", "n")}, {SqlId("tour", "(1 + (n - 1) DIV 3)")}, {SqlId("destination", "(1 + n % 50)")}, '08:00:00', '09:00:00', n % 3, 0 FROM `BenchmarkNumbers` WHERE n <= 1800",
            $"INSERT INTO `DestinationActivities` (`Id`, `Name`, `TourDestinationId`, `StartTime`, `EndTime`, `SortOrder`) SELECT {SqlId("activity", "n")}, 'Walk', {SqlId("stop", "(1 + (n - 1) DIV 2)")}, '08:00:00', '09:00:00', n % 2 FROM `BenchmarkNumbers` WHERE n <= 3600",
            $"INSERT INTO `ImageUrls` (`Id`, `RefId`, `Url`) SELECT {SqlId("tourImage", "n")}, {SqlId("tour", "(1 + (n - 1) DIV 4)")}, CONCAT('https://media.test/tour', n) FROM `BenchmarkNumbers` WHERE n <= 2400",
            $"INSERT INTO `ImageUrls` (`Id`, `RefId`, `Url`) SELECT {SqlId("stopImage", "n")}, {SqlId("stop", "(1 + (n - 1) DIV 2)")}, CONCAT('https://media.test/stop', n) FROM `BenchmarkNumbers` WHERE n <= 3600",
            "INSERT INTO `Voucher` (`Id`, `Code`, `MaxDiscountAmount`, `Percent`, `ExpiryDate`, `Quantity`, `Description`, `IsDeleted`, `CreatedAt`) SELECT " + SqlId("voucher", "n") + ", CONCAT('BENCH', n), 10000, 0.1, UTC_TIMESTAMP() + INTERVAL 1 YEAR, 1000, 'x', 0, UTC_TIMESTAMP() FROM `BenchmarkNumbers` WHERE n <= 200",
            "INSERT INTO `OrderCodes` (`Code`) SELECT n FROM `BenchmarkNumbers`",
            $"INSERT INTO `TourBookings` (`Id`, `UserId`, `Code`, `RefCode`, `Name`, `PhoneNumber`, `Email`, `TourScheduleId`, `VoucherCode`, `DiscountAmount`, `Status`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("booking", "n")}, {SqlId("user", "(301 + n * 13 % 2700)")}, HEX(n), n, 'Guest', '0912345678', 'guest@example.test', {SqlId("schedule", schedule)}, IF(n % 5 = 0, CONCAT('BENCH', 1 + n % 199), NULL), IF(n % 5 = 0, 10000.25, 0), ELT(1 + n % 10, 2, 2, 2, 2, 2, 4, 4, 3, 3, 0), 0, {created} FROM `BenchmarkNumbers`",
            .. new[] { 1, 0 }.Select(x => $"INSERT INTO `Tickets` (`Id`, `Code`, `TicketTypeId`, `Quantity`, `GrossCost`, `TourBookingId`) SELECT {SqlId($"ticket{x}-", "n")}, CONCAT('t{x}', n), {SqlId("type", $"(2 * {tourOfSchedule} - {x})")}, 1 + n % 4, 100000.5, {SqlId("booking", "n")} FROM `BenchmarkNumbers` WHERE {x} = 1 OR n % 2 = 0"),
            $"INSERT INTO `Payments` (`Id`, `BookingId`, `Method`, `NetCost`, `Status`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("payment", "n")}, {SqlId("booking", "n")}, 0, 100000, 2, 0, {created} FROM `BenchmarkNumbers` WHERE n % 10 <= 6",
            // Cancelled with a fee, and what else the reports about money read
            $"INSERT INTO `Payments` (`Id`, `BookingId`, `Method`, `NetCost`, `Status`, `CancelledAt`, `RefundedAmount`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("payment", "n")}, {SqlId("booking", "n")}, 0, 100000, 0, {created} + INTERVAL 2 DAY, 70000, 0, {created} FROM `BenchmarkNumbers` WHERE n % 10 = 7",
            "UPDATE `Payments` p JOIN `TourBookings` b ON b.`Id` = p.`BookingId` SET p.`RefTransactionCode` = CONCAT('T', b.`RefCode`)",
            $"INSERT INTO `Settlements` (`Id`, `BookingId`, `Amount`, `CommissionRate`, `CommissionAmount`, `CreatedAt`) SELECT {SqlId("settlement", "n")}, {SqlId("booking", "n")}, 90000, 10, 10000, {created} + INTERVAL 10 DAY FROM `BenchmarkNumbers` WHERE n % 10 <= 4",
            $"INSERT INTO `Ratings` (`Id`, `TourId`, `UserId`, `Star`, `Comment`, `TourBookingId`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("rating", "n")}, IF(n <= 3000 AND n % 10 = 1, {SqlId("tour", "1")}, {SqlId("tour", tourOfSchedule)}), {SqlId("user", "(301 + n * 13 % 2700)")}, 1 + n % 5, 'Nice', {SqlId("booking", "n")}, 0, {created} FROM `BenchmarkNumbers` WHERE n % 10 < 2",
            $"INSERT INTO `ImageUrls` (`Id`, `RefId`, `Url`) SELECT {SqlId("ratingImage", "n")}, {SqlId("rating", "n")}, CONCAT('https://media.test/rating', n) FROM `BenchmarkNumbers` WHERE n % 10 < 2",
            "ANALYZE TABLE `Tours`, `TourSchedules`, `TourBookings`, `Tickets`, `Transactions`, `ImageUrls`, `Ratings`, `AspNetUsers`, `AspNetUserRoles`, `TicketTypes`, `TourScheduleTicket`, `TourDestinations`, `DestinationActivities`, `Payments`, `Settlements`, `Voucher`"
        ];
        foreach (var statement in statements) await ExecuteSqlAsync(db, statement);
    }

    /// <summary>400 orders and 3,000 transactions of the user who reads their own data.</summary>
    private static async Task SeedReaderAsync(DtpDbContext db, string userId)
    {
        var walletId = await db.Wallets.Where(x => x.UserId == userId).Select(x => x.Id).SingleAsync();
        await ExecuteSqlAsync(db, $"INSERT INTO `Transactions` (`Id`, `WalletId`, `TransactionCode`, `Description`, `AfterTransactionBalance`, `Amount`, `Type`, `Status`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("ownTransaction", "n")}, '{walletId}', CONCAT('O', n), 'Benchmark', 1000, 10, 0, 1, 0, UTC_TIMESTAMP() - INTERVAL n HOUR FROM `BenchmarkNumbers` WHERE n <= 3000");
        await ExecuteSqlAsync(db, "INSERT INTO `OrderCodes` (`Code`) SELECT 1000000 + n FROM `BenchmarkNumbers` WHERE n <= 400");
        await ExecuteSqlAsync(db, $"INSERT INTO `TourBookings` (`Id`, `UserId`, `Code`, `RefCode`, `Name`, `PhoneNumber`, `Email`, `TourScheduleId`, `DiscountAmount`, `Status`, `IsDeleted`, `CreatedAt`) SELECT {SqlId("ownBooking", "n")}, '{userId}', CONCAT('O', n), 1000000 + n, 'Guest', '0912345678', 'guest@example.test', {SqlId("schedule", "n")}, 0, 2, 0, UTC_TIMESTAMP() - INTERVAL n DAY FROM `BenchmarkNumbers` WHERE n <= 400");
        await ExecuteSqlAsync(db, $"INSERT INTO `Tickets` (`Id`, `Code`, `TicketTypeId`, `Quantity`, `GrossCost`, `TourBookingId`) SELECT {SqlId("ownTicket", "n")}, CONCAT('o', n), {SqlId("type", "(2 * (1 + (n - 1) DIV 10))")}, 2, 100000, {SqlId("ownBooking", "n")} FROM `BenchmarkNumbers` WHERE n <= 400");
        await ExecuteSqlAsync(db, "ANALYZE TABLE `TourBookings`, `Tickets`, `Transactions`");
    }
}
