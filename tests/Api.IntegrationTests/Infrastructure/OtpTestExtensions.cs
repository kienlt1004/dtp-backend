using Domain.Constants;
using OtpNet;

namespace Api.IntegrationTests.Infrastructure;

public static class OtpTestExtensions
{
    /// <summary>
    /// Gives the user a new authenticator and returns two codes that are valid now. Each code works once, so without a
    /// new authenticator a test would have to wait for the next one.
    /// </summary>
    public static async Task<string[]> CreateOtpsAsync(this ApiFixture fixture, string userId)
    {
        var key = KeyGeneration.GenerateRandomKey(20);
        await fixture.UpdateUserAsync(userId, x => x.OtpKey = Base32Encoding.ToString(key));

        // The next one too, not the last one: that is no longer valid when the time step changes during the test
        var now = DateTime.UtcNow;
        return [new Totp(key).ComputeTotp(now), new Totp(key).ComputeTotp(now.AddSeconds(30))];
    }

    public static async Task<string> CreateOtpAsync(this ApiFixture fixture, string userId) =>
        (await fixture.CreateOtpsAsync(userId))[0];

    public static (string, string)[] OtpHeader(string? code) => code is null ? [] : [(ApplicationConst.XOtp, code)];
}
