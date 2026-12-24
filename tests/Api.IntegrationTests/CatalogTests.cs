using Application.Contracts.Caching;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.DataModel;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

/// <summary>Shared data without an owner. That other roles are refused is covered by EndpointAuthorizationTests.</summary>
[Collection(ApiCollection.Name)]
public class CatalogTests(ApiFixture fixture)
{
    [Theory]
    [InlineData("category", ApplicationRole.ADMIN)]
    [InlineData("destination", ApplicationRole.ADMIN)]
    [InlineData("destination", ApplicationRole.OPERATOR)]
    [InlineData("destination", ApplicationRole.MANAGER)]
    [InlineData("voucher", ApplicationRole.ADMIN)]
    public async Task Allowed_role_can_create_update_and_delete(string resource, string role)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(role)).Client;
        object body = resource == "voucher"
            ? new { maxDiscountAmount = 1000, percent = 0.1, expiryDate = DateTime.Today.AddDays(10), quantity = 5, description = "x" }
            : new { name = $"name{Guid.NewGuid():N}", latitude = "1", longitude = "2" };

        using var created = await client.SendJsonAsync("POST", $"/api/{resource}", body);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var id = (await created.ReadJsonAsync()).GetProperty("id").GetGuid();

        using var updated = await client.SendJsonAsync("PUT", $"/api/{resource}/{id}", body);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        using var deleted = await client.DeleteAsync($"/api/{resource}/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task Admin_can_change_a_system_setting()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var setting = await fixture.ExecuteDbAsync(db =>
            db.SystemSetting.AsNoTracking().SingleAsync(x => x.SettingKey == SettingKey.NonRefundablePeriod));

        using var response = await client.SendJsonAsync("PUT", "/api/system", new { id = setting.Id, settingValue = 2 });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2, await fixture.ExecuteDbAsync(db =>
            db.SystemSetting.Where(x => x.Id == setting.Id).Select(x => x.SettingValue).SingleAsync()));
        Assert.Equal(2, await GetValueAsync(SettingKey.NonRefundablePeriod));

        using var restored = await client.SendJsonAsync("PUT", "/api/system",
            new { id = setting.Id, settingValue = setting.SettingValue });
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
    }

    [Fact]
    public async Task Refund_settings_have_sensible_values()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var fee = await fixture.ExecuteDbAsync(db =>
            db.SystemSetting.AsNoTracking().SingleAsync(x => x.SettingKey == SettingKey.CancelFee));
        Assert.Equal(30, fee.SettingValue);

        foreach (var (id, value) in new[] { (fee.Id, 101), (fee.Id, -1), (Guid.NewGuid(), 5) })
        {
            using var response = await client.SendJsonAsync("PUT", "/api/system", new { id, settingValue = value });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(30, await GetValueAsync(SettingKey.CancelFee));

        // Without the row, the same default applies
        await fixture.ExecuteDbAsync(db => db.SystemSetting.Where(x => x.Id == fee.Id).ExecuteDeleteAsync());
        try
        {
            Assert.Equal(30, await GetValueAsync(SettingKey.CancelFee));
        }
        finally
        {
            await fixture.ExecuteDbAsync(async db =>
            {
                db.SystemSetting.Add(fee);
                await db.SaveChangesAsync();
            });
        }
    }

    private async Task<long> GetValueAsync(SettingKey key)
    {
        await using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISystemSettingService>().GetValueAsync(key);
    }
}
