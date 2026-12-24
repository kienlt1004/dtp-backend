using System.Collections.Concurrent;
using Application.Contracts.Cloudinary;
using Application.Contracts.EventBus;
using Application.Contracts.Firebase;
using Application.Dtos;
using Infrastructure.Repositories.MessageBroker;

namespace Api.IntegrationTests.Infrastructure;

/// <summary>Records notifications instead of calling Firebase.</summary>
public class RecordingFcmService : IFcmService
{
    public ConcurrentQueue<(string UserId, string Title, string Body)> UserNotifications { get; } = new();
    public ConcurrentQueue<(string Role, string Title, string Body)> RoleNotifications { get; } = new();

    public Task SendToUserAsync(string userId, string title, string body)
    {
        UserNotifications.Enqueue((userId, title, body));
        return Task.CompletedTask;
    }

    public Task SendToRoleAsync(string role, string title, string body)
    {
        RoleNotifications.Enqueue((role, title, body));
        return Task.CompletedTask;
    }
}

/// <summary>Keeps a copy of every message and still adds it to the outbox.</summary>
public class RecordingEventBus(IEventBus inner, ConcurrentQueue<object> messages) : IEventBus
{
    public Task PublishAsync<T>(T message, CancellationToken cancellationToken = default) where T : class
    {
        messages.Enqueue(message);
        return inner.PublishAsync(message, cancellationToken);
    }
}

/// <summary>Keeps a copy of every message that the RabbitMQ container accepted.</summary>
public class RecordingMessagePublisher : IMessagePublisher
{
    public ConcurrentQueue<(Guid MessageId, object Message)> Sent { get; } = new();

    /// <summary>Runs before a message is sent, for example to fail. Choose the message, other tests leave some behind.</summary>
    public Func<object, Task>? OnSend { get; set; }

    /// <summary>Set by the test host.</summary>
    public IMessagePublisher Inner { get; set; } = null!;

    public async Task PublishAsync(object message, Guid messageId, CancellationToken cancellationToken)
    {
        if (OnSend is { } onSend) await onSend(message);
        await Inner.PublishAsync(message, messageId, cancellationToken);
        Sent.Enqueue((messageId, message));
    }
}

/// <summary>Records uploads and deletions instead of calling Cloudinary.</summary>
public class RecordingCloudinaryService : ICloudinaryService
{
    public ConcurrentQueue<string> UploadedFileNames { get; } = new();
    public ConcurrentQueue<string> DeletedImages { get; } = new();
    public bool FailDeletion { get; set; }

    public Task<List<string>> UploadMediaAsync(List<FileUploadDto> fileDtos) =>
        Task.FromResult(fileDtos.Select(x => Record(x.FileName)).ToList());

    public Task<bool> DeleteImageAsync(string imagePath)
    {
        DeletedImages.Enqueue(imagePath);
        return FailDeletion ? throw new HttpRequestException("Cloudinary is down") : Task.FromResult(true);
    }

    private string Record(string fileName)
    {
        UploadedFileNames.Enqueue(fileName);
        return $"https://media.test/{fileName}";
    }
}
