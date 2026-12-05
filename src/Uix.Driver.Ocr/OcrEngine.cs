namespace Uix.Driver.Ocr;

/// <summary>32-bit BGRA pixels, top-down rows, <c>stride = 4 * width</c> (alpha ignored).</summary>
public sealed record OcrImage(int Width, int Height, byte[] Bgra)
{
    public int Stride => Width * 4;
}

/// <summary>A word as the engine reports it, in image pixels of the recognised image.</summary>
public sealed record OcrEngineWord(string Text, double X, double Y, double Width, double Height);

/// <summary>A line as the engine reports it (reading order).</summary>
public sealed record OcrEngineLine(string Text, IReadOnlyList<OcrEngineWord> Words);

/// <summary>Result of one recognition.</summary>
public sealed record OcrEngineResult(IReadOnlyList<OcrEngineLine> Lines);

/// <summary>
/// The OCR engine (SPEC-PHASE5 §4.1): the real one is <c>Windows.Media.Ocr</c> through <see cref="OcrEngines.Windows"/>, tests use a fake
/// with scripted results. Every call runs on the OCR worker (<see cref="OcrWorker"/>), one at a time.
/// </summary>
public interface IOcrEngine : IDisposable
{
    /// <summary>BCP-47 tag of the recogniser language, e.g. <c>de-DE</c>.</summary>
    string Language { get; }

    /// <summary>Largest width or height the engine accepts (Windows: 10000).</summary>
    int MaxImageDimension { get; }

    OcrEngineResult Recognize(OcrImage image, CancellationToken cancellationToken);
}

/// <summary>What the engine factory found (for <c>driverStatus</c>).</summary>
/// <param name="Language">The language the engine will use; <c>null</c> = no usable OCR language.</param>
/// <param name="Installed">BCP-47 tags of all installed OCR languages.</param>
/// <param name="Reason">Why there is no engine, with a hint.</param>
public sealed record OcrEngineProbe(string? Language, IReadOnlyList<string> Installed, string? Reason);

/// <summary>Creates engines on the OCR worker (real: WinRT; tests: a fake).</summary>
public interface IOcrEngineFactory
{
    /// <summary>Runs once on the OCR worker thread before anything else (WinRT: <c>RoInitialize</c>).</summary>
    void InitializeThread();

    /// <summary>Runs on the OCR worker thread when it ends.</summary>
    void UninitializeThread();

    /// <summary>Which language would be used (<paramref name="language"/> or the profile languages) and what is installed.</summary>
    OcrEngineProbe Probe(string? language);

    /// <summary>The engine for <paramref name="language"/> (<c>null</c> = profile languages, then the first installed one).</summary>
    /// <exception cref="OcrUnavailableException">No usable OCR language.</exception>
    IOcrEngine Create(string? language);
}

/// <summary>No OCR engine can be created (no OCR language installed, WinRT not available).</summary>
public sealed class OcrUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The available engine factories.</summary>
public static class OcrEngines
{
    /// <summary><c>Windows.Media.Ocr</c> through the narrow WinRT ABI interop (D1).</summary>
    public static IOcrEngineFactory Windows { get; } = new Interop.WinRtOcrEngineFactory();
}
