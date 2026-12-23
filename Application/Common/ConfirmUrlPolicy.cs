namespace Application.Common;

/// <summary>
/// Decides where links with a confirmation or reset token may point. The URL comes from the client, on public endpoints
/// too, so without this check anyone could have a victim mailed a link that hands the token to another website.
/// </summary>
public class ConfirmUrlPolicy
{
    public const string RejectedMessage = "ConfirmUrl is not an allowed address";

    // Mail and web clients disagree about these, and a valid URL has them escaped
    private const string ForbiddenCharacters = "\\\"<>";

    private readonly List<Uri> _allowedOrigins;
    private readonly bool _allowAnyWebsite;

    /// <param name="allowedOrigins">Only scheme, host and port count.</param>
    /// <param name="allowAnyWebsite">Accept every http and https URL. For development only.</param>
    public ConfirmUrlPolicy(IEnumerable<Uri> allowedOrigins, bool allowAnyWebsite = false)
    {
        _allowedOrigins = allowedOrigins.ToList();
        _allowAnyWebsite = allowAnyWebsite;
    }

    public bool RejectsEverything => _allowedOrigins.Count == 0 && !_allowAnyWebsite;

    public bool IsAllowed(string url)
    {
        if (url.Any(x => char.IsWhiteSpace(x) || char.IsControl(x) || ForbiddenCharacters.Contains(x))) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0) return false;

        if (_allowAnyWebsite && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) return true;

        return _allowedOrigins.Any(x => x.Scheme == uri.Scheme
                                        && string.Equals(x.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase)
                                        && x.Port == uri.Port);
    }
}
