using Uix.Daemon.Actions;

namespace Uix.Daemon.Tests.Actions;

/// <summary><c>allowedOrigins</c> (SPEC-PHASE4 §3.3): structural matching, never a raw string prefix (S21a review).</summary>
public sealed class OriginPrefixTests
{
    [Theory]
    // any port
    [InlineData("http://127.0.0.1:", "http://127.0.0.1:5000/actions.html", true)]
    [InlineData("http://127.0.0.1:", "http://127.0.0.1/", true)]
    [InlineData("http://127.0.0.1:", "http://127.0.0.1:x@evil.example/", false)] // user info: the host is evil.example
    [InlineData("http://127.0.0.1:", "http://127.0.0.1.evil.example/", false)]
    [InlineData("http://127.0.0.1:", "https://127.0.0.1:5000/", false)]
    // host without port: the default port only
    [InlineData("https://intranet.example", "https://intranet.example/app", true)]
    [InlineData("https://intranet.example", "https://intranet.example.evil.com/", false)]
    [InlineData("https://intranet.example/", "https://INTRANET.example/x", true)]
    [InlineData("https://intranet.example/", "https://intranet.example:8443/x", false)]
    [InlineData("https://intranet.example/", "https://user@intranet.example/", false)]
    // exact port and path prefix
    [InlineData("http://localhost:5000/", "http://localhost:5000/actions.html", true)]
    [InlineData("http://localhost:5000/", "http://localhost:5001/actions.html", false)]
    [InlineData("http://localhost:5000/app/", "http://localhost:5000/app/page", true)]
    [InlineData("http://localhost:5000/app/", "http://localhost:5000/application", false)]
    [InlineData("http://localhost:5000/app/", "http://localhost:5000/App/page", false)]
    [InlineData("http://[::1]:5000/", "http://[::1]:5000/x", true)]
    [InlineData("http://[::1]:", "http://[::1]:7/x", true)]
    // other URLs
    [InlineData("http://localhost:", "about:blank", false)]
    [InlineData("http://localhost:", "file:///C:/x.html", false)]
    [InlineData("http://localhost:", "not a url", false)]
    public void Prefixes_match_scheme_host_port_and_path(string prefix, string url, bool expected) =>
        Assert.Equal(expected, OriginPrefix.Parse(prefix).Matches(url));

    [Theory]
    [InlineData("intranet", "not a URL prefix")]
    [InlineData("http://user@intranet.example/", "user info")]
    [InlineData("http://intranet.example:99999/", "invalid port")]
    [InlineData("http://intranet.example:/app/", "port before the path")]
    [InlineData("http:///app/", "needs a host")]
    [InlineData("http://intranet.example/?a=1", "query")]
    public void Invalid_prefixes_are_refused(string prefix, string reason) =>
        Assert.Contains(reason, Assert.Throws<FormatException>(() => OriginPrefix.Parse(prefix)).Message);

    [Fact]
    public void Policy_checks_every_prefix_and_ignores_invalid_ones()
    {
        var policy = ActionPolicy.Disabled with { AllowedOrigins = ["http://127.0.0.1:", "garbage", "https://intranet.example/"] };
        Assert.True(policy.AllowsOrigin("https://intranet.example/x"));
        Assert.True(policy.AllowsOrigin("http://127.0.0.1:1234/"));
        Assert.False(policy.AllowsOrigin("http://127.0.0.1:x@evil.example/"));
        Assert.False(policy.AllowsOrigin(null));
    }
}
