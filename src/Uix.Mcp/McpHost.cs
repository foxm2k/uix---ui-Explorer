using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Uix.Client;

namespace Uix.Mcp;

public sealed record McpHostOptions
{
    /// <summary>Daemon connection (pipe, auto-start). <see cref="UixClientOptions.Status"/> is replaced by the log.</summary>
    public UixClientOptions Client { get; init; } = new() { ClientName = "uix-mcp" };

    /// <summary>Log sink; <c>uix mcp</c> passes stderr. Never stdout.</summary>
    public TextWriter Log { get; init; } = TextWriter.Null;

    /// <summary>Also log debug messages and the SDK's informational messages.</summary>
    public bool Verbose { get; init; }

    /// <summary>Tests: one fixed client-side budget for every tool call instead of <see cref="McpLimits"/>.</summary>
    public TimeSpan? CallBudget { get; init; }
}

/// <summary>
/// <c>uix mcp</c> (SPEC §7): an MCP server over a pair of streams (stdio in production) that proxies tools to the daemon.
/// <list type="bullet">
/// <item><b>stdout</b> carries nothing but MCP messages (NDJSON); everything else goes to <see cref="McpHostOptions.Log"/>.</item>
/// <item><b>Lifetime:</b> the end of the input (host closed stdin) cancels every running tool call, closes the daemon pipe
/// at once (the daemon then ends a running picker and its requests) and returns 0 – also if the daemon never answers. The
/// SDK alone would wait for running handlers.</item>
/// </list>
/// </summary>
public static class McpHost
{
    public const string ServerName = "uix";

    internal const string Instructions =
        "Uix inspects Windows desktop applications through UI Automation and, where available, other technologies: web " +
        "content of Chromium browsers started with a remote debugging port (cdp), MSAA/IAccessible2 (msaa) and Java Swing/AWT " +
        "through the Java Access Bridge (java). It is read-only: it never clicks or types into " +
        "applications (uix_pick only swallows the user's own click). Elements are referenced by opaque elementIds (\"e:N\") " +
        "that stay valid while the Uix daemon runs and the element exists; never invent or persist them.\n" +
        "Typical flow: find elements with uix_selector_validate (CSS-like selectors, see its description), or browse with " +
        "uix_tree_roots -> uix_tree_children (paged); inspect one with uix_element_properties or uix_tree_ancestors; get a " +
        "robust selector for an element with uix_selector_generate; show elements to the user with uix_highlight; let the " +
        "user point at an element with uix_pick (tell them first what to click).\n" +
        "Other technologies: elements of another driver show it in front of the role (e:42 cdp:button …); a window that " +
        "another driver can read lists it as also:cdp,msaa – read that driver's element at a point with " +
        "uix_element_from_point { tech }. Selectors switch with a tech:: prefix (window[process=\"msedge.exe\"] >> " +
        "cdp::button[attr.data-testid=\"save\"]); without one everything is UIA. uix_tree_roots tells which drivers are ready.\n" +
        "Results are compact text plus the full protocol result as structured content. Lists are limited by default " +
        "(children 50, matches 20) and say when more exist. Errors name a code (ElementStale, Timeout, AccessDenied, " +
        "SelectorSyntax, UnsupportedTech, …) and what to do next. Coordinates are physical screen pixels.";

    /// <summary>Serves MCP on <paramref name="input"/>/<paramref name="output"/> until the input ends or <paramref name="cancellationToken"/> fires.</summary>
    public static async Task<int> RunAsync(Stream input, Stream output, McpHostOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);

        var log = new McpLog(options.Log, options.Verbose);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var clientOptions = options.Client with { Status = message => log.Info(message) };
        var version = typeof(McpHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

        await using var gateway = new DaemonGateway(clientOptions, log);
        var tools = new UixToolset(gateway, log, options.CallBudget);

        // Registered before the SDK's own registrations, so it runs after them (LIFO): the handlers' tokens are cancelled
        // first, then the pipe closes – pending calls end as cancelled, not as "daemon lost".
        using var abortOnStop = stop.Token.Register(gateway.Abort);
        var serverOptions = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = ServerName, Title = "Uix UI explorer", Version = version.Split('+')[0] },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability { ListChanged = false } },
            ServerInstructions = Instructions,
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = [.. tools.Tools] }),
                CallToolHandler = async (request, ct) => await tools.CallAsync(request.Params!, ct).ConfigureAwait(false),
            },
        };

        var stdin = new EofSignalingStream(input, () =>
        {
            log.Info("input closed (EOF): shutting down");
            stop.Cancel();
        });
        log.Info($"MCP server {version.Split('+')[0]} ready on stdio ({tools.Tools.Count} tools); daemon pipe {clientOptions.PipeName}");
        try
        {
            await using var transport = new StreamServerTransport(stdin, output, ServerName, log);
            await using var server = McpServer.Create(transport, serverOptions, log, serviceProvider: null);
            await server.RunAsync(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // EOF or Ctrl+C: a normal end.
        }

        log.Info("stopped");
        return 0;
    }
}
