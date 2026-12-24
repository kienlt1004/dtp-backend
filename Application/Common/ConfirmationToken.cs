namespace Application.Common;

public static class ConfirmationToken
{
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
