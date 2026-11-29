using Microsoft.Extensions.Logging;

namespace Uix.Mcp;

/// <summary>
/// Log of <c>uix mcp</c>: one line per entry on a <see cref="TextWriter"/> (stderr). stdout belongs to the MCP transport
/// alone, so nothing here may ever write there. Also serves as the SDK's <see cref="ILoggerFactory"/>: SDK categories log
/// warnings and errors (with <see cref="Verbose"/> everything), own messages log from <c>Information</c> on.
/// </summary>
public sealed class McpLog : ILoggerFactory
{
    private readonly TextWriter _writer;
    private readonly Lock _gate = new();

    public McpLog(TextWriter writer, bool verbose = false)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        Verbose = verbose;
    }

    public bool Verbose { get; }

    public void Info(string message) => Write("info", message);

    public void Warn(string message) => Write("warn", message);

    public void Error(string message) => Write("error", message);

    public void Debug(string message)
    {
        if (Verbose)
        {
            Write("debug", message);
        }
    }

    public ILogger CreateLogger(string categoryName) => new SdkLogger(this, categoryName);

    public void AddProvider(ILoggerProvider provider)
    {
        // Single sink by design.
    }

    public void Dispose()
    {
        // The writer (stderr) is owned by the caller.
    }

    private void Write(string level, string message)
    {
        lock (_gate)
        {
            try
            {
                _writer.WriteLine($"uix mcp: {DateTime.Now:HH:mm:ss.fff} {level} {message}");
                _writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // stderr closed by the host: logging must never break the server.
            }
        }
    }

    private sealed class SdkLogger(McpLog owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && logLevel >= (owner.Verbose ? LogLevel.Debug : LogLevel.Warning);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var level = logLevel switch
            {
                LogLevel.Critical or LogLevel.Error => "error",
                LogLevel.Warning => "warn",
                LogLevel.Information => "info",
                _ => "debug",
            };
            var text = formatter(state, exception);
            owner.Write(level, exception is null ? $"[{category}] {text}" : $"[{category}] {text}: {exception.Message}");
        }
    }
}
