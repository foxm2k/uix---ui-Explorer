using Uix.Protocol;

namespace Uix.Inspector.Tests;

public class InspectorOptionsTests
{
    [Fact]
    public void Defaults_serve_the_built_frontend_from_the_virtual_host()
    {
        var options = InspectorOptions.Parse([]);
        Assert.False(options.DevWebSocket);
        Assert.Equal(ProtocolInfo.CurrentPipeName, options.PipeName);
        Assert.Equal("https://inspector.uix.example", options.PageOrigin);
        Assert.EndsWith("wwwroot", options.WebRoot);
        Assert.False(options.NoAutoStart);
    }

    [Fact]
    public void Dev_mode_uses_the_dev_server_origin()
    {
        var options = InspectorOptions.Parse(["--dev-ws", "--dev-ws-port", "47800", "--dev-url", "http://127.0.0.1:5174/", "--pipe", "p"]);
        Assert.True(options.DevWebSocket);
        Assert.Equal(47800, options.DevWebSocketPort);
        Assert.Equal("http://127.0.0.1:5174", options.PageOrigin);
        Assert.Equal("p", options.PipeName);
        Assert.True(options.NoAutoStart);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--dev-ws-port")]
    [InlineData("--dev-ws-port", "70000")]
    [InlineData("--dev-ws-port", "-1")]
    [InlineData("--dev-url", "ftp://localhost/")]
    [InlineData("--dev-url", "http://example.com:5173/")]
    [InlineData("--pipe", "--dev-ws")]
    public void Invalid_arguments_are_rejected_with_a_message(params string[] args) =>
        Assert.Throws<ArgumentException>(() => InspectorOptions.Parse(args));

    [Theory]
    [InlineData("https://inspector.uix.example/index.html", "https://inspector.uix.example", true)]
    [InlineData("https://INSPECTOR.uix.example/assets/x.js", "https://inspector.uix.example", true)]
    [InlineData("https://inspector.uix.example.evil.com/", "https://inspector.uix.example", false)]
    [InlineData("http://inspector.uix.example/", "https://inspector.uix.example", false)]
    [InlineData("http://localhost:5173/?bridge=x", "http://localhost:5173", true)]
    [InlineData("http://localhost:5174/", "http://localhost:5173", false)]
    [InlineData("about:blank", "https://inspector.uix.example", false)]
    [InlineData(null, "https://inspector.uix.example", false)]
    public void Same_origin_check_compares_scheme_host_and_port(string? uri, string origin, bool expected) =>
        Assert.Equal(expected, InspectorShell.IsSameOrigin(uri, origin));

    [Fact]
    public void Daemon_is_looked_up_next_to_the_inspector_then_in_the_build_output()
    {
        var repo = Path.Combine(Path.GetTempPath(), "repo");
        var baseDir = Path.Combine(repo, "artifacts", "bin", "Uix.Inspector", "debug");
        Assert.Equal(
            [Path.Combine(baseDir, "uix.exe"), Path.Combine(repo, "artifacts", "bin", "Uix.Cli", "debug", "uix.exe")],
            DaemonLocator.Candidates(baseDir));
    }
}
