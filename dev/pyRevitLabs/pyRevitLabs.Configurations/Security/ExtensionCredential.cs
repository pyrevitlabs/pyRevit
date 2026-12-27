namespace pyRevitLabs.Configurations.Security;

/// <summary>
/// A credential for a private extension repository, in the shape it takes once
/// protected for storage.
/// </summary>
/// <remarks>
/// <see cref="Username"/> is protected together with <see cref="Secret"/> so that
/// clearing a credential cannot leave one behind without the other. Treat
/// instances as secrets.
/// </remarks>
public sealed record ExtensionCredential {
    /// <summary>Initializes an empty credential.</summary>
    public ExtensionCredential() {

    }

    /// <summary>Initializes the credential.</summary>
    /// <param name="username">Account name to send with the credential.</param>
    /// <param name="secret">Personal access token or password.</param>
    /// <param name="kind">Which of the two shapes <paramref name="secret"/> is.</param>
    public ExtensionCredential(string username, string secret, ExtensionCredentialKind kind) {
        Username = username;
        Secret = secret;
        Kind = kind;
    }

    /// <summary>Account name to send with the credential.</summary>
    public string Username { get; set; } = "";

    /// <summary>Personal access token or password. Never log or store this in the clear.</summary>
    public string Secret { get; set; } = "";

    /// <summary>Which of the two credential shapes <see cref="Secret"/> is.</summary>
    public ExtensionCredentialKind Kind { get; set; }

    /// <summary>
    /// Scheme, host and port of the git host the credential was saved for, such as <c>https://github.com</c>.
    /// Empty when unknown, as for one stored by pyRevit 7.2 or older. Not a secret: it is stored readable.
    /// </summary>
    public string Host { get; set; } = "";

    /// <summary>Takes the scheme, host and port from the url of a repository.</summary>
    /// <param name="remoteUrl">The url, which may carry a login; that is left out.</param>
    /// <returns>
    /// The host, or an empty string when the url is not an http or https one, since a username and secret are not
    /// used for anything else.
    /// </returns>
    public static string HostOf(string? remoteUrl) =>
        TryParseWebUrl(remoteUrl, out Uri remote)
            ? remote.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : "";

    /// <summary>Tells whether a credential saved for a host may be sent to a repository.</summary>
    /// <param name="host">The <see cref="Host"/> of the credential.</param>
    /// <param name="remoteUrl">The url of the repository.</param>
    /// <returns>
    /// True for the same scheme, host and port, or the same host after a move from http to https, either on the
    /// same port or between the default ports. False when either side is unknown.
    /// </returns>
    public static bool IsHostOf(string? host, string? remoteUrl) {
        if (!TryParseWebUrl(host, out Uri saved) || !TryParseWebUrl(remoteUrl, out Uri remote))
            return false;
        if (!string.Equals(saved.IdnHost, remote.IdnHost, StringComparison.OrdinalIgnoreCase))
            return false;
        bool samePort = saved.Port == remote.Port || (saved.IsDefaultPort && remote.IsDefaultPort);
        return samePort && (saved.Scheme == remote.Scheme || saved.Scheme == Uri.UriSchemeHttp);
    }

    private static bool TryParseWebUrl(string? url, out Uri parsed) =>
        Uri.TryCreate(url, UriKind.Absolute, out parsed!)
        && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);

    /// <summary>Describes the credential without the secret.</summary>
    /// <remarks>
    /// A record's generated <c>ToString</c> prints every readable property, which
    /// would put the token into any log line or message that touches this type.
    /// A debugger or reflection can still reach <see cref="Secret"/>; hiding it
    /// from those would cost the value equality this type exists for.
    /// </remarks>
    public override string ToString() =>
        $"ExtensionCredential {{ Username = {Username}, Secret = <hidden>, Kind = {Kind}, Host = {Host} }}";
}
