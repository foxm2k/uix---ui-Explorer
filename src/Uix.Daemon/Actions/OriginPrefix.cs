using System.Globalization;

namespace Uix.Daemon.Actions;

/// <summary>
/// One entry of the policy's <c>allowedOrigins</c> (SPEC-PHASE4 §3.3), matched structurally – never as a raw string prefix, which
/// <c>http://127.0.0.1:x@evil.example/</c> (user info) or <c>https://intranet.example.evil.com/</c> would pass.
/// Forms: <c>scheme://host:</c> (any port), <c>scheme://host:port[/path]</c>, <c>scheme://host[/path]</c> (default port). Scheme and
/// host compare exactly (case-insensitive), the path as a case-sensitive prefix of the URL's path; a URL with user info never matches.
/// </summary>
public sealed class OriginPrefix
{
    private OriginPrefix(string scheme, string host, int? port, bool anyPort, string path)
    {
        Scheme = scheme;
        Host = host;
        Port = port;
        AnyPort = anyPort;
        Path = path;
    }

    public string Scheme { get; }

    public string Host { get; }

    /// <summary>The exact port, or <c>null</c> for the scheme's default port (unless <see cref="AnyPort"/>).</summary>
    public int? Port { get; }

    public bool AnyPort { get; }

    /// <summary>Path prefix, always starting with '/'.</summary>
    public string Path { get; }

    /// <summary>Parses a policy entry.</summary>
    /// <exception cref="FormatException">Not one of the forms above (with the reason).</exception>
    public static OriginPrefix Parse(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        var separator = prefix.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0 || !IsScheme(prefix[..separator]))
        {
            throw new FormatException("is not a URL prefix");
        }

        var scheme = prefix[..separator];
        var rest = prefix[(separator + 3)..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        var authority = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? "/" : rest[slash..];
        if (authority.Contains('@', StringComparison.Ordinal))
        {
            throw new FormatException("must not contain user info ('@')");
        }

        if (path.IndexOfAny(['?', '#']) >= 0)
        {
            throw new FormatException("must not contain a query or fragment");
        }

        string host;
        string after;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                throw new FormatException("has an unclosed IPv6 address");
            }

            host = authority[..(close + 1)];
            after = authority[(close + 1)..];
        }
        else
        {
            var colon = authority.IndexOf(':', StringComparison.Ordinal);
            host = colon < 0 ? authority : authority[..colon];
            after = colon < 0 ? "" : authority[colon..];
        }

        if (host.Length == 0)
        {
            throw new FormatException("needs a host");
        }

        if (after.Length == 0)
        {
            return new OriginPrefix(scheme, host, null, anyPort: false, path);
        }

        if (after == ":")
        {
            if (slash >= 0)
            {
                throw new FormatException("needs a port before the path ('host:' alone means any port)");
            }

            return new OriginPrefix(scheme, host, null, anyPort: true, "/");
        }

        if (!int.TryParse(after.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            throw new FormatException("has an invalid port");
        }

        return new OriginPrefix(scheme, host, port, anyPort: false, path);
    }

    /// <summary>Parses, or <c>null</c> for an entry that is not valid (it then matches nothing).</summary>
    public static OriginPrefix? TryParse(string prefix)
    {
        try
        {
            return Parse(prefix);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Whether the document URL lies within this prefix.</summary>
    public bool Matches(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.IsFile)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase) ||
            !(string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase) || string.Equals(uri.IdnHost, Host, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var portMatches = AnyPort || (Port is { } port ? uri.Port == port : uri.IsDefaultPort);
        return portMatches && uri.AbsolutePath.StartsWith(Path, StringComparison.Ordinal);
    }

    public override string ToString() =>
        $"{Scheme}://{Host}{(AnyPort ? ":" : Port is { } port ? string.Create(CultureInfo.InvariantCulture, $":{port}") : "")}{(AnyPort ? "" : Path)}";

    private static bool IsScheme(string scheme) =>
        char.IsAsciiLetter(scheme[0]) && scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.');
}
