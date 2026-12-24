using System.Net;
using System.Security.Cryptography;
using System.Xml.Linq;
using Api.IntegrationTests.Infrastructure;
using Application.Messaging;
using Domain.Constants;
using Infrastructure.Common.Settings;
using Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class KeyRingTests(ApiFixture fixture)
{
    [Fact]
    public async Task Link_from_one_instance_works_on_another_one()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        using var client = fixture.CreateClient();
        using var requested = await client.SendJsonAsync("POST", "/api/authentication/forget-password",
            new { email = user.Email, confirmUrl = "https://client.test/reset" });
        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
        var message = fixture.Factory.PublishedMessages.OfType<PasswordForget>().Single(x => x.Email == user.Email);
        var newPassword = TestConfiguration.RandomPassword();

        // Without a fixed name, the folder of the application would be part of every token
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await using var factory = new DtpWebApplicationFactory(fixture.Settings);
            await using var other = factory.WithWebHostBuilder(x => x.UseContentRoot(folder.FullName));
            using var otherClient = other.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
            Assert.Equal(folder.FullName, other.Services.GetRequiredService<IWebHostEnvironment>().ContentRootPath);
            using var reset = await otherClient.SendJsonAsync("POST", "/api/authentication/reset-password",
                new { confirmationToken = TestData.GetConfirmationToken(message.ConfirmUrl), newPassword });
            Assert.True(reset.IsSuccessStatusCode, await reset.Content.ReadAsStringAsync());
        }
        finally
        {
            folder.Delete(true);
        }

        Assert.NotEmpty(await fixture.GetTokenAsync(user.UserName, newPassword));
    }

    [Fact]
    public async Task Keys_are_in_the_database_and_encrypted()
    {
        var protectedText = fixture.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("text");

        var keys = await fixture.ExecuteDbAsync(db => db.DataProtectionKeys.AsNoTracking().ToListAsync());

        Assert.NotEmpty(protectedText);
        Assert.NotEmpty(keys);
        Assert.All(keys, x =>
        {
            Assert.Contains("<encryptedKey", x.Xml);
            Assert.DoesNotContain("masterKey", x.Xml);
        });
    }

    [Fact]
    public void Another_encryption_key_makes_old_links_invalid_but_new_ones_work()
    {
        var stored = new MemoryRepository();
        var key = fixture.Settings["Environment:Outbox:EncryptionKey"];
        var otherKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        var protectedText = Create(key).Protect("text");

        Assert.Equal("text", Create(key).Unprotect(protectedText));
        Assert.Single(stored.GetAllElements());
        var other = Create(otherKey);
        Assert.ThrowsAny<CryptographicException>(() => other.Unprotect(protectedText));
        Assert.Equal("text", Create(otherKey).Unprotect(other.Protect("text")));

        IDataProtector Create(string encryptionKey) => new ServiceCollection()
            .AddSharedKeyRing()
            .Configure<OutboxSettings>(x => x.EncryptionKey = encryptionKey)
            .PostConfigure<KeyManagementOptions>(x => x.XmlRepository = stored)
            .BuildServiceProvider().GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
    }

    private sealed class MemoryRepository : IXmlRepository
    {
        private readonly List<XElement> _elements = [];

        public IReadOnlyCollection<XElement> GetAllElements() => _elements.ToList();
        public void StoreElement(XElement element, string friendlyName) => _elements.Add(element);
    }
}
