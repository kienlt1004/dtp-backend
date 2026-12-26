using System.Net;
using System.Text;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Common;
using Application.Contracts.Persistence;
using Application.Features.Company.Commands;
using Application.Messaging;
using Domain.Common;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Infrastructure.Contexts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySql.Data.MySqlClient;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class CompanyReviewTests(ApiFixture fixture) : IAsyncLifetime
{
    private const string FormUrl = "https://client.test/resubmit";
    private const string InvalidLink = "This link is invalid or has expired";
    private HttpClient _admin = null!;
    private HttpClient _anonymous = null!;
    private string _adminId = null!;

    public async Task InitializeAsync()
    {
        (var admin, _admin) = await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN);
        _adminId = admin.Id;
        _anonymous = fixture.CreateClient();
    }

    public Task DisposeAsync()
    {
        _admin.Dispose();
        _anonymous.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Rejection_is_saved_and_sent_to_the_company()
    {
        var company = await RegisterAsync();
        Assert.Equal((CompanyStatus.Pending, false, null, null),
            (company.Status, company.Licensed, company.RejectionReason, company.ReviewedAt));

        using var response = await ReviewAsync(company.Id, false, "  Tax code is wrong ");

        var body = await response.ReadJsonAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(body.GetProperty("data").GetBoolean());
        var rejected = await GetAsync(company.Id);
        Assert.Equal((CompanyStatus.Rejected, false, "Tax code is wrong", _adminId),
            (rejected.Status, rejected.Licensed, rejected.RejectionReason, rejected.ReviewedBy));
        Assert.InRange(rejected.ReviewedAt!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        var message = Assert.Single(GetRejections(company.Email));
        Assert.Equal((company.Name, "Tax code is wrong"), (message.CompanyName, message.Reason));
        Assert.StartsWith($"{FormUrl}?confirmationToken=", message.ConfirmUrl);
        Assert.Equal(VietnamTime.FromUtc(rejected.ResubmissionExpiresAt!.Value), message.ExpiresAt, TimeSpan.FromSeconds(1));
        Assert.Equal(0, await CountAccountsAsync(company.Id));

        // Only the hash is stored
        var token = TestData.GetConfirmationToken(message.ConfirmUrl);
        Assert.Equal(ConfirmationToken.Hash(token), rejected.ResubmissionTokenHash);
        Assert.NotEqual(token, rejected.ResubmissionTokenHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too long")]
    public async Task Rejection_needs_a_reason_of_limited_length(string? reason)
    {
        var company = await RegisterAsync();
        var before = await fixture.GetDatabaseStateAsync();

        using var response = await ReviewAsync(company.Id, false, reason == "too long" ? new string('x', 501) : reason);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single((await response.ReadJsonAsync()).GetProperty("error").EnumerateArray()).GetString();
        Assert.Equal(reason == "too long" ? "Reason must not exceed 500 characters." : "A reason is required to reject a company.", error);
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
        Assert.Empty(GetRejections(company.Email));

        using var longest = await ReviewAsync(company.Id, false, new string('ệ', 500));
        Assert.Equal(HttpStatusCode.OK, longest.StatusCode);
    }

    [Fact]
    public async Task Old_client_without_a_reason_gets_400_and_approves_as_before()
    {
        var company = await RegisterAsync();
        const string confirmUrl = "https://client.test/confirm";

        using var rejected = await _admin.SendJsonAsync("PUT", "/api/company/grant",
            new { companyId = company.Id, confirmUrl, accept = false });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(CompanyStatus.Pending, (await GetAsync(company.Id)).Status);

        using var approved = await _admin.SendJsonAsync("PUT", "/api/company/grant", new { companyId = company.Id, confirmUrl });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.True((await approved.ReadJsonAsync()).GetProperty("data").GetBoolean());
        Assert.True((await GetAsync(company.Id)).Licensed);
    }

    [Fact]
    public async Task Approved_company_cannot_be_approved_or_rejected_again()
    {
        var company = await RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, await ReviewStatusAsync(company.Id, true));
        var approved = await GetAsync(company.Id);
        Assert.Equal((CompanyStatus.Approved, true, null, _adminId),
            (approved.Status, approved.Licensed, approved.RejectionReason, approved.ReviewedBy));
        Assert.NotNull(approved.ReviewedAt);
        // With another email, a second approval would find no account that is in the way
        await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Id == company.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Email, $"other{Guid.NewGuid():N}@example.test")));
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Conflict, await ReviewStatusAsync(company.Id, true));
        Assert.Equal(HttpStatusCode.Conflict, await ReviewStatusAsync(company.Id, false));

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
        Assert.Equal(1, await CountAccountsAsync(company.Id));
        Assert.Single(GetApprovals(company.Name));
        Assert.Empty(GetRejections(company.Email));
    }

    [Fact]
    public async Task Rejected_company_can_be_approved_and_its_link_stops_working()
    {
        var company = await RegisterAsync();
        var token = await RejectAsync(company);

        Assert.Equal(HttpStatusCode.OK, await ReviewStatusAsync(company.Id, true));

        var approved = await GetAsync(company.Id);
        Assert.Equal((CompanyStatus.Approved, null, null, null), (approved.Status, approved.RejectionReason,
            approved.ResubmissionTokenHash, approved.ResubmissionExpiresAt));
        Assert.Equal(1, await CountAccountsAsync(company.Id));
        await AssertInvalidLinkAsync(token);
        Assert.Equal(CompanyStatus.Approved, (await GetAsync(company.Id)).Status);
    }

    [Fact]
    public async Task Deleted_company_cannot_be_reviewed_or_submitted_again()
    {
        var company = await RegisterAsync();
        var token = await RejectAsync(company);
        using var deleted = await _admin.DeleteAsync($"/api/company/{company.Id}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.NotFound, await ReviewStatusAsync(company.Id, true));
        Assert.Equal(HttpStatusCode.NotFound, await ReviewStatusAsync(company.Id, false));
        Assert.Equal(HttpStatusCode.NotFound, await ReviewStatusAsync(Guid.NewGuid(), false));
        await AssertInvalidLinkAsync(token);

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Fact]
    public async Task Parallel_approvals_create_one_account_and_one_message()
    {
        var company = await RegisterAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ReviewStatusAsync(company.Id, true)));

        Assert.Single(results, HttpStatusCode.OK);
        Assert.Equal(4, results.Count(x => x == HttpStatusCode.Conflict));
        Assert.Equal(1, await CountAccountsAsync(company.Id));
        Assert.Single(GetApprovals(company.Name));
    }

    [Fact]
    public async Task Parallel_approval_and_rejection_end_in_one_consistent_state()
    {
        for (var i = 0; i < 5; i++)
        {
            var company = await RegisterAsync();

            var approval = ReviewStatusAsync(company.Id, true);
            var rejection = ReviewStatusAsync(company.Id, false);
            await Task.WhenAll(approval, rejection);

            // An approval is possible after a rejection, but not the other way round
            Assert.Equal(HttpStatusCode.OK, await approval);
            Assert.Contains(await rejection, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            var result = await GetAsync(company.Id);
            Assert.Equal((CompanyStatus.Approved, null, null),
                (result.Status, result.RejectionReason, result.ResubmissionTokenHash));
            Assert.Equal(1, await CountAccountsAsync(company.Id));
            Assert.Single(GetApprovals(company.Name));
            Assert.Equal(await rejection == HttpStatusCode.OK ? 1 : 0, GetRejections(company.Email).Count);
        }
    }

    [Fact]
    public async Task Update_waits_for_a_review_and_does_not_undo_it()
    {
        var company = await RegisterAsync();
        await using var scope = fixture.CreateScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var name = NewName();
        Task<HttpResponseMessage> update = null!;

        await unitOfWork.ExecuteAsync(async () =>
        {
            var locked = await scope.ServiceProvider.GetRequiredService<ICompanyRepository>().LockCompanyAsync(company.Id);
            update = _admin.SendJsonAsync("PUT", "/api/company", new
            {
                id = company.Id, name, email = company.Email, phone = "0912345678", address = "1 Test Street",
                taxCode = "1", commissionRate = 12
            });
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.False(update.IsCompleted);
            locked!.AcceptLicense("reviewer", DateTimeOffset.UtcNow);
        });

        using var response = await update;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await GetAsync(company.Id);
        Assert.Equal((CompanyStatus.Approved, "reviewer", name, 12), (result.Status, result.ReviewedBy, result.Name, result.CommissionRate));
    }

    [Fact]
    public async Task Rejected_company_sends_corrected_data_and_can_be_approved()
    {
        var company = await RegisterAsync(commissionRate: 17);
        var token = await RejectAsync(company);
        var name = NewName();

        using var response = await ResubmitAsync(token, name, extra: new()
        {
            ["commissionRate"] = 1, ["licensed"] = true, ["status"] = 1, ["id"] = Guid.NewGuid(), ["companyId"] = Guid.NewGuid(),
            ["reviewedBy"] = "me", ["isDeleted"] = true
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await GetAsync(company.Id);
        Assert.Equal((CompanyStatus.Pending, false, 17d, name, $"{name}@example.test", "0987654321", "2 New Street", "NEW"),
            (result.Status, result.Licensed, result.CommissionRate, result.Name, result.Email, result.Phone, result.Address, result.TaxCode));
        // The next review can see what was wrong
        Assert.Equal(("Reason", _adminId), (result.RejectionReason, result.ReviewedBy));
        Assert.Null(result.ResubmissionTokenHash);
        Assert.Contains(fixture.Fcm.RoleNotifications, x => x.Role == ApplicationRole.ADMIN && x.Body.Contains(name));
        Assert.Equal(0, await CountAccountsAsync(company.Id));

        // Used, so it does not work a second time
        await AssertInvalidLinkAsync(token);

        Assert.Equal(HttpStatusCode.OK, await ReviewStatusAsync(company.Id, true));
        Assert.Equal($"{name}@example.test", Assert.Single(GetApprovals(name)).Email);
    }

    [Fact]
    public async Task Own_name_and_email_can_stay_but_those_of_others_are_refused_and_keep_the_link()
    {
        var other = await RegisterAsync();
        var company = await RegisterAsync();
        var token = await RejectAsync(company);
        var before = await fixture.GetDatabaseStateAsync();

        using var taken = await ResubmitAsync(token, other.Name);
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
        Assert.Equal(["Company with this name already exists.", "Company with this email already exists."],
            (await taken.ReadJsonAsync()).GetProperty("error").EnumerateArray().Select(x => x.GetString()));
        using var invalid = await ResubmitAsync(token, company.Name, phone: "1");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("A valid Vietnamese phone number is required.", await invalid.Content.ReadAsStringAsync());
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        using var response = await ResubmitAsync(token, company.Name);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Newer_rejection_replaces_the_link()
    {
        var company = await RegisterAsync();
        var first = await RejectAsync(company);
        var second = await RejectAsync(company);
        Assert.NotEqual(first, second);

        await AssertInvalidLinkAsync(first);

        using var response = await ResubmitAsync(second, company.Name);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var third = await RejectAsync(company);
        await AssertInvalidLinkAsync(second);
        using var again = await ResubmitAsync(third, company.Name);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task Link_expires()
    {
        var company = await RegisterAsync();
        var token = await RejectAsync(company);
        var end = VietnamTime.FromUtc((await GetAsync(company.Id)).ResubmissionExpiresAt!.Value);
        Assert.InRange(end - fixture.Clock.VietnamNow, TimeSpan.FromDays(13.9), TimeSpan.FromDays(14));

        using (fixture.Clock.StopAt(end))
        {
            await AssertInvalidLinkAsync(token);
            Assert.Equal(CompanyStatus.Rejected, (await GetAsync(company.Id)).Status);
        }

        using (fixture.Clock.StopAt(end.AddMinutes(-1)))
        {
            using var response = await ResubmitAsync(token, company.Name);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Wrong_token_reveals_nothing_about_other_companies()
    {
        var company = await RegisterAsync();
        await RejectAsync(company);
        var hash = (await GetAsync(company.Id)).ResubmissionTokenHash!;

        var answers = new List<string>();
        foreach (var token in new[] { "wrong", hash, company.Id.ToString(), new string('x', 5000), "%" })
        {
            // Both with the name of a company that exists and with a free one
            answers.Add(await AssertInvalidLinkAsync(token, company.Name));
            answers.Add(await AssertInvalidLinkAsync(token, NewName()));
        }

        Assert.Single(answers.Distinct());
        using var missing = await ResubmitAsync("", company.Name);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.DoesNotContain("already exists", await missing.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Link_used_in_parallel_works_once()
    {
        var company = await RegisterAsync();
        var token = await RejectAsync(company);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var response = await ResubmitAsync(token, company.Name);
            return response.StatusCode;
        }));

        Assert.Single(results, HttpStatusCode.OK);
        Assert.Equal(4, results.Count(x => x == HttpStatusCode.BadRequest));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Review_and_its_message_are_rolled_back_together(bool accept)
    {
        var company = await RegisterAsync();
        await using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DtpDbContext>();
        var type = (accept ? typeof(UserCreated) : typeof(CompanyRejected)).FullName;
        var last = await db.OutboxMessages.MaxAsync(x => (long?)x.Id) ?? 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(async () =>
            {
                var result = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(
                    new GrantLicenseCommand(company.Id, FormUrl, accept, "Reason"));
                Assert.True(result.Success);
                await db.SaveChangesAsync();
                Assert.True(await db.OutboxMessages.AnyAsync(x => x.Id > last && x.Type == type));
                Assert.NotEqual(CompanyStatus.Pending, await db.Companies.Where(x => x.Id == company.Id).Select(x => x.Status).SingleAsync());
                throw new InvalidOperationException("Something later fails");
            }));

        Assert.False(await fixture.ExecuteDbAsync(x => x.OutboxMessages.AnyAsync(m => m.Id > last && m.Type == type)));
        var result = await GetAsync(company.Id);
        Assert.Equal((CompanyStatus.Pending, null, null, null),
            (result.Status, result.ReviewedAt, result.RejectionReason, result.ResubmissionTokenHash));
        Assert.Equal(0, await CountAccountsAsync(company.Id));
    }

    [Fact]
    public async Task Token_is_in_no_log_no_answer_and_not_readable_in_the_database()
    {
        var log = new RecordingLoggerProvider();
        await using var factory = new DtpWebApplicationFactory(
            new Dictionary<string, string>(fixture.Settings) { ["Logging:LogLevel:Default"] = "Debug" },
            services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateClient();
        client.BaseAddress = new Uri("https://localhost");
        client.DefaultRequestHeaders.Authorization = _admin.DefaultRequestHeaders.Authorization;
        var company = await RegisterAsync();
        // Keeps the payload in the outbox
        var last = await fixture.ExecuteDbAsync(async db => await db.OutboxMessages.MaxAsync(x => (long?)x.Id) ?? 0);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task FailAsync(object message)
        {
            if (message is not CompanyRejected rejected || rejected.Email != company.Email) return Task.CompletedTask;
            failed.TrySetResult();
            throw new HttpRequestException("RabbitMQ is down");
        }

        factory.Broker.OnSend = fixture.Factory.Broker.OnSend = FailAsync;
        string token, hash;
        var answers = new List<string>();
        try
        {
            using var rejected = await client.SendJsonAsync("PUT", "/api/company/grant",
                new { companyId = company.Id, confirmUrl = FormUrl, accept = false, reason = "Private reason" });
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            answers.Add(await rejected.Content.ReadAsStringAsync());
            token = TestData.GetConfirmationToken(Assert.Single(factory.PublishedMessages.OfType<CompanyRejected>()).ConfirmUrl);
            hash = ConfirmationToken.Hash(token);
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(30));

            var payload = await fixture.ExecuteDbAsync(db => db.OutboxMessages.AsNoTracking()
                .Where(x => x.Id > last && x.Type == typeof(CompanyRejected).FullName).Select(x => x.Payload).SingleAsync());
            Assert.DoesNotContain(token, Encoding.UTF8.GetString(payload!));
        }
        finally
        {
            factory.Broker.OnSend = fixture.Factory.Broker.OnSend = null;
        }

        foreach (var url in new[] { "/api/company", "/api/company?status=2", $"/api/company/{company.Id}" })
            answers.Add(await client.GetStringAsync(url));
        using var wrong = await client.SendJsonAsync("POST", "/api/company/resubmit", Data(token, company.Name, "1"));
        using var used = await client.SendJsonAsync("POST", "/api/company/resubmit", Data(token, company.Name));
        using var again = await client.SendJsonAsync("POST", "/api/company/resubmit", Data(token, company.Name));
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.BadRequest),
            (wrong.StatusCode, used.StatusCode, again.StatusCode));
        foreach (var response in new[] { wrong, used, again }) answers.Add(await response.Content.ReadAsStringAsync());

        var text = string.Join('\n', log.Messages);
        Assert.Contains($"User {_adminId} reviewed company {company.Id} and changed it from Pending to Rejected", text);
        Assert.Contains($"Company {company.Id} was submitted again and changed from Rejected to Pending", text);
        foreach (var secret in new[] { token, hash, "Private reason", company.Email, company.Name })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        foreach (var secret in new[] { token, hash })
            Assert.DoesNotContain(secret, string.Join('\n', answers), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task List_is_filtered_by_status_and_shows_the_review()
    {
        var pending = await RegisterAsync();
        var approved = await RegisterAsync();
        var rejected = await RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, await ReviewStatusAsync(approved.Id, true));
        await RejectAsync(rejected);
        Guid[] own = [pending.Id, approved.Id, rejected.Id];

        var all = await GetListAsync("");
        Assert.Equal(own.Order(), all.Keys.Where(own.Contains).Order());
        Assert.Equal(
            ["id", "name", "phone", "email", "taxCode", "address", "licensed", "staff", "tourCount", "commissionRate", "isDelete",
                "status", "rejectionReason", "reviewedAt", "reviewedBy"],
            all[rejected.Id].EnumerateObject().Select(x => x.Name));
        Assert.Equal((2, false, "Reason", _adminId), (all[rejected.Id].GetProperty("status").GetInt32(),
            all[rejected.Id].GetProperty("licensed").GetBoolean(), all[rejected.Id].GetProperty("rejectionReason").GetString(),
            all[rejected.Id].GetProperty("reviewedBy").GetString()));
        Assert.Equal(fixture.Clock.VietnamNow, all[rejected.Id].GetProperty("reviewedAt").GetDateTime(), TimeSpan.FromMinutes(1));
        Assert.Equal((1, true), (all[approved.Id].GetProperty("status").GetInt32(), all[approved.Id].GetProperty("licensed").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, all[pending.Id].GetProperty("reviewedAt").ValueKind);
        Assert.All(all.Values, x => Assert.Equal(x.GetProperty("status").GetInt32() == 1, x.GetProperty("licensed").GetBoolean()));

        // From the cache and by number or name, also together with OData
        foreach (var (query, expected) in new[]
                 {
                     ("?status=0", pending), ("?status=1", approved), ("?status=2", rejected), ("?status=Rejected", rejected),
                     ("?status=rejected&$filter=licensed eq false", rejected), ("?$filter=licensed eq true", approved)
                 })
        {
            Assert.Equal(expected.Id, Assert.Single((await GetListAsync(query)).Keys, own.Contains));
        }

        using var unknown = await _admin.GetAsync("/api/company?status=7");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Review_is_hidden_from_outsiders()
    {
        var company = await RegisterAsync();
        await RejectAsync(company);
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        foreach (var client in new[] { _anonymous, tourist })
        {
            using var response = await client.GetAsync($"/api/company/{company.Id}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        var rejected = await GetDetailsAsync(_admin);
        Assert.Equal((2, "Reason"),
            (rejected.GetProperty("status").GetInt32(), rejected.GetProperty("rejectionReason").GetString()));

        Assert.Equal(HttpStatusCode.OK, await ReviewStatusAsync(company.Id, true));
        string[] fields = ["status", "rejectionReason", "reviewedAt", "reviewedBy"];

        foreach (var client in new[] { _anonymous, tourist })
        {
            var data = await GetDetailsAsync(client);
            Assert.All(fields, x => Assert.Equal(JsonValueKind.Null, data.GetProperty(x).ValueKind));
            Assert.True(data.GetProperty("licensed").GetBoolean());
        }

        var full = await GetDetailsAsync(_admin);
        Assert.Equal((1, _adminId), (full.GetProperty("status").GetInt32(), full.GetProperty("reviewedBy").GetString()));

        async Task<JsonElement> GetDetailsAsync(HttpClient client)
        {
            using var response = await client.GetAsync($"/api/company/{company.Id}");
            return (await response.ReadJsonAsync()).GetProperty("data");
        }
    }

    /// <summary>On a database of its own, with rows from before the migration.</summary>
    [Fact]
    public async Task Migration_keeps_every_licence_in_both_directions()
    {
        const string before = "20261224165356_RefundRecords";
        var licensedSeed = new Guid("05c05958-13b0-4f94-be71-cf5ae1c56540");
        var (licensed, waiting) = (Guid.NewGuid(), Guid.NewGuid());
        // Only root may create a database. The container uses the same password for both
        var connection = new MySqlConnectionStringBuilder(fixture.Settings["Environment:ConnectionStrings:DefaultConnection"])
        {
            Database = $"migration{Guid.NewGuid():N}", UserID = "root"
        };
        await using var db = AppDbContextFactory.CreateDbContext(connection.ConnectionString);
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(before);
            foreach (var (id, value) in new[] { (licensed, 1), (waiting, 0) })
            {
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO `Companies` (`Id`, `Name`, `Email`, `Phone`, `Address`, `TaxCode`, `CommissionRate`, `Licensed`, `IsDeleted`, `CreatedAt`) VALUES ({id}, 'n', 'e', 'p', 'a', 't', 10, {value}, 0, UTC_TIMESTAMP())");
            }

            await db.Database.ExecuteSqlAsync($"UPDATE `Companies` SET `Licensed` = 1 WHERE `Id` = {licensedSeed}");

            await migrator.MigrateAsync();

            var companies = await db.Companies.AsNoTracking().ToListAsync();
            Assert.Equal(5, companies.Count);
            Assert.All(companies, x => Assert.Equal(
                (x.Id == licensed || x.Id == licensedSeed ? CompanyStatus.Approved : CompanyStatus.Pending, null, null),
                (x.Status, x.RejectionReason, x.ReviewedAt)));

            await migrator.MigrateAsync(before);
            Assert.Equal(new[] { licensed, licensedSeed }.Order(),
                (await db.Database.SqlQuery<Guid>($"SELECT `Id` AS `Value` FROM `Companies` WHERE `Licensed` = 1").ToListAsync()).Order());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static string NewName() => $"company{Guid.NewGuid():N}";

    private async Task<Company> RegisterAsync(double? commissionRate = null)
    {
        var name = NewName();
        using var response = await (commissionRate is null ? _anonymous : _admin).SendJsonAsync("POST", "/api/company", new
        {
            name, email = $"{name}@example.test", phone = "0912345678", address = "1 Test Street", taxCode = name[^20..], commissionRate
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await fixture.ExecuteDbAsync(db => db.Companies.AsNoTracking().SingleAsync(x => x.Name == name));
    }

    private Task<Company> GetAsync(Guid id) =>
        fixture.ExecuteDbAsync(db => db.Companies.AsNoTracking().SingleAsync(x => x.Id == id));

    private Task<HttpResponseMessage> ReviewAsync(Guid companyId, bool accept, string? reason) =>
        _admin.SendJsonAsync("PUT", "/api/company/grant", new { companyId, confirmUrl = FormUrl, accept, reason });

    private async Task<HttpStatusCode> ReviewStatusAsync(Guid companyId, bool accept)
    {
        using var response = await ReviewAsync(companyId, accept, accept ? null : "Reason");
        return response.StatusCode;
    }

    /// <summary>Returns the token from the message.</summary>
    private async Task<string> RejectAsync(Company company)
    {
        Assert.Equal(HttpStatusCode.OK, await ReviewStatusAsync(company.Id, false));
        return TestData.GetConfirmationToken(GetRejections(company.Email).Last().ConfirmUrl);
    }

    private static Dictionary<string, object> Data(string token, string name, string phone = "0987654321") => new()
    {
        ["confirmationToken"] = token, ["name"] = name, ["email"] = $"{name}@example.test", ["phone"] = phone,
        ["address"] = "2 New Street", ["taxCode"] = "NEW"
    };

    private Task<HttpResponseMessage> ResubmitAsync(string token, string name, string phone = "0987654321",
        Dictionary<string, object>? extra = null)
    {
        var data = Data(token, name, phone);
        foreach (var (key, value) in extra ?? []) data.Add(key, value);
        return _anonymous.SendJsonAsync("POST", "/api/company/resubmit", data);
    }

    private async Task<string> AssertInvalidLinkAsync(string token, string? name = null)
    {
        using var response = await ResubmitAsync(token, name ?? NewName());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(InvalidLink, (await response.ReadJsonAsync()).GetProperty("message").GetString());
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<Dictionary<Guid, JsonElement>> GetListAsync(string query)
    {
        using var response = await _admin.GetAsync($"/api/company{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadJsonAsync()).EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid());
    }

    private List<CompanyRejected> GetRejections(string email) =>
        fixture.Factory.PublishedMessages.OfType<CompanyRejected>().Where(x => x.Email == email).ToList();

    private List<UserCreated> GetApprovals(string companyName) =>
        fixture.Factory.PublishedMessages.OfType<UserCreated>().Where(x => x.CompanyName == companyName).ToList();

    private Task<int> CountAccountsAsync(Guid companyId) =>
        fixture.ExecuteDbAsync(db => db.Users.CountAsync(x => x.CompanyId == companyId));
}
