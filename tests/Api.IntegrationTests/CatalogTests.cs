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
        var setting = new SystemSetting
        {
            Id = Guid.NewGuid(), SettingCode = SettingCode.Refund, SettingKey = SettingKey.NonRefundablePeriod, SettingValue = 1
        };
        await fixture.ExecuteDbAsync(async db =>
        {
            db.SystemSetting.Add(setting);
            await db.SaveChangesAsync();
        });

        using var response = await client.SendJsonAsync("PUT", "/api/system", new { id = setting.Id, settingValue = 2 });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2, await fixture.ExecuteDbAsync(db =>
            db.SystemSetting.Where(x => x.Id == setting.Id).Select(x => x.SettingValue).SingleAsync()));
    }
}
