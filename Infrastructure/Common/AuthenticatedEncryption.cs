using System.Security.Cryptography;

namespace Infrastructure.Common;

/// <summary>AES-GCM. The result holds the nonce, the tag and the encrypted data, in this order.</summary>
public static class AuthenticatedEncryption
{
    private static readonly int NonceSize = AesGcm.NonceByteSizes.MaxSize;
    private static readonly int TagSize = AesGcm.TagByteSizes.MaxSize;

    /// <param name="associatedData">Not part of the result, but the same is needed to decrypt it.</param>
    public static byte[] Encrypt(byte[] key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        var payload = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = payload.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, payload.AsSpan(NonceSize + TagSize), payload.AsSpan(NonceSize, TagSize), associatedData);
        return payload;
    }

    public static byte[] Decrypt(byte[] key, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> associatedData)
    {
        var plaintext = new byte[payload.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(payload[..NonceSize], payload[(NonceSize + TagSize)..], payload.Slice(NonceSize, TagSize), plaintext,
            associatedData);
        return plaintext;
    }
}
