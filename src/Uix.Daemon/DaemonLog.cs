namespace Uix.Daemon;

public interface IDaemonLog
{
    void Info(string message);

    void Warn(string message);

    void Error(string message);
}

/// <summary>Thread-safe line logger with timestamps.</summary>
public sealed class TextWriterLog(TextWriter writer, bool ownsWriter = false) : IDaemonLog, IDisposable
{
    private readonly Lock _gate = new();

    /// <summary>Opens (appends to) a log file; rotates once it exceeds 5 MB.</summary>
    public static TextWriterLog OpenFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new FileInfo(path);
        if (file.Exists && file.Length > 5 * 1024 * 1024)
        {
            File.Move(path, path + ".1", overwrite: true);
        }

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        return new TextWriterLog(new StreamWriter(stream) { AutoFlush = true }, ownsWriter: true);
    }

    public void Info(string message) => Write("INF", message);

    public void Warn(string message) => Write("WRN", message);

    public void Error(string message) => Write("ERR", message);

    public void Dispose()
    {
        if (ownsWriter)
        {
            writer.Dispose();
        }
    }

    private void Write(string level, string message)
    {
        lock (_gate)
        {
            writer.WriteLine($"{DateTimeOffset.Now:HH:mm:ss.fff} {level} {message}");
            writer.Flush();
        }
    }
}

public sealed class NullLog : IDaemonLog
{
    public static NullLog Instance { get; } = new();

    public void Info(string message)
    {
    }

    public void Warn(string message)
    {
    }

    public void Error(string message)
    {
    }
}
