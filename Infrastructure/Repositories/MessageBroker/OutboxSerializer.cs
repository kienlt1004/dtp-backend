using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Messaging;
using Infrastructure.Common.Settings;
using Microsoft.Extensions.Options;

namespace Infrastructure.Repositories.MessageBroker;

/// <summary>
/// Turns messages into outbox rows and back. Every payload is encrypted with AES-GCM: some contain passwords or links
/// that give access to an account, nearly all contain personal data. The id and type are authenticated as well, so a
/// payload cannot be moved to another row.
/// </summary>
public class OutboxSerializer(IOptions<OutboxSettings> settings)
{
    private static readonly int NonceSize = AesGcm.NonceByteSizes.MaxSize;
    private static readonly int TagSize = AesGcm.TagByteSizes.MaxSize;

    private readonly byte[] _key = Convert.FromBase64String(settings.Value.EncryptionKey);

    public OutboxMessage Serialize(object message)
    {
        var id = Guid.NewGuid();
        var type = message.GetType();
        var typeName = type.FullName!;
        if (FindType(typeName) != type) throw new ArgumentException($"{typeName} is not a message of this application.");

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(message, type);
        var payload = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = payload.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintext, payload.AsSpan(NonceSize + TagSize), payload.AsSpan(NonceSize, TagSize),
            AssociatedData(id, typeName));

        return new OutboxMessage(id, typeName, payload, DateTime.UtcNow);
    }

    public object Deserialize(OutboxMessage message)
    {
        var type = FindType(message.Type) ?? throw new InvalidOperationException($"{message.Type} does not exist.");
        var payload = message.Payload.AsSpan();
        var plaintext = new byte[payload.Length - NonceSize - TagSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(payload[..NonceSize], payload[(NonceSize + TagSize)..], payload.Slice(NonceSize, TagSize), plaintext,
            AssociatedData(message.MessageId, message.Type));

        return JsonSerializer.Deserialize(plaintext, type)!;
    }

    private static Type? FindType(string name) => typeof(UserCreated).Assembly.GetType(name);

    private static byte[] AssociatedData(Guid messageId, string type) => Encoding.UTF8.GetBytes($"{messageId:N}:{type}");
}
