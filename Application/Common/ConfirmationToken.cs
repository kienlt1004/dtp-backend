using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Application.Common;

public static class ConfirmationToken
{
    /// <summary>A secret for a link that does not belong to an account. Store only its <see cref="Hash"/>.</summary>
    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static string AppendTo(string confirmUrl, string token) =>
        $"{confirmUrl}{(confirmUrl.Contains('?') ? '&' : '?')}confirmationToken={Uri.EscapeDataString(token)}";

    /// <summary>
    /// Identity tokens are base64, so they never hold a space or '%'. A space is a '+' that a client decoded twice,
    /// and '%' means the client did not decode the value at all.
    /// </summary>
    public static string Normalize(string token)
    {
        if (token.Contains('%')) token = Uri.UnescapeDataString(token);
        return token.Trim().Replace(' ', '+');
    }
}
