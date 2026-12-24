using Application.Contracts.Firebase;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

public class FcmService(DtpDbContext dbContext, ILogger<FcmService> logger) : IFcmService
{
    private const string CredentialFile = "firebase-adminsdk.json";
    private const int MaxMessagesPerCall = 500;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
    private static readonly object InitializationLock = new();

    public Task SendToUserAsync(string userId, string title, string body) =>
        SendAsync(dbContext.Users.Where(x => x.Id == userId).Select(x => x.FcmToken), title, body);

    public Task SendToRoleAsync(string role, string title, string body)
    {
        var tokens =
            from user in dbContext.Users
            join userRole in dbContext.UserRoles on user.Id equals userRole.UserId
            join identityRole in dbContext.Roles on userRole.RoleId equals identityRole.Id
            where identityRole.Name == role && user.IsActive
            select user.FcmToken;
        return SendAsync(tokens, title, body);
    }

    private async Task SendAsync(IQueryable<string?> tokenQuery, string title, string body)
    {
        try
        {
            var tokens = await tokenQuery.Where(x => x != null && x != "").Distinct().ToListAsync();
            if (tokens.Count == 0) return;

            var messaging = GetMessaging();
            if (messaging is null)
            {
                logger.LogWarning("Notification skipped: {File} was not found", CredentialFile);
                return;
            }

            using var timeout = new CancellationTokenSource(SendTimeout);
            foreach (var chunk in tokens.Chunk(MaxMessagesPerCall))
            {
                var response = await messaging.SendEachForMulticastAsync(new MulticastMessage
                {
                    Tokens = chunk!,
                    Notification = new Notification { Title = title, Body = body }
                }, timeout.Token);

                logger.LogInformation("Notifications sent: {SuccessCount}, failed: {FailureCount}",
                    response.SuccessCount, response.FailureCount);
            }
        }
        catch (Exception ex)
        {
            // Only the type: messages of the Firebase client can contain device tokens
            logger.LogError("Notification failed: {ErrorType}", ex.GetType().Name);
        }
    }

    private static FirebaseMessaging? GetMessaging()
    {
        lock (InitializationLock)
        {
            if (FirebaseApp.DefaultInstance is null)
            {
                var path = Path.Combine(AppContext.BaseDirectory, CredentialFile);
                if (!File.Exists(path)) return null;

                FirebaseApp.Create(new AppOptions { Credential = GoogleCredential.FromFile(path) });
            }

            return FirebaseMessaging.DefaultInstance;
        }
    }
}