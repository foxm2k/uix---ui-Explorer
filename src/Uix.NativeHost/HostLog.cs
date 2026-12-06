namespace Uix.NativeHost;

/// <summary>
/// Log of the native host (<c>%LOCALAPPDATA%\Uix\logs\native-host.log</c>): method names, sizes and error codes only, never the
/// content of a message (invariant 19, SPEC-PHASE6 §4.1). stdout belongs to the framing, so nothing is ever written there.
/// </summary>
public interface IHostLog
{
    void Write(string message);
}

/// <summary>Appends timestamped lines to a file (rotated once above 2 MB); failures to write are ignored.</summary>
public sealed class FileHostLog : IHostLog
{
    private readonly Lock _gate = new();
    private readonly string _path;

    public FileHostLog(string path)
    {
        _path = path;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = new FileInfo(path);
            if (file.Exists && file.Length > 2 * 1024 * 1024)
            {
                File.Move(path, path + ".1", overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // logging is best effort
        }
    }

    /// <summary>Default location, or <c>UIX_NATIVE_HOST_LOG</c> (tests).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("UIX_NATIVE_HOST_LOG") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "logs", "native-host.log");

    public void Write(string message)
    {
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best effort
            }
        }
    }
}
