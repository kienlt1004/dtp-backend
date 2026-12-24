using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Infrastructure.Common;
using Infrastructure.Common.Settings;
using Infrastructure.Contexts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

public static class KeyRingExtensions
{
    // Part of every token. With another name, all links in emails that were already sent stop working
    private const string ApplicationName = "dtp-backend";

    /// <summary>
    /// The keys that sign the links for email confirmation and password reset. They are kept in the database, so that
    /// links stay valid after a restart and work on every instance.
    /// </summary>
    public static IServiceCollection AddSharedKeyRing(this IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName(ApplicationName).PersistKeysToDbContext<DtpDbContext>();
        services.AddSingleton<KeyRingEncryptor>();
        services.AddOptions<KeyManagementOptions>()
            .Configure<KeyRingEncryptor>((options, encryptor) => options.XmlEncryptor = encryptor);
        return services;
    }
}

/// <summary>Encrypts the keys, so that nobody can forge a link with a copy of the database.</summary>
public class KeyRingEncryptor(IOptions<OutboxSettings> settings) : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        var plaintext = Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var payload = AuthenticatedEncryption.Encrypt(DeriveKey(settings.Value), plaintext, default);
        return new EncryptedXmlInfo(new XElement("encryptedKey", Convert.ToBase64String(payload)), typeof(KeyRingDecryptor));
    }

    /// <summary>A key of its own, made from the one that every instance already needs for the outbox.</summary>
    internal static byte[] DeriveKey(OutboxSettings settings) => HKDF.DeriveKey(HashAlgorithmName.SHA256,
        Convert.FromBase64String(settings.EncryptionKey), 32, info: "dtp-backend key ring"u8.ToArray());
}

/// <summary>Created by .NET. Its name is stored with every key, so renaming or moving it makes them unreadable.</summary>
public class KeyRingDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        var settings = services.GetRequiredService<IOptions<OutboxSettings>>().Value;
        var plaintext = AuthenticatedEncryption.Decrypt(KeyRingEncryptor.DeriveKey(settings),
            Convert.FromBase64String(encryptedElement.Value), default);
        return XElement.Parse(Encoding.UTF8.GetString(plaintext));
    }
}
