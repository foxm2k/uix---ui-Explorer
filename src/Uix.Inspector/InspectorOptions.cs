using Uix.Protocol;

namespace Uix.Inspector;

/// <summary>Command line of <c>Uix.Inspector.exe</c>.</summary>
/// <remarks>
/// <code>
/// Uix.Inspector.exe [--dev-ws] [--dev-ws-port N] [--dev-url URL] [--daemon PATH] [--pipe NAME] [--no-autostart] [--web-root DIR]
/// </code>
/// </remarks>
internal sealed record InspectorOptions
{
    public const string DefaultDevUrl = "http://localhost:5173/";

    public static string Usage { get; } =
        "Uix.Inspector [--dev-ws] [--dev-ws-port N] [--dev-url URL] [--daemon PATH] [--pipe NAME] [--no-autostart] [--web-root DIR]";

    /// <summary>Dev mode: WebSocket bridge on 127.0.0.1 and the page from the Vite dev server (HMR).</summary>
    public bool DevWebSocket { get; init; }

    /// <summary>Port of the dev bridge; 0 = a free port chosen by the OS.</summary>
    public int DevWebSocketPort { get; init; }

    /// <summary>URL of the Vite dev server; its origin is the only one the dev bridge accepts.</summary>
    public Uri DevUrl { get; init; } = new(DefaultDevUrl);

    /// <summary>Daemon executable for auto-start; <c>null</c> = search next to the Inspector and in the build output.</summary>
    public string? DaemonPath { get; init; }

    /// <summary>Pipe name without <c>\\.\pipe\</c>; defaults to the per-session daemon pipe. <c>--pipe</c> implies <c>--no-autostart</c>.</summary>
    public string PipeName { get; init; } = ProtocolInfo.CurrentPipeName;

    /// <summary>Never start the daemon (tests, or when the daemon is managed elsewhere).</summary>
    public bool NoAutoStart { get; init; }

    /// <summary>Folder with the built frontend; defaults to <c>wwwroot</c> next to the exe.</summary>
    public string WebRoot { get; init; } = Path.Combine(AppContext.BaseDirectory, "wwwroot");

    /// <summary>The origin the page is served from (<c>https://inspector.uix.example</c>, or the dev server's origin).</summary>
    public string PageOrigin => DevWebSocket ? OriginOf(DevUrl) : InspectorShell.AppOrigin;

    /// <exception cref="ArgumentException">Unknown option or invalid value (message is user-facing).</exception>
    public static InspectorOptions Parse(IReadOnlyList<string> args)
    {
        var options = new InspectorOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--dev-ws":
                    options = options with { DevWebSocket = true };
                    break;
                case "--dev-ws-port":
                    options = options with { DevWebSocketPort = ParsePort(Value(args, ref i, arg)) };
                    break;
                case "--dev-url":
                    options = options with { DevUrl = ParseDevUrl(Value(args, ref i, arg)) };
                    break;
                case "--daemon":
                    options = options with { DaemonPath = Path.GetFullPath(Value(args, ref i, arg)) };
                    break;
                case "--pipe":
                    // uix daemon always listens on the per-session pipe, so a started daemon would never answer here.
                    options = options with { PipeName = Value(args, ref i, arg), NoAutoStart = true };
                    break;
                case "--no-autostart":
                    options = options with { NoAutoStart = true };
                    break;
                case "--web-root":
                    options = options with { WebRoot = Path.GetFullPath(Value(args, ref i, arg)) };
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{arg}'. Usage: {Usage}");
            }
        }

        return options;
    }

    /// <summary><c>scheme://host[:port]</c> without a trailing slash, as browsers send it in <c>Origin</c>.</summary>
    public static string OriginOf(Uri uri) => uri.GetLeftPart(UriPartial.Authority);

    private static string Value(IReadOnlyList<string> args, ref int i, string name)
    {
        if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Option '{name}' needs a value. Usage: {Usage}");
        }

        return args[++i];
    }

    private static int ParsePort(string text) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) && port is >= 0 and <= 65535
            ? port
            : throw new ArgumentException($"Invalid port '{text}'.");

    private static Uri ParseDevUrl(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Invalid --dev-url '{text}' (expected http://host:port/).");
        }

        // The dev server must be local: the page gets a token for the daemon bridge.
        if (!uri.IsLoopback)
        {
            throw new ArgumentException($"--dev-url must point to this machine (localhost/127.0.0.1), not '{uri.Host}'.");
        }

        return uri;
    }
}
