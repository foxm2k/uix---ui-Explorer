using System.Diagnostics;
using System.Globalization;

namespace Uix.Inspector;

internal interface IInspectorLog
{
    void Info(string message);

    void Warn(string message);

    void Error(string message);
}

/// <summary>Appends to <c>%LOCALAPPDATA%\Uix\logs\inspector.log</c> (and the debugger output); never throws.</summary>
internal sealed class FileInspectorLog : IInspectorLog
{
    private readonly object _gate = new();
    private readonly string? _path;

    public FileInspectorLog(string? path = null)
    {
        _path = path ?? DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        }
        catch (IOException)
        {
            _path = null;
        }
        catch (UnauthorizedAccessException)
        {
            _path = null;
        }
    }

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "logs", "inspector.log");

    public void Info(string message) => Write("info", message);

    public void Warn(string message) => Write("warn", message);

    public void Error(string message) => Write("error", message);

    private void Write(string level, string message)
    {
        var line = $"{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{level}] {message}";
        Debug.WriteLine(line);
        if (_path is null)
        {
            return;
        }

        lock (_gate)
        {
            try
            {
                File.AppendAllText(_path, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // Logging must never take the Inspector down.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

internal sealed class NullInspectorLog : IInspectorLog
{
    public static NullInspectorLog Instance { get; } = new();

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
